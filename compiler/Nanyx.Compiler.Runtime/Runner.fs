namespace Nanyx.Runtime

open System
open System.Threading
open Wasmtime
open Nanyx.Runtime.Recording

/// Arithmetic a program can't finish, which stops it.
type ArithmeticFault =
    /// `+`, `-`, `*` or `/` on an integer type whose result is out of the type's range: the type's name (`int`, `Int8`)
    /// when the helper that stopped names it.
    | IntegerOverflow of typeName: string option
    /// `/` or `%` on integers by zero.
    | DivisionByZero
    /// A float made an `int` that is NaN, infinite or out of the range of `int`.
    | FloatNotAnInt
    /// An int made a sized integer of the type named here, which it doesn't fit.
    | OutOfRange of typeName: string

type RunError =
    /// The WebAssembly text could not be parsed or validated.
    | InvalidModule of string
    /// The program trapped or failed to instantiate: why, and the stack where it trapped, innermost first.
    | Trapped of message: string * stack: Frame list
    /// The program crashed, or reached an error deferred to run time: it wrote why to stderr, and stopped with the stack
    /// given here, innermost first. The message is what it wrote, when it reported it to the runtime too (see
    /// `CrashImport`), as a module the command line runs does. The place is the file, line and column of the program's
    /// own code it crashed in: the innermost frame of the stack outside the standard library, so that a `crash` or an
    /// `orCrash` is placed at the column where the program called it (#2950). The column is 0 where the table has none.
    | Crashed of message: string option * place: (string * int * int) option * stack: Frame list
    /// The program asked for more memory than there is: its allocator trapped because a new block would end past
    /// 4 GB, or because the host would not grow its memory.
    | OutOfMemory
    /// The program ran out of stack, in the function named here when there is one: the innermost on the stack that the
    /// source names, usually one that recurses in a call that is not in tail position.
    | StackOverflow of functionName: string option
    /// The program stopped at arithmetic it can't finish, in the function named here when there is one: the innermost
    /// on the stack that the source names. The stack follows, innermost first.
    | ArithmeticError of fault: ArithmeticFault * functionName: string option * stack: Frame list
    /// The program ended itself with a non-zero exit code, through WASI `proc_exit`: a deferred error does, once it
    /// has written itself to stderr.
    | Exited of int
    /// The program answers HTTP requests, and the port it was to be served on can't be listened on, for the reason
    /// given.
    | CannotServe of port: int * reason: string
    /// The program, replaying a recording, asked for something other than what the recording holds next: why, and the
    /// stack where it asked, innermost first (see `RecordedImports`).
    | ReplayDiverged of message: string * stack: Frame list
    /// The program was stopped from outside before it ended, as `nanyx run --watch` stops a run when a file changes.
    | Stopped

/// Where a replay that goes on live went live (see `RecordingWatch.WentLive`): why, the call it made for real first, how
/// many recorded calls it had answered before it, and the program's stack there, innermost first.
type LiveFrom = { Reason: string; Call: string; Answered: int; Stack: Frame list }

/// Where a program's standard streams are, and which environment variables it sees.
type ProgramIo =
    /// This process's own stdin, stdout, stderr and environment variables.
    | Inherited
    /// This process's stdout, stderr and environment variables, and no input: the program's stdin is at its end at once,
    /// as a run `nanyx run --watch` starts sees it.
    | WithoutInput
    /// Stdin is the file `input`. What the program writes to stdout goes to `output`, and
    /// what it writes to stderr goes to `error`, each in the order it was written. The program's environment variables
    /// are `variables`, each a name and its value. Tests use this to run a program in their own process.
    | Redirected of input: string * output: IO.Stream * error: IO.Stream * variables: (string * string) list
    /// Stdin is the file `input`, and what the program writes to stdout and stderr goes to the files `output` and
    /// `error` as it writes it, for a caller to read while it runs, as the debugger does. The environment is
    /// `variables`.
    | ToFiles of input: string * output: string * error: string * variables: (string * string) list

/// What a program compiled with memory checks left once it stopped: the values of the exported globals asked for, in
/// order (0 for one the module does not export), and how big its memory had grown, in bytes (0 with none).
type HeapCounters = { Globals: int64 array; MemoryBytes: int64 }

/// A module to run: WebAssembly text, or the binary format.
type Program =
    | Text of string
    | Binary of byte array

/// Runs WebAssembly text emitted by the Nanyx backend on an embedded Wasmtime engine.
///
/// The backend turns top-level expressions into a WebAssembly start function, so instantiating the module
/// runs the program. The program's output goes to its stdout (see `ProgramIo`) through WASI `fd_write`, from
/// the console host (which declares it with `@extern`); what `dbg` prints goes to its stderr (see `Probing.defineDbg`).
module WasmRunner =
    /// The name a program knows the directory `directory` by: its absolute path, written with `/`.
    let private guestName (directory: string) =
        let full = IO.Path.GetFullPath(directory).Replace('\\', '/')
        if full.Length > 1 && full.EndsWith "/" && not (full.EndsWith ":/") then full.TrimEnd '/' else full

    /// `wasi` with the directories the program may read and write opened for it (WASI's preopens): the first of
    /// `directories`, its current directory, as `.` and by its absolute path, and each of the rest by its absolute path.
    /// The console host finds a relative path in `.`, and an absolute one in the directory whose name it starts with.
    let private withDirectories (directories: string list) (wasi: WasiConfiguration) =
        let opened =
            match directories with
            | current :: _ -> wasi.WithPreopenedDirectory(current, ".", true)
            | [] -> wasi
        directories |> List.distinct |> List.fold (fun (wasi: WasiConfiguration) directory -> wasi.WithPreopenedDirectory(directory, guestName directory, true)) opened

    /// Sets up the program's command-line arguments (`arguments`, its name first), standard streams, environment
    /// variables and the directories it may reach (`directories`, see `withDirectories`), and gives what to do once
    /// the program has stopped and its store is gone. Redirected output is written by WASI to files of its own, which
    /// are then copied to the caller's streams and deleted.
    let internal configureIo (io: ProgramIo) (arguments: string list) (directories: string list) (store: Store) : unit -> unit =
        let wasi = WasiConfiguration().WithArgs(arguments) |> withDirectories directories
        match io with
        | Inherited ->
            store.SetWasiConfiguration(
                wasi
                    .WithInheritedStandardInput()
                    .WithInheritedStandardOutput()
                    .WithInheritedStandardError()
                    .WithInheritedEnvironment())
            ignore
        | WithoutInput ->
            let input = IO.Path.GetTempFileName()
            store.SetWasiConfiguration(
                wasi
                    .WithStandardInput(input)
                    .WithInheritedStandardOutput()
                    .WithInheritedStandardError()
                    .WithInheritedEnvironment())
            fun () -> IO.File.Delete input
        | Redirected(input, output, error, variables) ->
            let outputFile = IO.Path.GetTempFileName()
            let errorFile = IO.Path.GetTempFileName()
            store.SetWasiConfiguration(
                wasi
                    .WithStandardInput(input)
                    .WithStandardOutput(outputFile)
                    .WithStandardError(errorFile)
                    .WithEnvironmentVariables(variables |> List.map (fun (name, value) -> struct (name, value))))
            fun () ->
                for file, stream in [ outputFile, output; errorFile, error ] do
                    stream.Write(IO.File.ReadAllBytes file)
                    IO.File.Delete file
        | ToFiles(input, output, error, variables) ->
            store.SetWasiConfiguration(
                wasi
                    .WithStandardInput(input)
                    .WithStandardOutput(output)
                    .WithStandardError(error)
                    .WithEnvironmentVariables(variables |> List.map (fun (name, value) -> struct (name, value))))
            ignore

    /// Gives `store` a program with the command-line arguments `arguments` that reaches nothing outside it: no input,
    /// no environment variable and no directory. What it writes to its standard output and error goes nowhere, unless
    /// `captureWrites` keeps it.
    let internal configureApart (arguments: string list) (store: Store) =
        store.SetWasiConfiguration(WasiConfiguration().WithArgs(arguments))

    /// Defines WASI's `fd_write` in `linker`, over the one `DefineWasi` defined there, to add what the program writes to
    /// its standard output to `output` and what it writes to its standard error to `error`, in memory: WASI itself
    /// writes them to files, and a file made, read and deleted costs more than most tests take to run. A write to
    /// anything else fails as one to a file that isn't open does, which is all a program set up by `configureApart` has.
    let internal captureWrites (linker: Linker) (output: IO.Stream) (error: IO.Stream) =
        // `EBADF`, WASI's error for a file descriptor that isn't open.
        let notOpen = 8
        linker.AllowShadowing <- true
        linker.DefineFunction(
            "wasi_snapshot_preview1",
            "fd_write",
            CallerFunc<int, int, int, int, int>(fun caller descriptor vectors count written ->
                match (match descriptor with 1 -> Some output | 2 -> Some error | _ -> None) with
                | None -> notOpen
                | Some stream ->
                    let memory = caller.GetMemory "memory"
                    let mutable total = 0
                    // Each vector is the address of some bytes and how many they are.
                    for index in 0 .. count - 1 do
                        let at = int64 (vectors + index * 8)
                        let length = memory.ReadInt32(at + 4L)
                        stream.Write(Span.op_Implicit (memory.GetSpan(int64 (uint32 (memory.ReadInt32 at)), length)): ReadOnlySpan<byte>)
                        total <- total + length
                    memory.WriteInt32(int64 (uint32 written), total)
                    0))

    /// Whether `ex` is the program ending itself through WASI `proc_exit` with exit code 0.
    let internal exitedCleanly (ex: WasmtimeException) = ex.ExitCode.HasValue && ex.ExitCode.Value = 0

    /// The allocator's function, which the backend names `WasmAllocator.Names.alloc`. It traps with `unreachable` only
    /// when the program is out of memory.
    let private allocator = "__nanyx_alloc"

    /// The names of the functions on the stack when `trap` happened, innermost first.
    let private frameNames (trap: TrapException) =
        if isNull trap.Frames then [] else trap.Frames |> Seq.map _.FunctionName |> List.ofSeq


    /// The integer type and the operation of a runtime helper on integers that the backend names `__nanyx_<type>_<op>`:
    /// `int` and `add` for `__nanyx_int_add`, `Int8` and `from_int` for `__nanyx_int8_from_int`, `UInt8` for
    /// `__nanyx_uint8_…` (see `SizedIntegerCode`).
    let private integerHelper (name: string) =
        let m = Text.RegularExpressions.Regex.Match(name, "^__nanyx_(int|int(?:8|16|32)|uint(?:8|16|32|64))_([a-z_]+)$")
        if not m.Success then None
        else
            let ty = m.Groups.[1].Value
            let typeName =
                if ty = "int" then ty
                elif ty.StartsWith "uint" then "UInt" + ty.Substring 4
                else "Int" + ty.Substring 3
            Some(typeName, m.Groups.[2].Value)

    /// The runtime helper that makes a float an int, with `i64.trunc_f64_s`, which traps as a bad conversion on NaN and
    /// as an overflow on an infinity or a float out of the range of `int`.
    let private floatToInt = "__nanyx_float_to_int"

    /// The arithmetic fault the trap `trap` is, if it is one, by its trap code and the helper it happened in.
    let private arithmeticFault (trap: TrapException) =
        let innermost = frameNames trap |> List.tryHead
        let helper = innermost |> Option.bind integerHelper
        if trap.Type = TrapCode.IntegerDivisionByZero then Some DivisionByZero
        elif trap.Type = TrapCode.BadConversionToInteger || (trap.Type = TrapCode.IntegerOverflow && innermost = Some floatToInt) then
            Some FloatNotAnInt
        elif trap.Type = TrapCode.IntegerOverflow then
            match helper with
            | Some(ty, "from_int") -> Some(OutOfRange ty)
            | Some(ty, _) -> Some(IntegerOverflow(Some ty))
            | None -> Some(IntegerOverflow None)
        else None

    /// The helper a crash, or an error deferred to run time, traps in once it has written why (see
    /// `Transpiler.Wasm.WasmRuntime.Helpers.crashed`).
    let private crashed = "__nanyx_crashed"


    /// The program's stack where it trapped, innermost first, each frame with the file and line `table` gives its code,
    /// if there is a table. A frame whose code was inlined from other functions is shown as the frames the calls would
    /// have had, innermost first. A frame of a function the stack leaves out (see `FunctionNames.shown`) is left out.
    let private stackOf (table: SpanTable option) (trap: TrapException) =
        if isNull trap.Frames then []
        else
            trap.Frames
            // The trampoline a recorded run's calls go through has no places of the program's.
            |> Seq.filter (fun frame -> frame.ModuleName <> Recording.RecordedImports.trampolineModuleName)
            |> Seq.collect (fun frame ->
                let place = table |> Option.map (fun table -> SpanTable.placeIn table frame.ModuleName (int frame.ModuleOffset)) |> Option.defaultValue []
                match place with
                | [] -> SpanTable.shownName table frame.FunctionName |> Option.map (fun name -> { Name = name; Place = None; Column = 0 }) |> Option.toList
                | inlined ->
                    inlined
                    |> List.choose (fun (functionName, file, line, column) ->
                        SpanTable.shownName table (defaultArg functionName frame.FunctionName)
                        |> Option.map (fun name -> { Name = name; Place = Some(file, line); Column = column })))
            |> List.ofSeq

    /// What the trap `ex` means, with the stack from `table`: out of memory when it is an `unreachable` in the allocator
    /// itself, a crash when it is the trap in `crashed`, out of stack when the call stack is exhausted, and an arithmetic
    /// fault (see `ArithmeticFault`), each of the last two in the innermost function on the stack that the source names.
    /// A function of the runtime's that threw, such as one of `HttpImport`'s, is a bug in the runtime, not the program:
    /// its exception is given whole, with its .NET stack, which the trap's message alone would lose.
    let internal trapped (table: SpanTable option) (reported: string option) (ex: WasmtimeException) =
        match ex with
        | _ when (match ex.InnerException with Recording.ReplayDiverged _ -> true | _ -> false) ->
            let stack = match ex with :? TrapException as trap -> stackOf table trap | _ -> []
            match ex.InnerException with
            | Recording.ReplayDiverged(message, Some trap) -> ReplayDiverged(message, stackOf table trap)
            | Recording.ReplayDiverged(message, None) -> ReplayDiverged(message, stack)
            | _ -> Trapped(ex.Message, stack)
        | _ when not (isNull ex.InnerException) -> Trapped(ex.InnerException.ToString(), [])
        | :? TrapException as trap when trap.Type = TrapCode.Unreachable && List.tryHead (frameNames trap) = Some allocator ->
            OutOfMemory
        | :? TrapException as trap when trap.Type = TrapCode.Unreachable && List.tryHead (frameNames trap) = Some crashed ->
            let stack = stackOf table trap
            let isLibrary (file: string) = table |> Option.exists (fun table -> SpanTable.isLibrary table file)
            let place =
                stack
                |> List.tryPick (fun frame ->
                    frame.Place |> Option.filter (fst >> isLibrary >> not) |> Option.map (fun (file, line) -> file, line, frame.Column))
            Crashed(reported, place, stack)
        | :? TrapException as trap when trap.Type = TrapCode.StackOverflow -> StackOverflow(frameNames trap |> List.tryPick (SpanTable.sourceName table))
        | :? TrapException as trap ->
            match arithmeticFault trap with
            | Some fault -> ArithmeticError(fault, frameNames trap |> List.tryPick (SpanTable.sourceName table), stackOf table trap)
            | None -> Trapped(ex.Message, stackOf table trap)
        | _ -> Trapped(ex.Message, [])

    /// The program's table of places, if it is in the binary format and has one (see `SpanTable`).
    let internal spanTable (program: Program) =
        match program with
        | Binary wasm -> SpanTable.read wasm
        | Text _ -> None

    /// What went wrong in the arithmetic fault `fault`, in the function `functionName` when it is known, as a
    /// sentence for the user.
    let describeFault (fault: ArithmeticFault) (functionName: string option) =
        let where = functionName |> Option.map (fun name -> $" in '{name}'") |> Option.defaultValue ""
        match fault with
        | IntegerOverflow(Some ty) -> $"integer overflow{where}: the result is out of the range of {ty}"
        | IntegerOverflow None -> $"integer overflow{where}"
        | DivisionByZero -> $"division by zero{where}"
        | FloatNotAnInt ->
            $"a float that is NaN, infinite or out of the range of int converted to an int{where} (float.tryToInt gives #outOfRange for one)"
        | OutOfRange ty -> $"an int out of the range of {ty} converted to {ty}{where}"

    /// The stack `stack` as the lines that follow what stopped the program, each frame on a line of its own after a
    /// line break and two spaces, innermost first; nothing for no frames.
    let stackText (stack: Frame list) =
        stack |> List.map (fun frame -> $"\n  {frame}") |> String.concat ""

    /// The hot module of `program`, compiled for `engine`, if it was split in two (see `SpanTable.hotModule`), or why
    /// it can't be.
    let internal compileHot (engine: Engine) (program: Program) : Result<Module option, RunError> =
        match program with
        | Text _ -> Ok None
        | Binary bytes ->
            match SpanTable.hotModule bytes with
            | None -> Ok None
            | Some hot ->
                try Ok (Some (Module.FromBytes(engine, SpanTable.hotModuleName, hot)))
                with :? WasmtimeException as ex -> Error (InvalidModule ex.Message)

    /// The name the hot module of a module split in two imports the rest under (see `Transpiler.Wasm.HotModule`).
    let private restName = "nanyx:rest"

    /// Links `hot`, the hot module of the module `rest` is an instance of, to it, if it has one: instantiates it with
    /// what the rest exports, which puts its functions in the rest's table and runs the start function the module had.
    let internal linkHot (linker: Linker) (store: Store) (rest: Instance) (hot: Module option) =
        match hot with
        | Some hot ->
            linker.DefineInstance(store, restName, rest)
            linker.Instantiate(store, hot) |> ignore
        | None -> ()

    /// `program` compiled for `engine`, or why it can't be.
    let internal compile (engine: Engine) (program: Program) : Result<Module, RunError> =
        try
            match program with
            | Text wat -> Ok (Module.FromText(engine, "nanyx", wat))
            | Binary bytes -> Ok (Module.FromBytes(engine, "nanyx", bytes))
        with :? WasmtimeException as ex -> Error (InvalidModule ex.Message)

    /// How often a profiled run is sampled: what the Wasmtime command line's guest profiler samples at by default.
    let private profileInterval = TimeSpan.FromMilliseconds 10.0

    /// Instantiates `program` in a store that `configure` sets up, with its debug probes, if it has any, answered by
    /// `listener`, and sampled by the guest profiler if `profiled` is given, which it gives the profile once the program
    /// has stopped, which runs its start function, then calls its export
    /// `start` if it is given and the module exports it, and gives what `read` makes of the instance afterwards: `None`
    /// when the program ended itself, through `proc_exit` with exit code 0, so there is no instance or it stopped without
    /// freeing what it held. Also gives what `inspect` makes of the instance once the program has stopped, however it
    /// stopped: `None` only when it was never instantiated. A program still running when `stop` is cancelled is
    /// interrupted, and ends as `Stopped`. The store is gone once it returns. `define` defines imports of its own beside
    /// the runtime's, as a host's whose programs run elsewhere, such as the browser host's (see `BrowserStep`).
    let private executeIn
        (stop: CancellationToken)
        (configure: Store -> unit)
        (define: Linker -> unit)
        (program: Program)
        (start: string option)
        (read: Instance option -> 'a)
        (inspect: Instance -> 'b)
        (listener: IProbeListener option)
        (profiled: (Result<byte array, string> -> unit) option)
        (dbg: DbgHit -> bool)
        (recording: (RecordingMode * RecordingWatch) option)
        : Result<'a, RunError> * 'b option =
        // On a thread of its own, so that the guest's stack limit comes before the end of the thread's (see `ProgramStack`).
        ProgramStack.run <| fun () ->
        // Only a run that can be stopped pays for the checks that let it be (see `Config.WithEpochInterruption`).
        let stoppable = stop.CanBeCanceled
        // A profile is of the program's own time, so a profiled run is compiled as one that is to run fast is.
        let makeEngine = if profiled.IsSome then ProgramStack.optimisingEngine else ProgramStack.engine
        use engine =
            makeEngine (fun config ->
                let config = if profiled.IsSome then GuestProfiler.Configure config else config
                if stoppable then config.WithEpochInterruption true else config)
        match compile engine program, compileHot engine program with
        | Error err, _
        | _, Error err -> Error err, None
        | Ok module', Ok hot ->
            use module' = module'
            use _ = match hot with Some hot -> hot :> IDisposable | None -> null
            use linker = new Linker(engine)
            use store = new Store(engine)
            use pool = new ConnectionPool(PoolLimits.Standard)
            use connections = new TcpImport.Connections(pool)
            let cache = MemoryCache()
            let profiler = profiled |> Option.map (fun _ -> GuestProfiler(engine, module', profileInterval))
            profiler |> Option.iter (fun profiler -> profiler.Watch store)
            // A recorded run's calls of WASI go through wrappers, which `connect` connects to the real WASI once the
            // program is instantiated, and before its start function runs, which it exports (see `RecordedImports`).
            let session = recording |> Option.map (fun (mode, watch) -> RecordedImports.define linker module' mode watch)
            if session.IsNone then
                linker.DefineWasi()
                let waits = AsyncImport.Waits()
                AsyncImport.define linker waits
                HttpImport.define linker waits
                TcpImport.define linker waits connections
                MemoryCacheImport.define linker cache
            Probing.define linker (spanTable program) listener
            Probing.defineDbg linker dbg
            define linker
            let reported = ref None
            CrashImport.defineWith linker reported (ref false) (ref None) (fun message -> listener |> Option.iter (fun listener -> listener.Crashed message))
            configure store
            if stoppable then store.SetEpochDeadline 1UL
            use _ = stop.Register(fun () -> engine.IncrementEpoch())
            let mutable instantiated = None
            let outcome =
                try
                    let instance = linker.Instantiate(store, module')
                    instantiated <- Some instance
                    session |> Option.iter (RecordedImports.connect engine store module' instance connections (fun linker -> MemoryCacheImport.define linker cache))
                    linkHot linker store instance hot
                    // A program with no top-level code has no start function to export.
                    match start |> Option.map instance.GetAction with
                    | Some null
                    | None -> Ok (read (Some instance))
                    | Some action ->
                        try
                            action.Invoke()
                            Ok (read (Some instance))
                        with :? WasmtimeException as ex when exitedCleanly ex -> Ok (read None)
                with
                | :? WasmtimeException as ex when exitedCleanly ex -> Ok (read None)
                | :? TrapException as trap when stoppable && trap.Type = TrapCode.Interrupt -> Error Stopped
                | :? WasmtimeException as ex when ex.ExitCode.HasValue -> Error (Exited ex.ExitCode.Value)
                | :? WasmtimeException as ex -> Error(trapped (spanTable program) reported.Value ex)
            // The profile is of the whole run, however it ended.
            match profiled, profiler with
            | Some give, Some profiler -> give (profiler.Finish() |> Result.map (ProfilePlaces.withDefinitions (spanTable program)))
            | _ -> ()
            // A recording ends with how the run ended, as does a replay's of its own run; a replay the program ended before
            // its end diverged.
            let ended (writer: IO.BinaryWriter) =
                RecordingFile.writeEntry writer (Ended (match outcome with Ok _ -> 0 | Error (Exited code) -> code | Error _ -> 1))
                writer.Flush()
            match recording, session with
            | Some (Replaying _, watch), Some session ->
                watch.RecordsTo |> Option.iter ended
                watch.Answered session.Answered
            | _ -> ()
            let outcome =
                match recording, session, outcome with
                | Some (Recording writer, _), _, _ ->
                    ended writer
                    outcome
                // One that goes on live ends as the program does.
                | Some (Replaying _, _), Some session, (Ok _ | Error (Exited _)) when session.Remaining > 0 && not session.GoesLive ->
                    Error (ReplayDiverged($"the program ended where the recording has {session.Remaining} calls more", []))
                | _ -> outcome
            outcome, instantiated |> Option.map inspect

    /// `executeIn`, with the program's standard streams `io`, its command-line arguments `arguments`, its name first, and
    /// the directories it may reach, `directories`, its current directory first (see `configureIo`).
    let private executeInspecting
        (stop: CancellationToken)
        (io: ProgramIo)
        (arguments: string list)
        (directories: string list)
        (program: Program)
        (start: string option)
        (read: Instance option -> 'a)
        (inspect: Instance -> 'b)
        (listener: IProbeListener option)
        (profiled: (Result<byte array, string> -> unit) option)
        (dbg: DbgHit -> bool)
        (recording: (RecordingMode * RecordingWatch) option)
        : Result<'a, RunError> * 'b option =
        Nanyx.Phases.time Nanyx.Phases.Running <| fun () ->
        let mutable finish = ignore
        try
            executeIn stop (fun store -> finish <- configureIo io arguments directories store) ignore program start read inspect listener profiled dbg recording
        finally
            finish ()

    let private execute (io: ProgramIo) (arguments: string list) (directories: string list) (program: Program) (start: string option) (read: Instance option -> 'a) : Result<'a, RunError> =
        executeInspecting CancellationToken.None io arguments directories program start read ignore None None Probing.leftToProgram None |> fst

    /// The value of the exported global `name` of `instance`, an `i32` or an `i64`: 0 when it does not export it.
    let private globalValue (instance: Instance) (name: string) : int64 =
        match instance.GetGlobal name with
        | null -> 0L
        | global' ->
            match global'.GetValue() with
            | :? int64 as value -> value
            | value -> int64 (value :?> int)

    /// Instantiates (and therefore runs) the module described by `wat`, with its standard streams `io`, its
    /// command-line arguments `arguments`, its name first, and the directories it may read and write, `directories`, its
    /// current directory first: none for a program that reaches no files.
    let run (io: ProgramIo) (arguments: string list) (directories: string list) (wat: string) : Result<unit, RunError> =
        execute io arguments directories (Text wat) None ignore

    /// `run` for a module in the binary format, `wasm`.
    let runBinary (io: ProgramIo) (arguments: string list) (directories: string list) (wasm: byte array) : Result<unit, RunError> =
        execute io arguments directories (Binary wasm) None ignore

    /// `runBinary`, with each `dbg` the program reaches given to `dbg`, which says whether it dealt with it: one it didn't,
    /// the program writes to its stderr (see `Probing.defineDbg`). `nanyx run --dbg-to` writes them to a channel.
    let runBinaryWithDbg (io: ProgramIo) (arguments: string list) (directories: string list) (wasm: byte array) (dbg: DbgHit -> bool) : Result<unit, RunError> =
        executeInspecting CancellationToken.None io arguments directories (Binary wasm) None ignore ignore None None dbg None |> fst

    /// `runBinaryWithDbg`, interrupted if it is still running when `stop` is cancelled, when it ends as `Stopped`.
    let runBinaryUntil (stop: CancellationToken) (io: ProgramIo) (arguments: string list) (directories: string list) (wasm: byte array) (dbg: DbgHit -> bool) : Result<unit, RunError> =
        executeInspecting stop io arguments directories (Binary wasm) None ignore ignore None None dbg None |> fst

    /// `runBinary`, with the program's debug probes answered by `listener` (see `IProbeListener`).
    let runListening (io: ProgramIo) (arguments: string list) (directories: string list) (wasm: byte array) (listener: IProbeListener) : Result<unit, RunError> =
        executeInspecting CancellationToken.None io arguments directories (Binary wasm) None ignore ignore (Some listener) None Probing.leftToProgram None |> fst

    /// Runs the module `wasm`, which exports its start function as `start`, with its debug probes answered by `listener`,
    /// and the imports `define` defines beside the runtime's: a browser app's update under the debugger, given
    /// `nanyx:browser` by the runtime rather than by a page (see `BrowserStep`).
    let runListeningWith (define: Linker -> unit) (io: ProgramIo) (arguments: string list) (directories: string list) (wasm: byte array) (start: string) (listener: IProbeListener) : Result<unit, RunError> =
        let mutable finish = ignore
        try
            executeIn CancellationToken.None (fun store -> finish <- configureIo io arguments directories store) define (Binary wasm) (Some start) ignore ignore (Some listener) None Probing.leftToProgram None |> fst
        finally
            finish ()

    /// `runBinary`, with Wasmtime's guest profiler sampling the run every `profileInterval`, giving `profiled` the profile,
    /// in the Firefox profiler's format, once it has stopped, or why it couldn't be written (see `GuestProfiler`).
    let runProfiled (io: ProgramIo) (arguments: string list) (directories: string list) (wasm: byte array) (profiled: Result<byte array, string> -> unit) (dbg: DbgHit -> bool) : Result<unit, RunError> =
        executeInspecting CancellationToken.None io arguments directories (Binary wasm) None ignore ignore None (Some profiled) dbg None |> fst

    /// Runs the module `wasm`, which exports its start function as `start` rather than running it when instantiated, with
    /// its calls of WASI recorded or replayed as `mode` says (see `RecordedImports`).
    let runRecorded (io: ProgramIo) (arguments: string list) (directories: string list) (wasm: byte array) (start: string) (mode: RecordingMode) : Result<unit, RunError> =
        executeInspecting CancellationToken.None io arguments directories (Binary wasm) (Some start) ignore ignore None None Probing.leftToProgram (Some (mode, RecordingWatch.none)) |> fst

    /// `wentLive`, told where a replay went live as a `LiveFrom`, with the stack of its trap by `table`.
    let private telling (table: SpanTable option) (wentLive: LiveFrom -> unit) (went: WentLive) =
        wentLive { Reason = went.Reason; Call = went.Call; Answered = went.Answered; Stack = went.Trap |> Option.map (stackOf table) |> Option.defaultValue [] }

    /// `runRecorded`, replaying `entries`, a recording's, and going on live where the program diverges from it, rather
    /// than stopping (#3784): from the call the recording doesn't have, or the first past its end, each call is made for
    /// real. `wentLive` is told where, once, if it does.
    let runReplayingLive
        (io: ProgramIo)
        (arguments: string list)
        (directories: string list)
        (wasm: byte array)
        (start: string)
        (entries: Entry list)
        (wentLive: LiveFrom -> unit)
        : Result<unit, RunError> =
        let watch = { RecordingWatch.none with WentLive = Some (telling (spanTable (Binary wasm)) wentLive) }
        executeInspecting CancellationToken.None io arguments directories (Binary wasm) (Some start) ignore ignore None None Probing.leftToProgram (Some (Replaying entries, watch)) |> fst

    /// A run of `nanyx run --watch` (#3786): `runBinaryUntil` for a module, `wasm`, that exports its start function as
    /// `start`, its calls of what is outside it written to `writer`, a recording, as it runs. With `replayed`, a recording
    /// of an earlier run, each call is answered from that first, as `runReplayingLive` answers it, going on live where the
    /// program diverges, and `wentLive` is told where; `answered` is told, once it ends, how many recorded calls it
    /// answered. What the program writes is made and left out of what is checked (see `RecordingWatch.WritesUnchecked`),
    /// as the program has changed since. Each `dbg` the program reaches is given to `dbg` (see `runBinaryWithDbg`).
    let runWatched
        (stop: CancellationToken)
        (io: ProgramIo)
        (arguments: string list)
        (directories: string list)
        (wasm: byte array)
        (start: string)
        (dbg: DbgHit -> bool)
        (replayed: Entry list option)
        (writer: IO.BinaryWriter)
        (answered: int -> unit)
        (wentLive: LiveFrom -> unit)
        : Result<unit, RunError> =
        let mode =
            match replayed with
            | Some entries ->
                Replaying entries,
                { RecordingWatch.none with
                    WritesUnchecked = true
                    WentLive = Some (telling (spanTable (Binary wasm)) wentLive)
                    RecordsTo = Some writer
                    Answered = answered }
            | None -> Recording writer, RecordingWatch.none
        executeInspecting stop io arguments directories (Binary wasm) (Some start) ignore ignore None None dbg (Some mode) |> fst

    /// `runListening` for a module, `wasm`, that exports its start function as `start`, recorded or replayed as `mode`
    /// says (see `runRecorded`): each call marked with the statement probes the program has passed, and given to `called`.
    /// A replay writes what the program writes only while `echoes` says.
    /// A replay that diverges tells `listener` as a crash does, before it stops the program.
    let runListeningRecorded
        (io: ProgramIo)
        (arguments: string list)
        (directories: string list)
        (wasm: byte array)
        (start: string)
        (listener: IProbeListener)
        (mode: RecordingMode)
        (called: string * string -> Call -> unit)
        (echoes: unit -> bool)
        : Result<unit, RunError> =
        let steps = ref 0L
        let counting =
            { new IProbeListener with
                member _.Probe probe =
                    if probe.Kind = Statement then steps.Value <- steps.Value + 1L
                    listener.Probe probe
                member _.Local(name, text) = listener.Local(name, text)
                member _.Written() = listener.Written()
                member _.Crashed message = listener.Crashed message }
        let watch = { RecordingWatch.none with Step = Some (fun () -> steps.Value); Called = called; Diverging = listener.Crashed; Echoes = echoes }
        executeInspecting CancellationToken.None io arguments directories (Binary wasm) (Some start) ignore ignore (Some counting) None Probing.leftToProgram (Some (mode, watch)) |> fst

    /// The imports of the module `wasm` a recording can't hold yet (see `RecordedImports.unsupported`), or why it isn't a
    /// module.
    let unrecordable (wasm: byte array) : Result<string list, RunError> =
        use engine = new Engine()
        compile engine (Binary wasm) |> Result.map (fun module' -> use module' = module' in RecordedImports.unsupported module')

    /// What `runCounting` gives, for any `Program`.
    let private counting (io: ProgramIo) (arguments: string list) (directories: string list) (start: string) (globals: string array) (dbg: DbgHit -> bool) (program: Program) =
        executeInspecting
            CancellationToken.None
            io
            arguments
            directories
            program
            (Some start)
            (fun instance ->
                globals |> Array.map (fun name -> instance |> Option.map (fun instance -> int (globalValue instance name)) |> Option.defaultValue 0))
            (fun instance ->
                { Globals = globals |> Array.map (globalValue instance)
                  MemoryBytes =
                    match instance.GetMemory "memory" with
                    | null -> 0L
                    | memory -> memory.GetSize() * 65536L })
            None
            None
            dbg
            None

    /// Runs the module described by `wat`, which exports its start function as `start` rather than running it when
    /// instantiated, and gives the values of its exported `i32` globals `globals` once `start` has returned, as
    /// `runReading` does, and the `HeapCounters` the program left, with `globals` read from them, however it stopped:
    /// `None` only when the module was never instantiated.
    let runCounting
        (io: ProgramIo)
        (arguments: string list)
        (directories: string list)
        (start: string)
        (globals: string array)
        (wat: string)
        : Result<int array, RunError> * HeapCounters option =
        counting io arguments directories start globals Probing.leftToProgram (Text wat)

    /// `runCounting` for a module in the binary format, `wasm`, with each `dbg` it reaches given to `dbg` (see
    /// `runBinaryWithDbg`).
    let runCountingBinary
        (io: ProgramIo)
        (arguments: string list)
        (directories: string list)
        (start: string)
        (globals: string array)
        (dbg: DbgHit -> bool)
        (wasm: byte array)
        : Result<int array, RunError> * HeapCounters option =
        counting io arguments directories start globals dbg (Binary wasm)

    /// Runs the module described by `wat`, which exports its start function as `start` rather than running it when
    /// instantiated, and gives the values of its exported `i32` globals `globals` once `start` has returned. A global
    /// the module does not export counts as 0: a module that never allocates has no allocation counters. So does every
    /// global of a program that ended itself with exit code 0, which leaves what it allocated as it is.
    let runReading (io: ProgramIo) (arguments: string list) (directories: string list) (start: string) (globals: string array) (wat: string) : Result<int array, RunError> =
        runCounting io arguments directories start globals wat |> fst

    /// `runReading` for a module in the binary format, `wasm`.
    let runBinaryReading (io: ProgramIo) (arguments: string list) (directories: string list) (start: string) (globals: string array) (wasm: byte array) : Result<int array, RunError> =
        counting io arguments directories start globals Probing.leftToProgram (Binary wasm) |> fst
