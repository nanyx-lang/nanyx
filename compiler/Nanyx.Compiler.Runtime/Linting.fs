namespace Nanyx.Runtime

open System
open System.Threading
open Wasmtime

/// Running a lint build, whose host imports the runtime's own `nanyx:lint` (the linter host, `nanyx.analysis.host`):
/// each run lints one module, in an instance of its own, asking the compiler about it. The data that crosses is in the
/// compiler's binary form (`NyxCompiler.LintData`), which this module only moves. The functions of `nanyx:lint`:
///
/// - `ask(question: i32, length: i32) -> i32`, the `length` bytes at `question` the question, and the length of its
///   answer back;
/// - `answer(at: i32)`, which writes the answer to the last question at `at`;
/// - `report(reports: i32, length: i32)`, the `length` bytes at `reports` the linter's reports.
module WasmLinter =
    /// The import module's name.
    [<Literal>]
    let moduleName = "nanyx:lint"

    /// How long a linter may take over one module before it is stopped.
    let defaultTimeout = TimeSpan.FromSeconds 10.0

    /// Defines `nanyx:lint` in `linker`, answering with `answer` and keeping what it reports in `reports`. A question
    /// `answer` can't answer traps, with why.
    let private define (linker: Linker) (answer: byte array -> Result<byte array, string>) (reports: byte array option ref) =
        let pending = ref Array.empty<byte>
        let read (memory: Memory) (address: int) (length: int) = memory.GetSpan(int64 address, length).ToArray()
        linker.DefineFunction(
            moduleName,
            "ask",
            CallerFunc<int, int, int>(fun caller address length ->
                match answer (read (caller.GetMemory "memory") address length) with
                | Ok bytes ->
                    pending.Value <- bytes
                    bytes.Length
                | Error message -> raise (WasmtimeException message))
        )
        linker.DefineFunction(
            moduleName,
            "answer",
            CallerAction<int>(fun caller address -> pending.Value.CopyTo((caller.GetMemory "memory").GetSpan(int64 address, pending.Value.Length)))
        )
        linker.DefineFunction(moduleName, "report", CallerAction<int, int>(fun caller address length -> reports.Value <- Some(read (caller.GetMemory "memory") address length)))

    /// Runs the lint build `module'`, compiled for `engine` with the epoch interruption that stops it after `timeout`,
    /// its places in `table`, on a thread with the stack a program runs with, answering its questions with `answer`: it
    /// instantiates it and calls the start it exports as `start`. Gives the bytes of what it reports, or why it gave none.
    let runIn (engine: Engine) (module': Module) (table: SpanTable option) (timeout: TimeSpan) (start: string) (answer: byte array -> Result<byte array, string>) : Result<byte array, RunError> =
        ProgramStack.run <| fun () ->
            let input = IO.Path.GetTempFileName()
            let printed = new IO.MemoryStream()
            let errors = new IO.MemoryStream()
            let mutable finish = ignore
            let reports = ref None
            let outcome =
                try
                    use linker = new Linker(engine)
                    use store = new Store(engine)
                    linker.DefineWasi()
                    define linker answer reports
                    AsyncImport.define linker (AsyncImport.Waits())
                    Probing.define linker table None
                    let reported = ref None
                    CrashImport.define linker reported (ref false)
                    finish <- WasmRunner.configureIo (Redirected(input, printed, errors, [])) [ "lint" ] [] store
                    store.SetEpochDeadline 1UL
                    use _ = new Timer((fun _ -> engine.IncrementEpoch()), null, timeout, Timeout.InfiniteTimeSpan)
                    try
                        match linker.Instantiate(store, module').GetAction start with
                        | null -> Error(InvalidModule $"it exports no '{start}'")
                        | run ->
                            run.Invoke()
                            Ok ()
                    with
                    | :? WasmtimeException as ex when WasmRunner.exitedCleanly ex -> Ok ()
                    | :? TrapException as trap when trap.Type = TrapCode.Interrupt ->
                        Error(Trapped($"it took longer than {timeout.TotalSeconds} seconds", []))
                    | :? WasmtimeException as ex when ex.ExitCode.HasValue -> Error(Exited ex.ExitCode.Value)
                    | :? WasmtimeException as ex -> Error(WasmRunner.trapped table reported.Value ex)
                finally
                    finish ()
                    IO.File.Delete input
            match outcome, reports.Value with
            | Ok (), Some bytes -> Ok bytes
            | Ok (), None -> Error(Trapped("it finished without reporting", []))
            | Error error, _ -> Error error

    /// The file in `directory` that keeps the lint build `wasm` as Wasmtime compiled it: named by the build's SHA-256, this
    /// Wasmtime's version and the machine's kind, since a compiled module is only another Wasmtime's or another machine's
    /// to refuse.
    let compiledFile (directory: string) (wasm: byte array) : string =
        let sha = Convert.ToHexString(Security.Cryptography.SHA256.HashData wasm).ToLowerInvariant()
        let wasmtime = typeof<Engine>.Assembly.GetName().Version
        IO.Path.Combine(directory, $"{sha}-{wasmtime}-{Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}.cwasm")

    /// The lint build `wasm` compiled for `engine`: read from `compiledFile` in `kept`, if a directory is given and the
    /// file is there and this engine's to read, or else compiled now, and written there for the next process. Compiling a
    /// linter is most of what a command's first lint costs. A file that can't be read or written is no error: the build
    /// is compiled as it would have been.
    let private compiledFor (engine: Engine) (kept: string option) (wasm: byte array) : Result<Module, RunError> =
        let read (file: string) =
            try
                if IO.File.Exists file then Some(Module.DeserializeFile(engine, "nanyx", file)) else None
            with
            | :? WasmtimeException
            | :? IO.IOException
            | :? UnauthorizedAccessException -> None
        let write (file: string) (module': Module) =
            try
                IO.Directory.CreateDirectory(IO.Path.GetDirectoryName file) |> ignore
                // Written beside it first, so that another process never reads half of it.
                let partial = $"{file}.{Guid.NewGuid():N}"
                IO.File.WriteAllBytes(partial, module'.Serialize())
                IO.File.Move(partial, file, true)
            with
            | :? WasmtimeException
            | :? IO.IOException
            | :? UnauthorizedAccessException -> ()
        match kept |> Option.map (fun directory -> compiledFile directory wasm) with
        | None -> WasmRunner.compile engine (Binary wasm)
        | Some file ->
            match read file with
            | Some module' -> Ok module'
            | None ->
                WasmRunner.compile engine (Binary wasm)
                |> Result.map (fun module' ->
                    write file module'
                    module')

    /// The lint build `wasm`, which exports its start as `start`, compiled once, as a function that lints a module: given
    /// the answers to its questions, it runs the build in an instance of its own, as `runIn` does, with `defaultTimeout`.
    /// Or why the build can't be run. With `kept`, a directory, the compiled build is kept there (see `compiledFor`).
    let compileKeptIn (kept: string option) (start: string) (wasm: byte array) : Result<(byte array -> Result<byte array, string>) -> Result<byte array, RunError>, RunError> =
        let engine = ProgramStack.optimisingEngine (fun config -> config.WithEpochInterruption true)
        match compiledFor engine kept wasm with
        | Error error -> Error error
        | Ok module' ->
            let table = SpanTable.read wasm
            Ok(fun answer -> runIn engine module' table defaultTimeout start answer)

    /// `compileKeptIn`, keeping nothing.
    let compile (start: string) (wasm: byte array) = compileKeptIn None start wasm

    /// Why a lint build gave no reports, as the `linterFailed` it is reported as says it, after "failed: ".
    let describe (error: RunError) =
        match error with
        | Crashed(Some message, _, _) -> $"it crashed: {message}"
        | Crashed(None, _, _) -> "it crashed"
        | Trapped(message, _) -> message
        | InvalidModule message -> $"its lint build isn't a valid module: {message}"
        | OutOfMemory -> "it ran out of memory"
        | StackOverflow(Some name) -> $"it ran out of stack in '{name}'"
        | StackOverflow None -> "it ran out of stack"
        | ArithmeticError(fault, name, _) -> WasmRunner.describeFault fault name
        | Exited code -> $"it exited with {code}"
        | CannotServe(port, reason) -> $"it can't serve on port {port}: {reason}"
        | ReplayDiverged(message, _) -> $"its replay diverged: {message}"
        | Stopped -> "it was stopped"

    /// `compileKeptIn`, with why it failed, or why a run did, as `describe` says it: how the CLI loads a linter package's
    /// lint build (see `NyxCompiler.LintRunner`), keeping it compiled in `kept`.
    let loadKeptIn (kept: string option) (start: string) (wasm: byte array) : Result<(byte array -> Result<byte array, string>) -> Result<byte array, string>, string> =
        compileKeptIn kept start wasm |> Result.map (fun run answer -> run answer |> Result.mapError describe) |> Result.mapError describe

    /// `loadKeptIn`, keeping nothing.
    let load (start: string) (wasm: byte array) = loadKeptIn None start wasm
