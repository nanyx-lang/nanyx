namespace Nanyx.Runtime

open System
open System.IO
open System.Text
open System.Threading
open Nanyx.Runtime.Recording
open Wasmtime

/// How a test ended.
type TestOutcome =
    /// It finished.
    | Passed
    /// It stopped as a program stops (see `RunError`): it crashed, as an `assert` that doesn't hold does, it reached an
    /// error deferred to run time, which exits, or it trapped.
    | Failed of RunError
    /// It was still running when its time ran out, and was stopped.
    | TimedOut of TimeSpan
    /// It was marked to expect a crash, `@test(#crashes)`, and finished (#3078).
    | DidNotCrash
    /// It was marked to expect a crash whose message contains `expected`, and crashed, as `error` says, with another.
    | CrashedOtherwise of expected: string * error: RunError

/// What is done with a test's calls of what is outside it.
type TestRecording =
    /// They are made, as a program's are.
    | Unrecorded
    /// They are made, and recorded, for the test's trace (#3199, see `TestRun.Calls`).
    | Recorded
    /// None is made: each is answered from a trace's calls, `Entry list`, and a call the trace doesn't have fails the
    /// test, as a replay that diverged (see `RecordedImports`).
    | ReplayedFrom of Entry list

/// The coverage points a test ran, of a build that records them (`nanyx test --coverage`, see the backend's `Coverage`):
/// each point's number, in order, and the number of the last that ran, if any did, which is where a test that ran out of
/// time was.
type TestCoverage = { Ran: int list; Last: int option }

/// What running one test of a test build did.
type TestRun =
    { /// The test's index in the build (see `TestTable`).
      Index: int
      Test: ListedTest
      Outcome: TestOutcome
      /// What it printed through its `Console`, and each `dbg` it reached, in the order it wrote them, then, for a test
      /// marked `@test(#io)`, what its real `Console` wrote to standard output.
      Output: string
      /// What it wrote to its standard error itself, as a crash's message and a deferred error are.
      Errors: string
      /// Each `dbg` it reached, in order, which `Output` has too, for an editor to show where it is written.
      Dbg: DbgHit list
      /// The calls it made of what is outside it, as a recording holds them, ended by how it ended, when the run was
      /// traced (#3199): a test that has no effects made none.
      Calls: Entry list option
      /// For a test that failed an `assert(a == b)`, what was expected, `b`, and what came back, `a`, each as `dbg`
      /// prints it, for an editor to show as a diff.
      Compared: (string * string) option
      /// The coverage points it ran, for a build that records them.
      Coverage: TestCoverage option }

/// Running the tests of a test build, whose host imports the runtime's own `nanyx:test` (the test host,
/// `nanyx.test.host`). Each test runs in a fresh instance of the build, which runs the test at the index `nanyx:test`
/// gives it in its start function: a test that crashes ends only its own instance, and no state leaks from one test to
/// the next. The functions of `nanyx:test`:
///
/// - `index() -> i32`, the index of the test to run;
/// - `io() -> i32`, 1 when that test is marked `@test(#io)`, which the host runs with the console host's real
///   `Console`, `Env` and `FileSystem`, and 0 otherwise;
/// - `seed() -> i64`, the seed of the test's `Random`;
/// - `write(text: i32, length: i32)` and `writeError(text: i32, length: i32)`, the `length` bytes of UTF-8 at `text`
///   that the test writes to its output and its error output.
module WasmTester =
    /// The import module's name.
    [<Literal>]
    let moduleName = "nanyx:test"

    /// How long a test may run before it is stopped, unless the runner is given another limit.
    let defaultTimeout = TimeSpan.FromSeconds 10.0

    /// Whether the engine the tests run on, and each test build compiled for it, are kept from one run to the next: on in
    /// a process that runs the same tests again and again, as the compile server does, which is given the very build it
    /// ran last when nobody has edited the program since (see `Transpiler.Wasm.TestBuild`). A process that runs many
    /// builds once each, as the tests do, keeps nothing.
    let mutable keepModules = false

    /// The engine kept for every run (see `keepModules`). Its epoch is advanced to stop a run that is cancelled, which
    /// stops only that run's store: a store's deadline is a number of epochs from when it is set, and runs take turns.
    let private keptEngine = lazy (ProgramStack.engine (fun config -> config.WithEpochInterruption true))

    /// Each test build compiled for `keptEngine`, kept while the build is.
    let private keptModules = System.Runtime.CompilerServices.ConditionalWeakTable<byte array, Module * Module option>()

    /// The rest of the last test build that was split in two, compiled for `keptEngine`, by its stamp (see
    /// `SpanTable.restStamp`): a build after an edit to a file edited before has the same rest, and a new hot module.
    let mutable private keptRest: (Guid * Module) option = None

    /// The names a build that records coverage points exports its coverage block's address, its size and the last point
    /// that ran under, as the backend's `CoverageMarks.Exports` names them.
    module CoverageExports =
        let block = "nanyx_coverage"
        let size = "nanyx_coverage_size"
        let lastPoint = "nanyx_last_point"

    /// The coverage points `instance`, an instance of a build that records them, ran, read from its coverage block; none
    /// for a build that doesn't, or an instance that wasn't made.
    let private coverageOf (instance: Instance) : TestCoverage option =
        let global' (name: string) = if isNull instance then null else instance.GetGlobal name
        match global' CoverageExports.block, global' CoverageExports.size, global' CoverageExports.lastPoint with
        | null, _, _
        | _, null, _
        | _, _, null -> None
        | block, size, last ->
            let bytes = instance.GetMemory("memory").GetSpan(int64 (unbox<int> (block.GetValue())), unbox<int> (size.GetValue())).ToArray()
            let last = unbox<int> (last.GetValue())
            Some { Ran = [ for point in 0 .. bytes.Length - 1 do if bytes.[point] <> 0uy then point ]; Last = if last < 0 then None else Some last }

    /// Defines `nanyx:test` in `linker`, for the test at `index`, `test`, with `seed`, adding what it writes to `output`.
    let private define (linker: Linker) (index: int) (test: ListedTest) (seed: int64) (output: StringBuilder) =
        linker.DefineFunction(moduleName, "index", Func<int>(fun () -> index))
        linker.DefineFunction(moduleName, "io", Func<int>(fun () -> if test.Io then 1 else 0))
        linker.DefineFunction(moduleName, "seed", Func<int64>(fun () -> seed))
        let write =
            CallerAction<int, int>(fun caller text length ->
                let written = (caller.GetMemory "memory").ReadString(int64 text, length)
                lock output (fun () -> output.Append(written) |> ignore))
        linker.DefineFunction(moduleName, "write", write)
        linker.DefineFunction(moduleName, "writeError", write)

    /// `stack`, the stack of a test that failed, innermost first, without the frames that ran the test rather than being
    /// it: those after the last frame in the file the test is written in, which are the build's entry point and the test
    /// host's, and the def that runs a row of a test marked `@test(#cases(rows))` (see `TestCasesSyntax`). A stack with no
    /// frame in the test's file is left whole. The frame of a test in a doc comment is named as the test is (see
    /// `DocTestSyntax`).
    let private withinTest (test: ListedTest) (stack: Frame list) =
        let stack =
            stack
            |> List.filter (fun frame -> not (Parser.Program.TestCasesSyntax.isHelper frame.Name))
            |> List.map (fun frame -> if Parser.Program.DocTestSyntax.isDefinition frame.Name then { frame with Name = test.Name } else frame)
        match stack |> List.tryFindIndexBack (fun frame -> frame.Place |> Option.exists (fun (file, _) -> file = test.File)) with
        | Some last -> List.take (last + 1) stack
        | None -> stack

    /// `error`, the reason a test failed, with its stack within the test (see `withinTest`).
    let private failedWithin (test: ListedTest) (error: RunError) =
        match error with
        | Crashed(message, place, stack) -> Crashed(message, place, withinTest test stack)
        | ArithmeticError(fault, functionName, stack) -> ArithmeticError(fault, functionName, withinTest test stack)
        | Trapped(message, stack) -> Trapped(message, withinTest test stack)
        | RunError.ReplayDiverged(message, stack) -> RunError.ReplayDiverged(message, withinTest test stack)
        | other -> other

    /// The outcome of `test`, which ended as `ran`, given the crash it expects: one that expects a crash passes by reaching
    /// one that isn't `deferred`, an error the compiler found, whose message, as it reported it or else as it wrote it
    /// (`written`), contains the text it expects, if it expects one; it fails if it finishes, and any other way it stops
    /// fails it as it fails any test (#3078).
    let private expected (test: ListedTest) (ran: TestOutcome) (deferred: bool) (written: string) =
        match test.Crashes, ran with
        | None, _ -> ran
        | Some _, Passed -> DidNotCrash
        | Some AnyCrash, Failed(Crashed _) when not deferred -> Passed
        | Some(CrashContaining text), Failed(Crashed(message, _, _) as error) when not deferred ->
            if (defaultArg message written).Contains(text, StringComparison.Ordinal) then Passed else CrashedOtherwise(text, error)
        | Some _, _ -> ran

    /// How often the engine's epoch is advanced while tests run, which is how closely a test's time is measured: a test
    /// is stopped at the first epoch after its time is up.
    let private epoch = TimeSpan.FromMilliseconds 20.0

    /// How many epochs a test that may run for `timeout` is given.
    let private epochsIn (timeout: TimeSpan) : uint64 = uint64 (Math.Ceiling(timeout / epoch)) + 1UL

    /// Runs the test at `index`, `test`, of the build `module'`, compiled for `engine` with the epoch interruption that
    /// stops it after `timeout`, which is `epochs` of the engine's epochs, with its hot module `hot` if it was split in
    /// two (see `WasmRunner.linkHot`), its places in `table`, with `seed`, on this thread, which has the stack a
    /// program runs with (see `ProgramStack`). A
    /// test marked `@test(#io)` runs in `directory`, which it may read and write, with the environment variables
    /// `variables`; any other reaches no directory and sees none. A build that exports its start function, by `start`,
    /// has it called once it is instantiated, and its calls of what is outside it go through the wrappers `recording`
    /// asks for, defined before then, as `nanyx run --record` and `--replay` define them. A test run under the debugger has its
    /// probes answered by `listener`, and is never stopped for running long, since the debugger stops it.
    let private runOne (engine: Engine) (module': Module) (hot: Module option) (table: SpanTable option) (directory: string) (variables: (string * string) list) (seed: int64) (timeout: TimeSpan) (epochs: uint64) (start: string option) (recording: TestRecording) (listener: IProbeListener option) (index: int) (test: ListedTest) =
        let output = StringBuilder()
        let hits = ResizeArray<DbgHit>()
        // A `#io` test's standard streams are WASI's, which are files; any other has no input, and what it writes is
        // kept in memory (see `WasmRunner.captureWrites`).
        let input = if test.Io then IO.Path.GetTempFileName() else null
        let printed = new IO.MemoryStream()
        let errors = new IO.MemoryStream()
        let capture (linker: Linker) = if not test.Io then WasmRunner.captureWrites linker printed errors
        let mutable finish = ignore
        use recordedCalls = new MemoryStream()
        use writer = new BinaryWriter(recordedCalls)
        // Set by a crash that is an error the compiler deferred to run time (see `CrashImport`).
        let deferred = ref false
        // What a failed `assert(a == b)` expected and what came back (see `CrashImport`).
        let compared = ref None
        let mutable coverage = None
        // The store holds the files WASI writes the test's standard streams to until it is disposed, and Windows
        // won't let a file that is open be read or deleted, so they are read and deleted once it is, after the try.
        let outcome =
            try
                use linker = new Linker(engine)
                use store = new Store(engine)
                // The test host provides no `Tcp`, so none is made: the trampoline defines the calls all the same.
                use pool = new ConnectionPool(PoolLimits.Standard)
                use connections = new TcpImport.Connections(pool)
                // A traced test's calls of WASI go through wrappers, connected to the real calls once it is
                // instantiated, before its start function runs (see `RecordedImports`).
                let session =
                    match recording with
                    | Recorded ->
                        RecordingFile.writeHeader writer { FormatVersion = RecordingFile.formatVersion; CompilerVersion = ""; ProgramHash = [||] }
                        Some(RecordedImports.define linker module' (Recording writer) RecordingWatch.none)
                    // A trace is replayed through code that may have been edited: what it writes isn't checked.
                    | ReplayedFrom entries -> Some(RecordedImports.define linker module' (Replaying entries) { RecordingWatch.none with WritesUnchecked = true })
                    | Unrecorded -> None
                if session.IsNone then
                    linker.DefineWasi()
                    capture linker
                    AsyncImport.define linker (AsyncImport.Waits())
                define linker index test seed output
                Probing.define linker table listener
                Probing.defineDbg linker (fun hit ->
                    lock output (fun () ->
                        // A function's entry has no text to write.
                        if hit.Kind <> FunctionEntered then output.Append(string hit).Append('\n') |> ignore
                        hits.Add hit)
                    true)
                let reported = ref None
                CrashImport.defineWith linker reported deferred compared (fun message -> listener |> Option.iter (fun listener -> listener.Crashed message))
                // What a `#io` test's `Console` writes goes to its standard output, which is kept with its output.
                if test.Io then finish <- WasmRunner.configureIo (Redirected(input, printed, errors, variables)) [ test.FullName ] [ directory ] store
                else WasmRunner.configureApart [ test.FullName ] store
                // The store is interrupted once the engine's epoch has advanced that many times (see `runAll`).
                store.SetEpochDeadline epochs
                // Made outside the run, so that what it ran is read however the run ended.
                let mutable instance: Instance = null
                let ran =
                    try
                        instance <- linker.Instantiate(store, module')
                        session |> Option.iter (RecordedImports.connect engine store module' instance connections capture)
                        WasmRunner.linkHot linker store instance hot
                        match start |> Option.map instance.GetAction with
                        | Some null
                        | None -> ()
                        | Some action -> action.Invoke()
                        Passed
                    with
                    | :? WasmtimeException as ex when WasmRunner.exitedCleanly ex -> Passed
                    | :? TrapException as trap when trap.Type = TrapCode.Interrupt -> TimedOut timeout
                    | :? WasmtimeException as ex when ex.ExitCode.HasValue -> Failed(Exited ex.ExitCode.Value)
                    | :? WasmtimeException as ex -> Failed(failedWithin test (WasmRunner.trapped table reported.Value ex))
                coverage <- coverageOf instance
                ran
            finally
                finish ()
                if test.Io then IO.File.Delete input
        let written = Encoding.UTF8.GetString(errors.ToArray())
        let calls =
            if recording <> Recorded then None
            else
                writer.Flush()
                match RecordingFile.read (recordedCalls.ToArray()) with
                | Ok(_, entries) -> Some(entries @ [ Ended(match outcome with Passed -> 0 | Failed(Exited code) -> code | _ -> 1) ])
                | Error _ -> None
        { Index = index
          Test = test
          Outcome = expected test outcome deferred.Value written
          Output = lock output (fun () -> output.ToString()) + Encoding.UTF8.GetString(printed.ToArray())
          Errors = written
          Dbg = lock output (fun () -> List.ofSeq hits)
          Calls = calls
          Compared = (match outcome with Failed(Crashed _) -> compared.Value | _ -> None)
          Coverage = coverage }

    /// Starts running `tests`, each by `one`, on threads of their own with the stack a program runs with, as many as the
    /// machine has processors, each taking the next test until none is left or `quit` is cancelled. Gives what waits for
    /// the test at a place in `tests` and gives its run, what running it raised, or nothing once `quit` is cancelled and
    /// no thread has it; and what waits for the threads to end.
    let private runningAhead (quit: CancellationToken) (one: int -> ListedTest -> TestRun) (tests: (int * ListedTest) array) : (int -> Result<TestRun, exn> option) * (unit -> unit) =
        let ran: Result<TestRun, exn> option array = Array.create tests.Length None
        let next = [| -1 |]
        let count = min tests.Length Environment.ProcessorCount
        // How many of the threads are still running, read and written holding `ran`.
        let working = [| count |]
        let work () =
            let mutable going = true
            while going do
                let at = Interlocked.Increment &next[0]
                if at >= tests.Length || quit.IsCancellationRequested then
                    going <- false
                else
                    let index, test = tests[at]
                    let run = try Ok(one index test) with ex -> Error ex
                    lock ran (fun () ->
                        ran[at] <- Some run
                        Monitor.PulseAll ran)
            // A thread that ends wakes what waits for a test no thread will run.
            lock ran (fun () ->
                working[0] <- working[0] - 1
                Monitor.PulseAll ran)
        let threads =
            [ for _ in 1 .. count ->
                // The threads aren't timed: the one that waits for them is (see `Nanyx.Phases`).
                let thread = Thread((fun () -> Nanyx.Phases.untimed (); work ()), ProgramStack.threadStack, IsBackground = true)
                thread.Start()
                thread ]
        let take (at: int) =
            lock ran (fun () ->
                while ran[at].IsNone && working[0] > 0 do
                    Monitor.Wait ran |> ignore
                ran[at])
        take, fun () -> threads |> List.iter _.Join()

    /// `run`, with each test's probes answered by `listener`, if there is one, and `starting` called before each test.
    /// Without a listener, the tests that aren't marked `@test(#io)` run several at once (see `runningAhead`), and those
    /// that are run one at a time, in their turn, since they share a directory; each is still reported in its turn,
    /// and given to `ended` before then, on the thread that ran it, which may be while others run.
    /// A run still going when `stop` is cancelled is interrupted, and no test after it runs: the run is `Stopped`, and the
    /// test it interrupted isn't reported.
    let private runAll (wasm: byte array) (directory: string) (variables: (string * string) list) (selected: ListedTest -> bool) (seed: int64) (timeout: TimeSpan) (start: string option) (recording: TestRecording) (listener: IProbeListener option) (stop: CancellationToken) (starting: unit -> unit) (ended: TestRun -> unit) (report: TestRun -> unit) : Result<TestRun list, RunError> =
        Nanyx.Phases.time Nanyx.Phases.Running <| fun () ->
        // A kept engine and module outlive the run; one made for it alone is disposed of with it.
        let kept = keepModules
        use made = if kept then null else ProgramStack.engine (fun config -> config.WithEpochInterruption true)
        let engine = if kept then keptEngine.Value else made
        let compiled =
            match keptModules.TryGetValue wasm with
            | true, modules when kept -> Ok modules
            | _ ->
                Nanyx.Phases.step "compiling the WebAssembly for this machine" (fun () ->
                    let stamp = if kept then SpanTable.restStamp wasm else None
                    let rest =
                        match stamp, keptRest with
                        | Some stamp, Some(compiled, module') when compiled = stamp -> Ok module'
                        | _ ->
                            WasmRunner.compile engine (Binary wasm)
                            |> Result.map (fun module' ->
                                stamp |> Option.iter (fun stamp -> keptRest <- Some(stamp, module'))
                                module')
                    rest |> Result.bind (fun module' -> WasmRunner.compileHot engine (Binary wasm) |> Result.map (fun hot -> module', hot)))
                |> Result.map (fun modules ->
                    if kept then keptModules.AddOrUpdate(wasm, modules)
                    modules)
        match compiled with
        | Error error -> Error error
        | Ok(module', hot) ->
            use _ = if kept then null else module'
            use _ = match hot with Some hot when not kept -> hot :> IDisposable | _ -> null
            let table = Nanyx.Phases.step "reading the build's tables" (fun () -> SpanTable.read wasm)
            let recording = if recording = Recorded && not (List.isEmpty (RecordedImports.unsupported module')) then Unrecorded else recording
            // A test under the debugger is never stopped for running long: its one epoch comes when the run is stopped.
            let epochs = if listener.IsSome then 1UL else epochsIn timeout
            // The engine's epoch advances while the tests run, and each is stopped once it has had its epochs.
            use _ = if listener.IsSome then null else new Timer((fun _ -> engine.IncrementEpoch()), null, epoch, epoch)
            // Every test running is interrupted, as one that runs too long is: none has more epochs than these left.
            use _ = stop.Register(fun () -> for _ in 1UL .. epochs do engine.IncrementEpoch())
            let runs = ResizeArray()
            let listed = Nanyx.Phases.step "reading the build's tables" (fun () -> TestTable.read wasm |> List.indexed |> List.filter (snd >> selected))
            let one (index: int) (test: ListedTest) =
                let run = runOne engine module' hot table directory variables seed timeout epochs start recording listener index test
                // A test the run's stopping interrupted isn't reported, and isn't given to `ended` either.
                if not stop.IsCancellationRequested then ended run
                run
            let apart = if listener.IsSome then [||] else listed |> List.filter (fun (_, test) -> not test.Io) |> Array.ofList
            // One test alone runs as the others do, in its turn.
            let apart = if apart.Length < 2 then [||] else apart
            let places = Collections.Generic.Dictionary<int, int>()
            apart |> Array.iteri (fun place (index, _) -> places[index] <- place)
            use quit = CancellationTokenSource.CreateLinkedTokenSource stop
            Nanyx.Phases.step "running each test" (fun () ->
                let take, wait = runningAhead quit.Token one apart
                try
                    for index, test in listed do
                        if not stop.IsCancellationRequested then
                            starting ()
                            let run =
                                match places.TryGetValue index with
                                | true, place ->
                                    match take place with
                                    | Some(Ok run) -> Some run
                                    | Some(Error ex) ->
                                        Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw()
                                        None
                                    | None -> None
                                | _ -> Some(ProgramStack.run (fun () -> one index test))
                            match run with
                            | Some run when not stop.IsCancellationRequested ->
                                report run
                                runs.Add run
                            | _ -> ()
                finally
                    // The engine and the module outlive the threads that run on them.
                    quit.Cancel()
                    wait ())
            if stop.IsCancellationRequested then Error Stopped else Ok(List.ofSeq runs)

    /// Runs the tests of the test build `wasm` (see `TestTable`) that `selected` chooses, several at once and each in an
    /// instance of its own, with `seed` for their `Random`, stopping each that runs for longer than `timeout`, and gives
    /// each to `report` as it ends; a `#io` test runs in `directory`, the package's or the script's, with the environment
    /// variables `variables`. A build that exports its start function gives its name, `start`, and its tests' calls go
    /// as `recording` says: recorded, for each test's trace, unless the build makes a call a recording can't hold (see
    /// `RecordedImports.unsupported`), when they are made unrecorded; or answered from a trace. Gives the runs, in the
    /// order of their indexes, or why the build can't be run. Each is given to `ended` first, as soon as it ends, on the
    /// thread that ran it: for work on a run that needn't wait its turn, as saving its trace needn't, which must be safe
    /// to do for several tests at once. Once `stop` is cancelled, the tests running are interrupted and no other runs,
    /// and the run is `Stopped`.
    let run (wasm: byte array) (directory: string) (variables: (string * string) list) (selected: ListedTest -> bool) (seed: int64) (timeout: TimeSpan) (start: string option) (recording: TestRecording) (stop: CancellationToken) (ended: TestRun -> unit) (report: TestRun -> unit) : Result<TestRun list, RunError> =
        runAll wasm directory variables selected seed timeout start recording None stop ignore ended report

    /// `run`, for a build with debug probes, under the debugger (`nanyx test --debug`): each test's probes are answered by
    /// `listener`, `starting` is called before each test starts, its frames being new, and no test is stopped for running
    /// long. Its calls of what is outside it are made, and not recorded.
    let runListening (wasm: byte array) (directory: string) (variables: (string * string) list) (selected: ListedTest -> bool) (seed: int64) (listener: IProbeListener) (starting: unit -> unit) (report: TestRun -> unit) : Result<TestRun list, RunError> =
        runAll wasm directory variables selected seed defaultTimeout None Unrecorded (Some listener) CancellationToken.None starting ignore report
