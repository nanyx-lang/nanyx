namespace Nanyx.Runtime

open System
open System.IO
open System.Net
open System.Text
open System.Threading
open System.Threading.Tasks
open Nanyx.Runtime.Recording
open Wasmtime

/// How a served program's requests are traced (#3199): the name its build exports its start function by, and what is
/// given each request's trace, with the request's method and path, once it is answered.
type RequestTracing =
    { Start: string
      Save: string -> string -> Entry list -> unit }

/// What the debugger is given of a served program it debugs (`nanyx run --debug`, see `WasmServer.serveDebugging`): the
/// listener that answers the probes of the request being answered, and what it is told as requests come and go, each by
/// its number, from 1, in the order they came.
type ServingDebugger =
    { Listener: IProbeListener
      /// A request has come, named by its method and path, `GET /todos/3`, and waits its turn.
      Arrived: int -> string -> unit
      /// The request's turn has come: its instance is about to run, the one before it gone.
      Starting: int -> unit
      /// The request is answered, or the server stopped before it was.
      Answered: int -> unit }

/// The browser app a served program serves beside its routes, as the HTTP host's `client` setting names one: the
/// directory its page was built into, and the number of the build being served, which goes up each time it is built
/// again, for the page to reload (see `SiteServer`).
type ClientSite =
    { Directory: string
      Build: unit -> int }

/// A build of a served program: its compiled module and its places, its number, from 1, and how many requests it is
/// answering. The connections its requests give back are kept in a pool of its own, closed when the build is freed: what
/// a client gave back with one, another build may read differently.
///
/// What its requests keep in a `MemoryCache` is the build's own too, for the same reason.
type ServedBuild internal (module': Module, table: SpanTable option, number: int) =
    member val internal Answering = 0 with get, set
    member val internal Superseded = false with get, set
    member val internal Pool = new ConnectionPool(PoolLimits.Standard)
    member val internal Cache = MemoryCache()
    member _.Module = module'
    member _.Table = table
    member _.Number = number

/// The build a served program's requests are answered with, which `nanyx run --watch` swaps for a new one on each change
/// (`Swap`) while the listener goes on listening, so no connection is dropped and the port never closes. A request starts
/// on the build being served and finishes on it, whatever is swapped in meanwhile; a build swapped out is freed when its
/// last request ends. For a moment requests of both builds run at once, and share the `KeyValue` store.
type ServedProgram internal (engine: Engine, first: ServedBuild) =
    let gate = obj ()
    let mutable current = first
    let mutable freed = 0

    /// Frees `build`, swapped out, once it answers no request.
    let freeIfDone (build: ServedBuild) =
        if build.Superseded && build.Answering = 0 then
            (build.Pool :> IDisposable).Dispose()
            build.Module.Dispose()
            freed <- freed + 1

    /// The build a request starts on, which holds it until the request is answered (see `Release`).
    member internal _.Acquire() =
        lock gate (fun () ->
            current.Answering <- current.Answering + 1
            current)

    /// Lets go of `build`, which a request has finished on.
    member internal _.Release(build: ServedBuild) =
        lock gate (fun () ->
            build.Answering <- build.Answering - 1
            freeIfDone build)

    /// The number of the build new requests go to.
    member _.Build = lock gate (fun () -> current.Number)

    /// How many builds swapped out have been freed, their last request answered.
    member _.Freed = lock gate (fun () -> freed)

    /// Compiles `program` beside the build being served and, once it compiles, gives new requests to it, and gives its
    /// number. A program that doesn't compile is never loaded: the build being served goes on serving, and why is given.
    member _.Swap(program: Program) : Result<int, RunError> =
        match WasmRunner.compile engine program with
        | Error error -> Error error
        | Ok module' ->
            lock gate (fun () ->
                let old = current
                current <- ServedBuild(module', WasmRunner.spanTable program, old.Number + 1)
                old.Superseded <- true
                freeIfDone old
                Ok current.Number)

    /// Frees the build being served, once serving has stopped.
    member internal _.Stop() =
        lock gate (fun () ->
            current.Superseded <- true
            freeIfDone current)

/// Serving a program whose host answers HTTP requests, as the HTTP host (`nanyx.http.host`) does, for local development.
/// Such a host imports the runtime's own `nanyx:serve`: each request is answered by a fresh instance of the program,
/// whose start function runs the host's `run`, which takes the request through `nanyx:serve` and gives back the
/// response. Nothing is shared between requests, so they are answered at the same time, each in its own store. An
/// instance that stops without answering, because it trapped or exited, is answered with a 500, and the server carries
/// on. The functions of `nanyx:serve`:
///
/// - `requestLength() -> i32`, the length in bytes of the request the instance answers, written as
///   `nanyx.http/wire` reads it;
/// - `request(destination: i32)`, which copies it to `destination`;
/// - `respond(response: i32, length: i32)`, which gives the response written in the `length` bytes at `response`.
///
/// What a program keeps from one request to the next it keeps in the store the server is given, through
/// `nanyx:keyvalue` (see `KeyValueImport`), or for a while in the build's `MemoryCache`, and the connections it gives back
/// are kept for later requests (see `ConnectionPool`): the three things the requests' instances share.
module WasmServer =
    /// The import module's name.
    [<Literal>]
    let moduleName = RecordedImports.serveModule

    /// Whether the program in the WebAssembly text `wat` answers HTTP requests: its host imports `nanyx:serve`.
    let serves (wat: string) = wat.Contains $"(import \"{moduleName}\""

    /// The headers the listener writes itself, which a response's own are not copied over.
    let private ownHeaders = set [ "content-length"; "transfer-encoding"; "connection"; "keep-alive" ]

    /// Writes `status`, `headers` and `body` as the answer to `context`.
    let private reply (context: HttpListenerContext) (status: int) (headers: (string * string) list) (body: byte array) =
        let response = context.Response
        response.StatusCode <- status
        for name, value in headers do
            if not (ownHeaders.Contains(name.ToLowerInvariant())) then
                response.Headers.Add(name, value)
        response.ContentLength64 <- int64 body.Length
        response.OutputStream.Write(body, 0, body.Length)
        response.Close()

    /// The request `context` holds, written as the program's host reads it.
    let private incoming (context: HttpListenerContext) =
        let request = context.Request
        use body = new MemoryStream()
        request.InputStream.CopyTo body
        let headers = [ for name in request.Headers.AllKeys -> name.ToLowerInvariant(), request.Headers.[name] ]
        HttpImport.writtenRequest request.HttpMethod (request.Url.ToString()) headers (body.ToArray())

    /// What is done with a request's calls of what is outside it.
    type private Answering =
        /// They are made, as a program's are.
        | Untraced
        /// They are made and recorded, its start called by the name given, once the wrappers are connected.
        | Traced of start: string
        /// None is made: each is answered from a trace's calls, but for what it writes, as a trace is replayed (see
        /// `RecordingWatch.WritesUnchecked`), its start called by the name given.
        | ReplayedFrom of start: string * Entry list

    /// Answers `request`, a request written as `nanyx.http/wire` reads it, with a fresh instance of `module'`, run with
    /// the standard streams `io` and the command-line arguments `arguments`, and the key-value store `keyValue`, the connections it borrows from `pool`, the cache `cache`, its places
    /// in `table`, its calls dealt with as `answering` says, and each `dbg` it reaches given to `dbg`. `gate` is held while
    /// what the instance wrote to redirected streams is copied to them. Under the debugger, its probes and its crash are
    /// given to `listener`. Gives how it ended, the response it gave, if it gave one, and its calls, ended by how it ended,
    /// when they were recorded.
    let private answerRequest engine (module': Module) (table: SpanTable option) io arguments (keyValue: KeyValueImport.Store) (pool: ConnectionPool) (cache: MemoryCache) (gate: obj) (answering: Answering) (listener: IProbeListener option) (dbg: DbgHit -> bool) (request: byte array) =
        let response = ref None
        let mutable finish = ignore
        use recorded = new MemoryStream()
        use writer = new BinaryWriter(recorded)
        // The functions of `nanyx:serve`, `nanyx:keyvalue` and `nanyx:memorycache`, in the program's linker, or in the trampoline's when its
        // calls are traced or replayed.
        let defineServe (linker: Linker) =
            KeyValueImport.define linker keyValue
            MemoryCacheImport.define linker cache
            linker.DefineFunction(moduleName, "requestLength", Func<int>(fun () -> request.Length))
            linker.DefineFunction(
                moduleName,
                "request",
                CallerAction<int>(fun caller destination ->
                    request.AsSpan().CopyTo((caller.GetMemory "memory").GetSpan(int64 destination, request.Length))))
            linker.DefineFunction(
                moduleName,
                "respond",
                CallerAction<int, int>(fun caller address length ->
                    response.Value <- Some((caller.GetMemory "memory").GetSpan(int64 address, length).ToArray())))
        let outcome =
            try
                use linker = new Linker(engine)
                use store = new Store(engine)
                use connections = new TcpImport.Connections(pool)
                // A traced or replayed request's calls, its request among them, go through wrappers, connected to the
                // real calls once the instance is made, before its start function runs (see `RecordedImports`).
                let session, start =
                    match answering with
                    | Untraced -> None, None
                    | Traced start ->
                        RecordingFile.writeHeader writer { FormatVersion = RecordingFile.formatVersion; CompilerVersion = ""; ProgramHash = [||] }
                        Some(RecordedImports.define linker module' (Recording writer) RecordingWatch.none), Some start
                    | ReplayedFrom(start, entries) ->
                        Some(RecordedImports.define linker module' (Replaying entries) { RecordingWatch.none with WritesUnchecked = true }), Some start
                if session.IsNone then
                    linker.DefineWasi()
                    let waits = AsyncImport.Waits()
                    AsyncImport.define linker waits
                    HttpImport.define linker waits
                    TcpImport.define linker waits connections
                    defineServe linker
                Probing.define linker table listener
                let reported = ref None
                CrashImport.defineWith linker reported (ref false) (ref None) (fun message -> listener |> Option.iter (fun listener -> listener.Crashed message))
                Probing.defineDbg linker dbg
                finish <- WasmRunner.configureIo io arguments [] store
                try
                    let instance = linker.Instantiate(store, module')
                    match session, start with
                    | Some session, Some start ->
                        RecordedImports.connect engine store module' instance connections defineServe session
                        match instance.GetAction start with
                        | null -> ()
                        | start -> start.Invoke()
                    | _ -> ()
                    Ok()
                with
                | :? WasmtimeException as ex when WasmRunner.exitedCleanly ex -> Ok()
                | :? WasmtimeException as ex when ex.ExitCode.HasValue -> Error(Exited ex.ExitCode.Value)
                | :? WasmtimeException as ex -> Error(WasmRunner.trapped table reported.Value ex)
            finally
                lock gate finish
        let calls =
            match answering with
            | Traced _ ->
                writer.Flush()
                match RecordingFile.read (recorded.ToArray()) with
                | Ok(_, entries) -> Some(entries @ [ Ended(match outcome with Ok() -> 0 | Error _ -> 1) ])
                | Error _ -> None
            | _ -> None
        outcome, response.Value, calls

    /// Why an instance stopped without answering, as the server's log says it.
    let private stoppedText (error: RunError) =
        match error with
        | Exited code -> $"it exited with code {code}"
        | Trapped(message, stack) -> message + WasmRunner.stackText stack
        | Crashed(message, place, stack) ->
            let at = place |> Option.map (fun (file, line, column) -> $" at {file}:{line}:{column}") |> Option.defaultValue ""
            let why = message |> Option.map (fun message -> $": {message}") |> Option.defaultValue ""
            $"it crashed{at}{why}" + WasmRunner.stackText stack
        | OutOfMemory -> "it ran out of memory"
        | StackOverflow _ -> "it ran out of stack"
        | ArithmeticError(fault, functionName, stack) -> WasmRunner.describeFault fault functionName + WasmRunner.stackText stack
        | other -> string other

    /// Answers the request `context` holds with a fresh instance of `module'`, run with the standard streams `io` and
    /// the command-line arguments `arguments`, the key-value store `keyValue`, the connections of `pool` and the cache `cache`; a request it doesn't answer is a 500,
    /// and why is given to `report`, as is what its `dbg`s print. With `tracing`, its calls are recorded, and its trace
    /// given to `tracing.Save`. `gate` is held while what the instance wrote to redirected streams is copied to them.
    /// Under the debugger, its probes are given to `listener`. With `client`, a request the program answers with a 404 is
    /// answered with the client's file, if it names one (see `SiteServer.tryAnswer`).
    let private answerWithProgram engine (module': Module) (table: SpanTable option) io arguments (keyValue: KeyValueImport.Store) (pool: ConnectionPool) (cache: MemoryCache) (gate: obj) (report: string -> unit) (tracing: RequestTracing option) (listener: IProbeListener option) (client: ClientSite option) (context: HttpListenerContext) =
        let what = $"{context.Request.HttpMethod} {context.Request.Url.PathAndQuery}"
        let answering = match tracing with Some tracing -> Traced tracing.Start | None -> Untraced
        // What the handler's `dbg` prints goes to the server's log, with the request, and never into the response.
        let dbg (hit: DbgHit) =
            if hit.Kind <> FunctionEntered then report $"dbg ({what}): {hit}"
            true
        let outcome, response, calls = answerRequest engine module' table io arguments keyValue pool cache gate answering listener dbg (incoming context)
        // The request's trace, however it ended.
        match tracing, calls with
        | Some tracing, Some calls -> tracing.Save context.Request.HttpMethod context.Request.Url.PathAndQuery calls
        | _ -> ()
        match outcome, response |> Option.bind HttpImport.responseOf with
        | Ok(), Some(404, _, _) when client |> Option.exists (fun client -> SiteServer.answers client.Directory context.Request.Url.AbsolutePath) ->
            SiteServer.tryAnswer client.Value.Directory client.Value.Build context |> ignore
        | Ok(), Some(status, headers, body) -> reply context status headers body
        | Ok(), None ->
            report $"error: the program gave no response to {what}"
            reply context 500 [ "Content-Type", "text/plain; charset=utf-8" ] (Encoding.UTF8.GetBytes "Internal Server Error")
        | Error why, _ ->
            report $"error: the program stopped while answering {what}: {stoppedText why}"
            reply context 500 [ "Content-Type", "text/plain; charset=utf-8" ] (Encoding.UTF8.GetBytes "Internal Server Error")

    /// `answerWithProgram`, but that with `client`, the server's own paths are answered without the program: the number
    /// of the client's build at `SiteServer.reloadPath`, which the page asks for twice a second, and the relay of its
    /// timeline (see `SiteServer.isOwnPath`).
    let private answer engine module' table io arguments keyValue pool cache gate report tracing listener (client: ClientSite option) (context: HttpListenerContext) =
        match client with
        | Some client when SiteServer.isOwnPath context.Request.Url.AbsolutePath -> SiteServer.tryAnswer client.Directory client.Build context |> ignore
        | _ -> answerWithProgram engine module' table io arguments keyValue pool cache gate report tracing listener client context

    /// A request's trace replayed (see `replay`): how the instance ended, the response it gave, as its status, headers and
    /// body, if it gave one, and each `dbg` and value it showed, in order.
    type ReplayedRequest =
        { Outcome: Result<unit, RunError>
          Response: (int * (string * string) list * byte array) option
          Dbg: DbgHit list }

    /// Replays a request's trace, `entries`, in `program`, a served program built with its start exported as `start`:
    /// answers the request the trace holds with one fresh instance, run with the standard streams `io` and the
    /// command-line arguments `arguments`, each call answered from the trace and none made, but for what it writes. What it
    /// reads from the key-value store is answered from the trace too, and what it keeps there isn't kept. A call the trace
    /// doesn't have stops it, as a replay that diverged.
    let replay (io: ProgramIo) (arguments: string list) (program: Program) (start: string) (entries: Entry list) : Result<ReplayedRequest, RunError> =
        use engine = ProgramStack.engine id
        match WasmRunner.compile engine program with
        | Error error -> Error error
        | Ok module' ->
            use module' = module'
            use pool = new ConnectionPool(PoolLimits.Standard)
            let hits = ResizeArray<DbgHit>()
            let dbg (hit: DbgHit) =
                lock hits (fun () -> hits.Add hit)
                true
            let outcome, response, _ =
                ProgramStack.run (fun () -> answerRequest engine module' (WasmRunner.spanTable program) io arguments (KeyValueImport.Store.InMemory()) pool (MemoryCache()) (obj ()) (ReplayedFrom(start, entries)) None dbg [||])
            Ok { Outcome = outcome; Response = response |> Option.bind HttpImport.responseOf; Dbg = List.ofSeq hits }

    /// Serves `program` on `port` of this machine until `stop` is cancelled, answering each request with a fresh
    /// instance of it, with the standard streams `io` and the command-line arguments `arguments`, its name first. Once it
    /// is listening, it calls `listening` with where; it gives what goes wrong to `report`, and what each request's `dbg`s
    /// print, with the request (see `Probing.defineDbg`). With `tracing`, each request's calls are recorded, and its trace
    /// given to `tracing.Save` once it is answered. What the requests keep is kept in `keyValue`. With `client`, the
    /// browser app's page is served beside the program's routes, wherever none of them matches (see `answer`). Once it is
    /// listening, it gives `serving` the build it serves, which a new one can be swapped in for (see `ServedProgram`).
    let serve
        (io: ProgramIo)
        (arguments: string list)
        (program: Program)
        (keyValue: KeyValueImport.Store)
        (port: int)
        (stop: CancellationToken)
        (listening: string -> unit)
        (report: string -> unit)
        (tracing: RequestTracing option)
        (client: ClientSite option)
        (serving: ServedProgram -> unit)
        : Result<unit, RunError> =
        use engine = ProgramStack.engine id
        match WasmRunner.compile engine program with
        | Error error -> Error error
        | Ok module' ->
            let served = ServedProgram(engine, ServedBuild(module', WasmRunner.spanTable program, 1))
            match SiteServer.listen port with
            | Error reason ->
                served.Stop()
                Error(CannotServe(port, reason))
            | Ok(listener, address) ->
                listening address
                serving served
                let gate = obj ()
                let answering = Collections.Concurrent.ConcurrentDictionary<Task, unit>()
                try
                    try
                        while not stop.IsCancellationRequested do
                            let context = listener.GetContextAsync().WaitAsync(stop).GetAwaiter().GetResult()
                            // Each instance runs on a thread of its own, so that one whose handler waits, on an
                            // outbound request say, holds only that thread, not one the listener needs, and with
                            // the stack a program runs with (see `ProgramStack`).
                            let task =
                                Task.Factory.StartNew(
                                    (fun () ->
                                        // The request finishes on the build it starts on, whatever is swapped in meanwhile.
                                        let build = served.Acquire()
                                        try ProgramStack.run (fun () -> answer engine build.Module build.Table io arguments keyValue build.Pool build.Cache gate report tracing None client context)
                                        finally served.Release build),
                                    TaskCreationOptions.LongRunning)
                            answering.TryAdd(task, ()) |> ignore
                            task.ContinueWith(fun (finished: Task) -> answering.TryRemove finished |> ignore) |> ignore
                    with :? OperationCanceledException -> ()
                finally
                    Task.WaitAll(answering.Keys |> Array.ofSeq, TimeSpan.FromSeconds 5.0) |> ignore
                    SiteServer.close listener
                    served.Stop()
                Ok()

    /// `serve`, under the debugger (`nanyx run --debug`): `program`, built with debug probes, is served on `port` until
    /// `stop` is cancelled, and its requests are answered one at a time, on the thread that calls it, in the order they
    /// came, the others waiting their turn, so that a request stopped at a breakpoint never has another run beside it.
    /// Each request's probes and crash are given to `debugger.Listener`, and `debugger` is told as each comes, starts and
    /// is answered. No request is traced. What the debugger raises in a probe, to end the session, stops serving and is
    /// raised again.
    let serveDebugging
        (io: ProgramIo)
        (arguments: string list)
        (program: Program)
        (keyValue: KeyValueImport.Store)
        (port: int)
        (stop: CancellationToken)
        (listening: string -> unit)
        (report: string -> unit)
        (debugger: ServingDebugger)
        : Result<unit, RunError> =
        use engine = ProgramStack.engine id
        match WasmRunner.compile engine program with
        | Error error -> Error error
        | Ok module' ->
            use module' = module'
            use pool = new ConnectionPool(PoolLimits.Standard)
            let cache = MemoryCache()
            match SiteServer.listen port with
            | Error reason -> Error(CannotServe(port, reason))
            | Ok(listener, address) ->
                listening address
                let gate = obj ()
                let table = WasmRunner.spanTable program
                use waiting = new Collections.Concurrent.BlockingCollection<int * HttpListenerContext>()
                // The requests are taken as they come, each told to the debugger then, and answered in turn below.
                let accepting =
                    Thread(
                        (fun () ->
                            let mutable number = 0
                            try
                                while not stop.IsCancellationRequested do
                                    let context = listener.GetContextAsync().WaitAsync(stop).GetAwaiter().GetResult()
                                    number <- number + 1
                                    debugger.Arrived number $"{context.Request.HttpMethod} {context.Request.Url.PathAndQuery}"
                                    waiting.Add((number, context))
                            with _ -> ()),
                        IsBackground = true)
                accepting.Start()
                try
                    try
                        for number, context in waiting.GetConsumingEnumerable stop do
                            debugger.Starting number
                            try ProgramStack.run (fun () -> answer engine module' table io arguments keyValue pool cache gate report None (Some debugger.Listener) None context)
                            finally debugger.Answered number
                    with :? OperationCanceledException -> ()
                finally
                    SiteServer.close listener
                Ok()
