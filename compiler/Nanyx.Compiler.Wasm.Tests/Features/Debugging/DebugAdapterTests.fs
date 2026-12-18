/// `nanyx run --debug`'s Debug Adapter Protocol server (#2041, see `DebugServer`), driven by a client in the test as an
/// editor would drive it: breakpoints, stepping in, over and out, pausing, the stack, a frame's variables expanded, a
/// crash, and what the program writes.
module TranspilerWasmTests.Features.Debugging.DebugAdapter

open System
open System.Collections.Concurrent
open System.IO
open System.IO.Pipes
open System.Text.Json.Nodes
open System.Threading
open Xunit
open Nanyx.Runtime
open Nanyx.Runtime.Debugging
open Nanyx.Runtime.Recording
open Transpiler.Wasm.CodeGen
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

/// A package's program for a session: its build's entry, the package's root, which its files are named from, and how an
/// expression is evaluated in it.
type private PackageProgram =
    { Entry: NyxCompiler.CompileResult
      Root: string
      Evaluate: Lazy<EvaluationRequest -> Result<string, string>> }

/// How long a client waits for the debugger's next message before it takes it to have hung (#3727). Each wait is for
/// the message a test asserts on, not a time: the debugger may say nothing for a long while, as it compiles the program
/// and runs it to where it stops, which a machine running every test project at once makes slow. This is only there so
/// that a debugger that never answers fails the test rather than holding up `dotnet test`.
let private hung = TimeSpan.FromMinutes 5.0

/// A client of a session for one program, as an editor is: it sends requests and reads the responses and events. The
/// program is the script `file` in `directory`, or `package`'s, if it is given. Its run is recorded or replayed as
/// `recorded` says, if it says. A served program is served on the port `served` gives, each request a thread. A browser
/// app's recorded step, `step`, runs its update in place of the program's start (see `BrowserStep`), what its host tells
/// the page written as the program's output.
type private Client(directory: string, file: string, recorded: RecordingMode option, package: PackageProgram option, served: int option, step: string option) =
    let toServer = new AnonymousPipeServerStream(PipeDirection.Out)
    let fromServer = new AnonymousPipeServerStream(PipeDirection.In)
    let messages = new BlockingCollection<JsonObject>()
    let mutable sequence = 0
    let mutable exitCode = -1
    // What says the debugger's state, once the session has set up (see `DebugServer.serveDescribing`).
    let mutable state: unit -> string = fun () -> "not yet set up"
    let mutable evaluations = 0
    let listening = new ManualResetEventSlim()
    let notes = ConcurrentQueue<string>()
    let server =
        let options = { WasmOptions.Default with Places = true; Probes = true; CrashToRuntime = true; ExportStart = recorded.IsSome || step.IsSome }
        let wat =
            Nanyx.LargeStack.run (fun () ->
                match package with
                | Some package -> transpileTypedModuleWithOptions { options with SourceRoot = Some package.Root } package.Entry.Typed.Value |> fst
                | None -> transpileWatFileWith options (Path.Combine(directory, file)))
        let wasm = Transpiler.Wasm.WasmBinary.assemble wat
        let target =
            { Wasm = wasm
              Arguments = [ file ]
              Directories = [ directory ]
              FileOf = fun shown -> let path = Path.Combine(directory, shown) in if File.Exists path then Some path else None
              ShownOf =
                match package with
                | Some package -> fun path -> Path.GetRelativePath(package.Root, path).Replace('\\', '/')
                | None -> Path.GetFileName
              Report = fun error -> $"{error}\n", 1
              InTerminal = false
              Recorded = recorded |> Option.map (fun mode -> mode, CheckedExports.start)
              // The script compiled once an expression is evaluated, as the CLI does it (see `EvaluateCommand`).
              Evaluate =
                let evaluator =
                    match package with
                    | Some package -> package.Evaluate
                    | None ->
                        lazy
                            (let path = Path.Combine(directory, file)
                             let store = testStore ()
                             let evaluate = CliCommands.ScriptEvaluator(store, NyxCompiler.Script.compileFileReportingIn store NyxCompiler.CompileListener.none path, path, Func<string, string>(fun shown -> Path.Combine(directory, shown)))
                             evaluate)
                fun request ->
                    evaluations <- evaluations + 1
                    evaluator.Value request
              Tests = None
              Serve =
                served
                |> Option.map (fun port io debugger stop ->
                    WasmServer.serveDebugging io [ file ] (Binary wasm) (KeyValueImport.Store.InMemory()) port stop (fun _ -> listening.Set()) ignore debugger)
              Step = step |> Option.map (fun text io listener -> BrowserStep.runListening io wasm CheckedExports.start text (fun note -> notes.Enqueue note) listener) }
        let serverIn = new AnonymousPipeClientStream(PipeDirection.In, toServer.ClientSafePipeHandle)
        let serverOut = new AnonymousPipeClientStream(PipeDirection.Out, fromServer.ClientSafePipeHandle)
        Thread(
            (fun () ->
                exitCode <- DebugServer.serveDescribing serverIn serverOut target (fun describe -> state <- describe)
                serverOut.Dispose()),
            IsBackground = true)
    do
        server.Start()
        Thread(
            (fun () ->
                let mutable reading = true
                while reading do
                    match (try Dap.read fromServer with _ -> None) with
                    | Some message -> messages.Add message
                    | None ->
                        reading <- false
                        messages.CompleteAdding()),
            IsBackground = true)
            .Start()

    new(directory: string, file: string, recorded: RecordingMode option, package: PackageProgram option) = new Client(directory, file, recorded, package, None, None)

    /// What a browser app's host told the page, in order.
    member _.Notes = List.ofSeq notes

    /// Set once a served program is listening.
    member _.Listening = listening

    /// What the program has written, as `output` events, so far.
    member val Output = Text.StringBuilder()

    /// What the program has written to its standard output, so far. The debugger sends on what it writes to its
    /// standard output and error each as it reads it from that stream, so the two may come in another order than the
    /// program wrote them in (#3727): a test of what the program wrote reads one stream.
    member val StandardOutput = Text.StringBuilder()

    /// The directory the session's files are named from.
    member _.Directory = directory

    /// How many expressions the session has given the target to evaluate, each compiled.
    member _.Evaluations = evaluations

    /// The next message the predicate takes, recording what the program writes on the way.
    member this.Wait(predicate: JsonObject -> bool) =
        let mutable found = None
        while found.IsNone do
            let mutable message = null
            match messages.TryTake(&message, hung) with
            | true ->
                if Dap.text "type" message = Some "event" && Dap.text "event" message = Some "output" then
                    let text = message.["body"].["output"].GetValue<string>()
                    this.Output.Append text |> ignore
                    if Dap.text "category" message.["body"] = Some "stdout" then this.StandardOutput.Append text |> ignore
                if predicate message then found <- Some message
            | _ when messages.IsCompleted -> failwith $"The debugger ended its session first, the program having written:\n{this.Output}"
            // What the debugger had of the program then, to tell a pause it lost from a stop it never said (#3727).
            | _ -> failwith $"The debugger said nothing for {hung.TotalMinutes} minutes, its state being {(try state () with ex -> ex.Message)}, the program having written:\n{this.Output}"
        found.Value

    /// Sends the request `command` with `arguments`, and gives its response's body.
    member this.Request(command: string, ?arguments: (string * JsonNode) list) : JsonNode =
        let response = this.Respond(command, defaultArg arguments [])
        Assert.True(response.["success"].GetValue<bool>(), $"{command} failed: {response.ToJsonString()}")
        response.["body"]

    /// Sends the request `command` with `arguments`, and gives its response, whether it succeeded or not.
    member this.Respond(command: string, arguments: (string * JsonNode) list) : JsonObject =
        sequence <- sequence + 1
        let seq = sequence
        Dap.write
            toServer
            (Dap.object [ "seq", Dap.number seq; "type", Dap.string "request"; "command", Dap.string command; "arguments", Dap.object arguments ])
        this.Wait(fun message -> Dap.text "type" message = Some "response" && Dap.integer "request_seq" message = Some seq)

    /// The next event named `name`'s body.
    member this.Event(name: string) : JsonNode =
        (this.Wait(fun message -> Dap.text "type" message = Some "event" && Dap.text "event" message = Some name)).["body"]

    /// Starts the program, with breakpoints at `lines`, and gives the lines they break at.
    member this.Launch(lines: int list, ?stopOnEntry: bool) = this.LaunchIn(file, lines, ?stopOnEntry = stopOnEntry)

    /// Launches the program with breakpoints at `lines` of the file `inFile`, named from the session's directory, and
    /// gives the lines they were moved to.
    member this.LaunchIn(inFile: string, lines: int list, ?stopOnEntry: bool) =
        this.Request("initialize", [ "adapterID", Dap.string "nanyx" ]) |> ignore
        this.Event "initialized" |> ignore
        this.Request("launch", [ "stopOnEntry", Dap.boolean (defaultArg stopOnEntry false) ]) |> ignore
        let set =
            this.Request(
                "setBreakpoints",
                [ "source", Dap.object [ "path", Dap.string (Path.Combine(directory, inFile)) ]
                  "breakpoints", Dap.array (lines |> List.map (fun line -> Dap.object [ "line", Dap.number line ] :> JsonNode)) ])
        this.Request "configurationDone" |> ignore
        set.["breakpoints"].AsArray() |> Seq.map (fun breakpoint -> breakpoint.["line"].GetValue<int>()) |> List.ofSeq

    /// The reason the program stopped next, and the text that says why, if it says. A program that ends instead fails
    /// the test at once, with what it wrote.
    member this.Stopped() =
        let message =
            this.Wait(fun message -> Dap.text "type" message = Some "event" && List.contains (Dap.text "event" message) [ Some "stopped"; Some "terminated" ])
        if Dap.text "event" message = Some "terminated" then failwith $"The program ended instead of stopping, having written:\n{this.Output}"
        let body = message.["body"]
        body.["reason"].GetValue<string>(), Dap.text "text" body

    /// Waits until the program has written `text`.
    member this.Written(text: string) =
        if not (this.Output.ToString().Contains text) then
            this.Wait(fun _ -> this.Output.ToString().Contains text) |> ignore

    /// The stack where the program stopped: each frame's name and line, innermost first.
    member this.Stack() =
        (this.Request("stackTrace", [ "threadId", Dap.number 1 ])).["stackFrames"].AsArray()
        |> Seq.map (fun frame -> frame.["name"].GetValue<string>(), frame.["line"].GetValue<int>())
        |> List.ofSeq

    /// The variables of `reference`, each with its value and the reference of its parts (0 for none).
    member this.Variables(reference: int) =
        (this.Request("variables", [ "variablesReference", Dap.number reference ])).["variables"].AsArray()
        |> Seq.map (fun variable -> variable.["name"].GetValue<string>(), variable.["value"].GetValue<string>(), variable.["variablesReference"].GetValue<int>())
        |> List.ofSeq

    /// The name of frame `frame`'s scope, and its locals.
    member this.Locals(frame: int) =
        let scope = (this.Request("scopes", [ "frameId", Dap.number frame ])).["scopes"].[0]
        let reference = scope.["variablesReference"].GetValue<int>()
        scope.["name"].GetValue<string>(), (if reference = 0 then [] else this.Variables reference |> List.map (fun (name, value, _) -> name, value))

    /// Goes on as `command` says, `continue`, `next`, `stepIn` or `stepOut`.
    member this.Resume(command: string) = this.Request(command, [ "threadId", Dap.number 1 ]) |> ignore

    /// Waits for the program to end, and gives the exit code it ended with.
    member this.Exited() =
        let body = this.Event "exited"
        this.Event "terminated" |> ignore
        this.Request "disconnect" |> ignore
        server.Join hung |> ignore
        body.["exitCode"].GetValue<int>()

    interface IDisposable with
        member _.Dispose() =
            toServer.Dispose()
            fromServer.Dispose()

/// A program with a function that calls another, a loop and a record.
let private program =
    """def double = { n: int ->
  def twice = n * 2
  twice
}

def sum = { xs: list(int) ->
  def total = list.fold(xs, 0, { a, b -> a + b })
  double(total)
}

def ada = (name = "Ada", tags = [#a, #b])
println(sum([1, 2, 3]))
println(ada.name)
"""

/// A client of a session for `source`, saved as `main.nyx`.
/// A session for `source`, its run recorded or replayed as `recorded` says, if it says.
let private sessionWith (recorded: RecordingMode option) (source: string) =
    let directory = Directory.CreateTempSubdirectory("nanyx-dap-").FullName
    File.WriteAllText(Path.Combine(directory, "main.nyx"), source)
    new Client(directory, "main.nyx", recorded, None)

let private session (source: string) = sessionWith None source

[<Fact>]
let ``The program stops at a breakpoint, moved to the next line with a statement, with the stack and the frame's locals`` () =
    use client = session program
    Assert.Equal<int list>([ 7 ], client.Launch [ 5 ])
    Assert.Equal(("breakpoint", None), client.Stopped())
    Assert.Equal<(string * int) list>([ "sum", 7; "<top level>", 12 ], client.Stack())
    Assert.Equal(("Locals", [ "xs", "[1, 2, 3]" ]), client.Locals 1)
    client.Resume "continue"
    Assert.Equal(0, client.Exited())
    Assert.Equal("12\nAda\n", client.Output.ToString())

[<Fact>]
let ``Stepping in goes into the function a statement calls, over runs through it, and out returns to the caller`` () =
    use client = session program
    client.Launch [ 8 ] |> ignore
    client.Stopped() |> ignore
    Assert.Equal<(string * int) list>([ "sum", 8; "<top level>", 12 ], client.Stack())
    client.Resume "stepIn"
    Assert.Equal("step", fst (client.Stopped()))
    Assert.Equal<(string * int) list>([ "double", 2; "<top level>", 12 ], client.Stack())
    Assert.Equal(("Locals", [ "n", "6" ]), client.Locals 1)
    client.Resume "next"
    client.Stopped() |> ignore
    Assert.Equal<(string * int) list>([ "double", 3; "<top level>", 12 ], client.Stack())
    Assert.Equal(("Locals", [ "twice", "12" ]), client.Locals 1)
    client.Resume "stepOut"
    client.Stopped() |> ignore
    Assert.Equal<(string * int) list>([ "<top level>", 13 ], client.Stack())
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

[<Fact>]
let ``A frame further out shows its locals as of its call, though the program never stopped in it, a large value cut short`` () =
    use client =
        session "def inner = { n: int ->\n  n * 2\n}\n\ndef outer = { xs: list(int) ->\n  def count = list.length(xs)\n  inner(count) + list.length(xs)\n}\n\nprintln(outer(list.init(500, { i -> i })))\n"
    client.Launch [ 2 ] |> ignore
    client.Stopped() |> ignore
    Assert.Equal<string list>([ "inner"; "outer"; "<top level>" ], client.Stack() |> List.map fst)
    // The frame it stopped in is written whole.
    Assert.Equal(("Locals", [ "n", "500" ]), client.Locals 1)
    // `outer`'s are as of its last statement, the call: each written within a budget as the program went on.
    let name, locals = client.Locals 2
    Assert.Equal("Locals at line 7, values cut short: stop in this frame to see them whole", name)
    Assert.Contains(("count", "500"), locals)
    let xs = locals |> List.find (fun (local, _) -> local = "xs") |> snd
    Assert.StartsWith("[0, 1, 2", xs)
    Assert.EndsWith(", …]", xs)
    client.Resume "continue"
    client.Exited() |> ignore

[<Fact>]
let ``A record and a list in a frame's locals expand into their parts`` () =
    // Made of `n`, so that the record isn't a constant, which is a global, not a local.
    use client = session "def greet = { n: int ->\n  def ada = (name = \"Ada\", age = n, tags = [#a, #b])\n  println(ada.name)\n  n\n}\n\nprintln(greet(1))\n"
    client.Launch [ 3 ] |> ignore
    client.Stopped() |> ignore
    let scope = (client.Request("scopes", [ "frameId", Dap.number 1 ])).["scopes"].[0].["variablesReference"].GetValue<int>()
    let _, value, reference = client.Variables scope |> List.find (fun (name, _, _) -> name = "ada")
    Assert.Equal("(age = 1, name = \"Ada\", tags = [#a, #b])", value)
    let parts = client.Variables reference
    Assert.Equal<string list>([ "age"; "name"; "tags" ], parts |> List.map (fun (name, _, _) -> name))
    let _, _, tags = parts |> List.find (fun (name, _, _) -> name = "tags")
    Assert.Equal<(string * string * int) list>([ "[0]", "#a", 0; "[1]", "#b", 0 ], client.Variables tags)
    client.Resume "continue"
    client.Exited() |> ignore

[<Fact>]
let ``A program launched to stop on entry stops at its first statement`` () =
    use client = session program
    client.Launch([], stopOnEntry = true) |> ignore
    Assert.Equal("pause", fst (client.Stopped()))
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

[<Fact>]
let ``A pause stops a program that is running, at the next statement`` () =
    use client = session "def spin: int -> int = { n ->\n  def next = if n > 0 then n - 1 else 1000\n  spin(next)\n}\n\nprintln(\"spinning\")\nprintln(spin(10))\n"
    client.Launch [] |> ignore
    // Paused once it is running, in the loop that never ends.
    client.Written "spinning"
    client.Request "pause" |> ignore
    Assert.Equal("pause", fst (client.Stopped()))
    Assert.Equal("spin", fst (List.head (client.Stack())))
    // The program ends before the request is answered, its `terminated` event first.
    client.Request "terminate" |> ignore

[<Fact>]
let ``A crash stops the program at the frame that crashed, with its message, and continuing ends it`` () =
    use client = session "def inner = { n: int ->\n  def limit = 2\n  if n > limit then crash(\"too big: {n}\") else n\n}\n\nprintln(inner(1))\nprintln(inner(5))\n"
    client.Launch [] |> ignore
    Assert.Equal(("exception", Some "too big: 5"), client.Stopped())
    Assert.Equal<string list>([ "crash"; "inner"; "<top level>" ], client.Stack() |> List.map fst)
    client.Resume "continue"
    Assert.Equal(1, client.Exited())
    Assert.Equal("1\n", client.StandardOutput.ToString())

[<Fact>]
let ``A crash shows the crashing frame's locals as they were at the call that crashed, though it never stopped there`` () =
    use client = session "def inner = { n: int ->\n  def limit = 2\n  if n > limit then crash(\"too big\") else n\n}\n\nprintln(inner(1))\nprintln(inner(5))\n"
    client.Launch [] |> ignore
    Assert.Equal(("exception", Some "too big"), client.Stopped())
    Assert.Equal<string list>([ "crash"; "inner"; "<top level>" ], client.Stack() |> List.map fst)
    // `inner` is the second frame, and the program ran freely to the crash: the locals are the crash probe's.
    Assert.Equal(("Locals at line 3", [ "limit", "2"; "n", "5" ]), client.Locals 2)
    client.Resume "continue"
    Assert.Equal(1, client.Exited())

[<Fact>]
let ``--debug with --profile, a memory check or --dbg-to is a usage error, and the program doesn't run`` () =
    use directory = new TempDirectory()
    directory.Write "main.nyx" "println(\"ran\")\n"
    for extra in [ [ "--profile"; "p.json" ]; [ "--check-memory" ]; [ "--dbg-to"; "hits.jsonl" ] ] do
        let outcome = nanyxIn directory.Path ([ "run"; "--debug" ] @ extra @ [ "main.nyx" ])
        Assert.Equal(2, outcome.ExitCode)
        Assert.StartsWith("error: --debug runs the program under the debugger", outcome.StandardError)
        Assert.Equal("", outcome.StandardOutput)

/// Starts `nanyx run --debug --dap-port 0`, with the options `options`, for `main.nyx` in `directory` as a process of its
/// own, with `input` for its standard input, and gives it and the socket its debugger listens on, once it has written the
/// port to its file.
let private terminalSession (directory: string) (options: string list) (input: string) =
    let host = Environment.GetEnvironmentVariable "DOTNET_HOST_PATH" |> Option.ofObj |> Option.defaultValue "dotnet"
    let portFile = Path.Combine(directory, "port")
    let start = Diagnostics.ProcessStartInfo(host, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = directory)
    for argument in [ Path.Combine(AppContext.BaseDirectory, "nanyx.dll"); "run"; "--debug"; "--dap-port"; "0"; "--dap-port-file"; portFile ] @ options @ [ "main.nyx" ] do
        start.ArgumentList.Add argument
    let program = startChild start
    try
        program.StandardInput.Write(input: string)
        program.StandardInput.Close()
    with _ ->
        program.Dispose()
        reraise ()
    program, connectToDebugger program portFile hung.TotalSeconds

[<Fact>]
let ``A debugger the test can't connect to is killed, not left waiting, so that dotnet test ends`` () =
    use directory = new TempDirectory()
    directory.Write "main.nyx" "println(\"never\")\n"
    let host = Environment.GetEnvironmentVariable "DOTNET_HOST_PATH" |> Option.ofObj |> Option.defaultValue "dotnet"
    let start = Diagnostics.ProcessStartInfo(host, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory.Path)
    for argument in [ Path.Combine(AppContext.BaseDirectory, "nanyx.dll"); "run"; "--debug"; "--dap-port"; "0"; "--dap-port-file"; "port"; "main.nyx" ] do
        start.ArgumentList.Add argument
    let program = startChild start
    let id = program.Id
    // Waits on a file the debugger never writes, as a connection that fails under load would leave it.
    let failure = Assert.ThrowsAny<exn>(fun () -> connectToDebugger program (Path.Combine(directory.Path, "elsewhere")) 2.0 |> ignore)
    Assert.Contains("wrote no port", failure.Message)
    // The helper has disposed of `program`, so the process is looked up again by its id.
    let ended =
        try
            use left = Diagnostics.Process.GetProcessById id
            left.WaitForExit 10_000
        with :? ArgumentException -> true
    Assert.True(ended, "nanyx run --debug is still running")

[<Fact>]
let ``With --dap-port 0, the debugger listens on a port of 127.0.0.1 it writes to a file, and the program has the process's own streams`` () =
    use directory = new TempDirectory()
    directory.Write "main.nyx" "def line = readLine()\n\nmatch line\n  | #some(text) -> println(\"read {text}\")\n  | _ -> println(\"nothing\")\n"
    let program, client = terminalSession directory.Path [] "typed\n"
    use program = program
    use client = client
    let stream = client.GetStream()
    let mutable sequence = 0
    let request (command: string) (arguments: (string * JsonNode) list) =
        sequence <- sequence + 1
        Dap.write stream (Dap.object [ "seq", Dap.number sequence; "type", Dap.string "request"; "command", Dap.string command; "arguments", Dap.object arguments ])
    let rec until (name: string) =
        match Dap.read stream with
        | Some message when Dap.text "event" message = Some name -> message
        | Some _ -> until name
        | None -> failwith $"The debugger ended before the {name} event"
    request "initialize" [ "adapterID", Dap.string "nanyx" ]
    until "initialized" |> ignore
    request "launch" []
    request "configurationDone" []
    let exited = until "exited"
    Assert.Equal(0, exited.["body"].["exitCode"].GetValue<int>())
    request "disconnect" []
    let output = program.StandardOutput.ReadToEnd()
    program.WaitForExit()
    // What it read and wrote went through the process's own streams, a terminal's, not to the editor.
    Assert.Equal("read typed\n", output.ReplaceLineEndings "\n")
    Assert.Equal(0, program.ExitCode)
    Assert.Matches(@"listening on 127\.0\.0\.1:\d+", program.StandardError.ReadToEnd())

[<Fact>]
let ``--dap-port without --debug, a port file without a port and a port out of range are usage errors`` () =
    use directory = new TempDirectory()
    directory.Write "main.nyx" "println(\"ran\")\n"
    for arguments, says in
        [ [ "run"; "--dap-port"; "0"; "main.nyx" ], "give --debug too"
          [ "run"; "--debug"; "--dap-port-file"; "p"; "main.nyx" ], "give --dap-port too"
          [ "run"; "--debug"; "--dap-port"; "70000"; "main.nyx" ], "from 0 to 65535" ] do
        let outcome = nanyxProcess (arguments |> List.map (fun argument -> if argument = "main.nyx" then Path.Combine(directory.Path, argument) else argument))
        Assert.Equal(2, outcome.ExitCode)
        Assert.Contains(says, outcome.StandardError)
        Assert.Equal("", outcome.StandardOutput)

/// A program that reads the environment and a random number, then writes a line of 300 characters.
let private reading =
    "import nanyx/random as random\n\ndef greeting = variable(\"GREETING\")\ndef number = random.below(100)\nprintln(\"{greeting} {number}\")\nprintln(\""
    + String.replicate 300 "x"
    + "\")\nprintln(\"done\")\n"

/// The page of the calls of the scope `scope` of `client`'s stopped frame from `start`, `count` of them: each one's name,
/// value and reference.
let private callsPage (client: Client) (start: int) (count: int) =
    let scopes = (client.Request("scopes", [ "frameId", Dap.number 1 ])).["scopes"].AsArray()
    let calls = scopes |> Seq.find (fun scope -> scope.["name"].GetValue<string>() = "Calls")
    let reference = calls.["variablesReference"].GetValue<int>()
    let page =
        (client.Request("variables", [ "variablesReference", Dap.number reference; "filter", Dap.string "indexed"; "start", Dap.number start; "count", Dap.number count ])).["variables"].AsArray()
        |> Seq.map (fun variable -> variable.["name"].GetValue<string>(), variable.["value"].GetValue<string>(), variable.["variablesReference"].GetValue<int>())
        |> List.ofSeq
    calls.["indexedVariables"].GetValue<int>(), page

/// A run of `reading` recorded under the debugger, to `stream`, with a breakpoint at line 7, where `check` looks at it.
let private recordedUnderTheDebugger (stream: MemoryStream) (check: Client -> unit) =
    let writer = new BinaryWriter(stream)
    RecordingFile.writeHeader writer { FormatVersion = RecordingFile.formatVersion; CompilerVersion = "test"; ProgramHash = [||] }
    use client = sessionWith (Some(Recording writer)) reading
    Assert.Equal<int list>([ 7 ], client.Launch [ 7 ])
    Assert.Equal("breakpoint", fst (client.Stopped()))
    check client
    client.Resume "continue"
    Assert.Equal(0, client.Exited())
    writer.Flush()

[<Fact>]
let ``A recorded run's Calls scope gives its calls a page at a time, newest first, each by the member that made it`` () =
    use stream = new MemoryStream()
    recordedUnderTheDebugger stream (fun client ->
        let count, newest = callsPage client 0 2
        Assert.True(count >= 4, $"{count} calls")
        Assert.Equal<string list>([ $"#{count}"; $"#{count - 1}" ], newest |> List.map (fun (name, _, _) -> name))
        let _, value, reference = List.head newest
        // The last call wrote the line of 300 characters, which is cut short.
        Assert.Contains("fd_write('", value)
        Assert.EndsWith("…", value)
        let parts = client.Variables reference
        Assert.Equal<string list>([ "arguments"; "read [0]"; "results"; $"wrote at {(parts |> List.last |> fun (name, _, _) -> name).Substring 9}" ], parts |> List.map (fun (name, _, _) -> name))
        let _, read, readReference = parts.[1]
        Assert.Equal(RecordedCalls.budget + 1, read.Length)
        let _, whole, _ = List.exactlyOne (client.Variables readReference)
        Assert.Contains(String.replicate 300 "x", whole)
        // The page after holds the calls before, down to the first.
        let _, rest = callsPage client 2 count
        Assert.Equal(count - 2, rest.Length)
        let _, first, _ = List.last rest
        Assert.Contains("environ_sizes_get", first)
        Assert.Contains(rest, fun (_, value, _) -> value.Contains "→ random_get"))

[<Fact>]
let ``A debug run that isn't recorded or replayed has no Calls scope`` () =
    use client = session program
    client.Launch [ 7 ] |> ignore
    client.Stopped() |> ignore
    let scopes = (client.Request("scopes", [ "frameId", Dap.number 1 ])).["scopes"].AsArray()
    Assert.Equal<string list>([ "Locals" ], scopes |> Seq.map (fun scope -> scope.["name"].GetValue<string>()) |> List.ofSeq)
    client.Resume "continue"
    client.Exited() |> ignore

[<Fact>]
let ``A recording made under the debugger marks each call with its step, and a replay that reaches one at another step stops there`` () =
    use stream = new MemoryStream()
    recordedUnderTheDebugger stream ignore
    let entries =
        match RecordingFile.read (stream.ToArray()) with
        | Ok (_, entries) -> entries
        | Error error -> failwith $"%A{error}"
    let steps = entries |> List.choose (function CallMade call -> Some call.Step | _ -> None)
    Assert.All(steps, fun step -> Assert.True(step > 0L))
    Assert.Equal<int64 list>(List.sort steps, steps)
    // The random number's call recorded a step later than it is made.
    let moved =
        entries
        |> List.map (function
            | CallMade call when call.Outputs.Length = 1 && snd call.Outputs.Head |> Array.length = 8 && call.Inputs.IsEmpty && call.Arguments.Length = 2 ->
                CallMade { call with Step = call.Step + 1L }
            | entry -> entry)
    use client = sessionWith (Some(Replaying moved)) reading
    client.Launch [] |> ignore
    let reason, text = client.Stopped()
    Assert.Equal("exception", reason)
    Assert.Contains("'random_get'", text.Value)
    Assert.Contains("where the recording has it at step", text.Value)
    client.Resume "continue"
    Assert.Equal(1, client.Exited())

[<Fact>]
let ``A run recorded without the debugger replays under it`` () =
    use directory = new TempDirectory()
    directory.Write "main.nyx" "::install nanyx.fs\n\nimport (\n  nanyx.fs/file as file\n  nanyx.fs/path as path\n)\n\nprintln(file.read(path.of(\"data.txt\")))\n"
    directory.Write "data.txt" "recorded"
    let recorded = nanyxIn directory.Path [ "run"; "--record"; "run.rec"; "main.nyx" ]
    Assert.Equal(0, recorded.ExitCode)
    directory.Write "data.txt" "changed"
    let program, client = terminalSession directory.Path [ "--replay"; "run.rec" ] ""
    use program = program
    use client = client
    let stream = client.GetStream()
    let mutable sequence = 0
    let request (command: string) (arguments: (string * JsonNode) list) =
        sequence <- sequence + 1
        Dap.write stream (Dap.object [ "seq", Dap.number sequence; "type", Dap.string "request"; "command", Dap.string command; "arguments", Dap.object arguments ])
    let rec until (name: string) =
        match Dap.read stream with
        | Some message when Dap.text "event" message = Some name -> message
        | Some _ -> until name
        | None -> failwith $"The debugger ended before the {name} event"
    request "initialize" [ "adapterID", Dap.string "nanyx" ]
    until "initialized" |> ignore
    request "launch" []
    request "configurationDone" []
    let exited = until "exited"
    Assert.Equal(0, exited.["body"].["exitCode"].GetValue<int>())
    request "disconnect" []
    let output = program.StandardOutput.ReadToEnd()
    program.WaitForExit()
    Assert.Equal(recorded.StandardOutput.ReplaceLineEndings "\n", output.ReplaceLineEndings "\n")
    Assert.Contains("recorded", output)

/// A program that calls a function twice, on a number the compiler can't know, then writes both results.
let private twice =
    "import nanyx/random as random\n\ndef double = { n: int ->\n  def twice = n * 2\n  twice\n}\n\ndef a = double(random.below(1) + 1)\ndef b = double(a)\nprintln(\"{a} {b}\")\n"

/// A replay of `source`, recorded under the debugger with no breakpoints.
let private replayOf (source: string) =
    use stream = new MemoryStream()
    let writer = new BinaryWriter(stream)
    RecordingFile.writeHeader writer { FormatVersion = RecordingFile.formatVersion; CompilerVersion = "test"; ProgramHash = [||] }
    using (sessionWith (Some(Recording writer)) source) (fun client ->
        client.Launch [] |> ignore
        Assert.Equal(0, client.Exited()))
    writer.Flush()
    match RecordingFile.read (stream.ToArray()) with
    | Ok (_, entries) -> sessionWith (Some(Replaying entries)) source
    | Error error -> failwith $"%A{error}"

/// Where the program stopped: why, the innermost frame's name and line, and its locals.
let private stoppedWith (client: Client) =
    let reason, text = client.Stopped()
    let stack = client.Stack()
    if stack.IsEmpty then failwith $"stopped with {reason}, {text}, and no stack"
    let name, line = List.head stack
    reason, name, line, snd (client.Locals 1)

[<Fact>]
let ``A replay steps back to the statement before, and steps on from there, writing what the program writes once`` () =
    use client = replayOf twice
    Assert.Equal<int list>([ 10 ], client.Launch [ 10 ])
    Assert.Equal(("breakpoint", "<top level>", 10, [ "a", "2"; "b", "4" ]), stoppedWith client)
    client.Resume "stepBack"
    Assert.Equal(("step", "<top level>", 9, [ "a", "2" ]), stoppedWith client)
    client.Resume "stepBack"
    Assert.Equal(("step", "<top level>", 8, []), stoppedWith client)
    client.Resume "next"
    Assert.Equal(("step", "<top level>", 9, [ "a", "2" ]), stoppedWith client)
    // The breakpoint is reached again on the way on.
    client.Resume "continue"
    Assert.Equal(("breakpoint", "<top level>", 10, [ "a", "2"; "b", "4" ]), stoppedWith client)
    client.Resume "continue"
    Assert.Equal(0, client.Exited())
    Assert.Equal("2 4\n", client.Output.ToString().ReplaceLineEndings "\n")

[<Fact>]
let ``A replay continues backwards to the breakpoint before, or to its start`` () =
    use client = replayOf twice
    client.Launch [ 4; 10 ] |> ignore
    Assert.Equal(("breakpoint", "double", 4, [ "n", "1" ]), stoppedWith client)
    client.Resume "continue"
    Assert.Equal(("breakpoint", "double", 4, [ "n", "2" ]), stoppedWith client)
    client.Resume "continue"
    Assert.Equal(("breakpoint", "<top level>", 10, [ "a", "2"; "b", "4" ]), stoppedWith client)
    client.Resume "reverseContinue"
    Assert.Equal(("breakpoint", "double", 4, [ "n", "2" ]), stoppedWith client)
    client.Resume "reverseContinue"
    Assert.Equal(("breakpoint", "double", 4, [ "n", "1" ]), stoppedWith client)
    client.Resume "reverseContinue"
    Assert.Equal(("pause", "<top level>", 8, []), stoppedWith client)
    client.Resume "continue"
    client.Stopped() |> ignore
    client.Resume "continue"
    client.Stopped() |> ignore
    client.Resume "continue"
    client.Stopped() |> ignore
    client.Resume "continue"
    Assert.Equal(0, client.Exited())
    Assert.Equal("2 4\n", client.Output.ToString().ReplaceLineEndings "\n")

[<Fact>]
let ``A run that isn't a replay can't step back`` () =
    use client = session twice
    client.Launch [ 9 ] |> ignore
    client.Stopped() |> ignore
    let refused = client.Respond("stepBack", [ "threadId", Dap.number 1 ])
    Assert.False(refused.["success"].GetValue<bool>())
    Assert.Equal("Stepping back needs a recorded run: debug it with --replay", refused.["message"].GetValue<string>())
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

/// The value of `expression` in frame `frame` where `client`'s program stopped, or why it has none, as `Ok` or `Error`
/// and the text, so that a failed comparison shows both.
let private evaluate (client: Client) (frame: int) (expression: string) : string * string =
    let response = client.Respond("evaluate", [ "expression", Dap.string expression; "frameId", Dap.number frame; "context", Dap.string "repl" ])
    if response.["success"].GetValue<bool>() then "Ok", response.["body"].["result"].GetValue<string>()
    else "Error", response.["message"].GetValue<string>()

[<Fact>]
let ``An expression in a frame further out uses its locals, but not one written cut short`` () =
    use client = session "import nanyx/random as random\n\ndef inner = { n: int ->\n  def m = n + 1\n  m\n}\n\ndef outer = { n: int ->\n  def long = [100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 111, 112, 113, 114, 115, 116, 117, 118, 119, 120, 121, 122, 123, 124, 125, 126, 127, 128, 129, 130, 131, 132, 133, 134, 135, 136, 137, 138, 139, 140, 141, 142, 143, 144, 145, 146, 147, 148, 149, 150, 151, 152, 153, 154, 155, 156, 157, 158, 159, 160, 161, 162, 163, 164, 165, 166, 167, 168, 169, 170, 171, 172, 173, 174, 175, 176, 177, 178, 179, 180, 181, 182, 183, 184, 185, 186, 187, 188, 189, 190, 191, 192, 193, 194, 195, 196, 197, 198, 199]\n  def r = inner(n)\n  (long, r)\n}\n\nprintln(outer(random.below(1) + 1))\n"
    Assert.Equal<int list>([ 4 ], client.Launch [ 4 ])
    Assert.Equal<(string * int) list>([ "inner", 4; "outer", 10; "<top level>", 14 ], (client.Stopped() |> ignore; client.Stack()))
    Assert.Equal(("Ok", "11"), evaluate client 2 "n + 10")
    match evaluate client 2 "long" with
    | "Error", message -> Assert.StartsWith("error NYX0324: Value an expression at a breakpoint can't use: 'long' can't be used: its value was written cut short in this frame", message)
    | _, value -> failwith $"long gave {value}"
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

[<Fact>]
let ``Evaluating an expression in a replay leaves its calls and steps as they were`` () =
    use client = replayOf twice
    Assert.Equal<int list>([ 10 ], client.Launch [ 10 ])
    Assert.Equal(("breakpoint", "<top level>", 10, [ "a", "2"; "b", "4" ]), stoppedWith client)
    // References are numbered afresh at each request, so the calls are compared by what they say.
    let calls () = callsPage client 0 50 |> fun (count, page) -> count, page |> List.map (fun (name, value, _) -> name, value)
    let before = calls ()
    Assert.Equal(("Ok", "6"), evaluate client 1 "a + b")
    Assert.Equal(before, calls ())
    client.Resume "stepBack"
    Assert.Equal(("step", "<top level>", 9, [ "a", "2" ]), stoppedWith client)
    client.Resume "continue"
    Assert.Equal(("breakpoint", "<top level>", 10, [ "a", "2"; "b", "4" ]), stoppedWith client)
    client.Resume "continue"
    Assert.Equal(0, client.Exited())
    Assert.Equal("2 4\n", client.Output.ToString().ReplaceLineEndings "\n")

/// A script with a function that binds a record and then a string from it, and one of its own a call can use: at the
/// string's line, `n` and `p` are alive.
let private checking =
    "def norm1 = { p: (x: int, y: int) -> p.x - p.y }\n\ndef check = { n: int ->\n  def p = (x = n, y = -2)\n  def label = \"n is {n}, {norm1(p)}\"\n  label\n}\n\nprintln(check(3))\n"

[<Fact>]
let ``An expression at a breakpoint uses the frame's locals and the script's functions, and its value expands`` () =
    use client = session checking
    Assert.Equal<int list>([ 5 ], client.Launch [ 5 ])
    client.Stopped() |> ignore
    Assert.Equal(("Ok", "30"), evaluate client 1 "n * 10")
    Assert.Equal(("Ok", "5"), evaluate client 1 "norm1(p)")
    Assert.Equal(("Ok", "-2"), evaluate client 1 "p.y")
    let response = client.Request("evaluate", [ "expression", Dap.string "(p, n)"; "frameId", Dap.number 1; "context", Dap.string "watch" ])
    Assert.Equal("((x = 3, y = -2), 3)", response.["result"].GetValue<string>())
    let parts = client.Variables(response.["variablesReference"].GetValue<int>())
    Assert.Equal<string list>([ "0"; "1" ], parts |> List.map (fun (name, _, _) -> name))
    client.Resume "continue"
    Assert.Equal(0, client.Exited())
    // The program's own run went on as it would have.
    Assert.Equal("n is 3, 5\n", client.Output.ToString().ReplaceLineEndings "\n")

[<Fact>]
let ``An expression at a breakpoint that doesn't type-check, has effects or crashes says so`` () =
    use client = session checking
    client.Launch [ 5 ] |> ignore
    client.Stopped() |> ignore
    let failed (expression: string) =
        match evaluate client 1 expression with
        | "Error", message -> message
        | _, value -> failwith $"{expression} gave {value}"
    Assert.StartsWith("error NYX0201: Type mismatch", failed "n + \"a\"")
    Assert.StartsWith("error NYX0325: Expression at a breakpoint that has effects: it needs the context 'Console'", failed "println(\"hi\")")
    Assert.Contains("stop here", failed "crash(\"stop here\")")
    client.Resume "continue"
    Assert.Equal(0, client.Exited())
    Assert.Equal("n is 3, 5\n", client.Output.ToString().ReplaceLineEndings "\n")

/// A script with a local of each kind `dbg` writes, and a module whose type a value of can only be made in it.
let private kinds =
    """module temps =
  export type Celsius = protected float

  export def Celsius.of: float -> Celsius = { degrees -> Celsius(degrees) }

import temps
import nanyx/collections.mutable
import nanyx/random as random

def kinds = { n: int ->
  def ratio = 0.1 + 0.2
  def big = 1.0 / 0.0
  def low = -1.0 / 0.0
  def nothing = 0.0 / 0.0
  def text = "tab\there \"q\" \\ é 😀 \{braces} {n}"
  def letter: char = "é"
  def scores = Map["a" => 1, "b" => 2]
  def seen = Set[3, 1, 2]
  def maybe = #some((x = 1, y = "a"))
  def quantity = 1500ms
  def drift = 0.30000000000000004s
  def warm = Celsius.of(21.5)
  def twice = { x: int -> x * 2 }
  def counts = Array[1, 2, 3]
  def names = ["a", "b"]
  def cells = MArray.fromList([n, 2])
  ((ratio, big, low, nothing, text, letter, scores, seen), (maybe, quantity, drift, warm == warm, twice(n), counts, names, MArray.length(cells), n))
}

println(memory { kinds(random.below(1) + 1) })
"""

[<Fact>]
let ``Each local reads back as the value it is, or is refused by name`` () =
    use client = session kinds
    Assert.Equal<int list>([ 27 ], client.Launch [ 27 ])
    client.Stopped() |> ignore
    let locals = snd (client.Locals 1) |> Map.ofList
    for name in [ "ratio"; "big"; "low"; "nothing"; "text"; "letter"; "scores"; "seen"; "maybe"; "quantity"; "drift"; "counts"; "names"; "n" ] do
        Assert.Equal(("Ok", locals.[name]), evaluate client 1 name)
    Assert.Equal(("Ok", "true"), evaluate client 1 "nothing != nothing")
    Assert.Equal(("Ok", "0.6000000000000001"), evaluate client 1 "ratio * 2.0")
    let refused (name: string) =
        match evaluate client 1 name with
        | "Error", message -> message
        | _, value -> failwith $"{name} gave {value}"
    // The program doesn't keep `twice` or `cells` at this line: the compiler applied the one where it was bound, and
    // reads the other's length only. A local the source binds that the frame has no value for is refused by name.
    Assert.StartsWith("error NYX0324: Value an expression at a breakpoint can't use: 'twice' can't be used: this frame has no value for it at this line", refused "twice")
    Assert.StartsWith("error NYX0324: Value an expression at a breakpoint can't use: 'warm' can't be used:", refused "warm")
    Assert.StartsWith("error NYX0324: Value an expression at a breakpoint can't use: 'cells' can't be used: this frame has no value for it at this line", refused "cells")
    Assert.Equal(("Ok", "3"), evaluate client 1 "n + 2")
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

[<Fact>]
let ``A frame with a map and a set shows them, though writing them runs code with probes of its own`` () =
    // A map is written through the prelude's `toList`, whose probes are passed over while it is: they would write its
    // locals, a map among them, again and again.
    use client = session "import nanyx/random as random\n\ndef f = { n: int ->\n  def scores = Map[\"a\" => n, \"b\" => 2]\n  def seen = Set[n, 3]\n  (scores, seen)\n}\n\nprintln(f(random.below(1) + 1))\n"
    Assert.Equal<int list>([ 6 ], client.Launch [ 6 ])
    Assert.Equal("breakpoint", fst (client.Stopped()))
    Assert.Equal<(string * int) list>([ "f", 6; "<top level>", 9 ], client.Stack())
    let _, locals = client.Locals 1
    Assert.Equal<string list>([ "scores"; "seen" ], locals |> List.map fst |> List.sort)
    Assert.Contains("\"a\" => 1", locals |> List.find (fst >> (=) "scores") |> snd)
    client.Resume "continue"
    Assert.Equal(0, client.Exited())
    Assert.Equal("([b => 2, a => 1], [1, 3])\n", client.Output.ToString().ReplaceLineEndings "\n")

[<Fact>]
let ``Stepping into the standard library stops there, with its stack, and shows no locals`` () =
    use client = session "import nanyx/random as random\n\ndef f = { n: int ->\n  def scores = Map[\"a\" => n, \"b\" => 2]\n  (scores, n)\n}\n\nprintln(f(random.below(1) + 1))\n"
    Assert.Equal<int list>([ 4 ], client.Launch [ 4 ])
    Assert.Equal("breakpoint", fst (client.Stopped()))
    client.Resume "stepIn"
    Assert.Equal("step", fst (client.Stopped()))
    let stack = client.Stack()
    Assert.True(List.length stack > 2, $"The stack was {stack}")
    Assert.Equal<(string * int) list>([ "f", 4; "<top level>", 8 ], stack |> List.skip (List.length stack - 2))
    Assert.Equal(("The standard library's and packages' locals aren't shown", []), client.Locals 1)
    client.Resume "stepOut"
    Assert.Equal("step", fst (client.Stopped()))
    client.Resume "continue"
    Assert.Equal(0, client.Exited())
    Assert.Equal("([b => 2, a => 1], 1)\n", client.Output.ToString().ReplaceLineEndings "\n")

/// What hovering over `expression` in frame `frame` shows: "Ok" and the value, with whether it expands, or "Error" and why
/// not.
let private hover (client: Client) (frame: int) (expression: string) =
    let response = client.Respond("evaluate", [ "expression", Dap.string expression; "frameId", Dap.number frame; "context", Dap.string "hover" ])
    if response.["success"].GetValue<bool>() then "Ok", response.["body"].["result"].GetValue<string>(), response.["body"].["variablesReference"].GetValue<int>() > 0
    else "Error", response.["message"].GetValue<string>(), false

[<Fact>]
let ``Hovering shows a local or a part of one from the frame's locals, without compiling`` () =
    use client = session checking
    client.Launch [ 5 ] |> ignore
    client.Stopped() |> ignore
    Assert.Equal(("Ok", "3", false), hover client 1 "n")
    Assert.Equal(("Ok", "(x = 3, y = -2)", true), hover client 1 "p")
    Assert.Equal(("Ok", "-2", false), hover client 1 "p.y")
    // Again, from the trees kept while the program is stopped.
    Assert.Equal(("Ok", "-2", false), hover client 1 "p.y")
    for expression in [ "p.z"; "label"; "norm1"; "n + 1"; "norm1(p)" ] do
        Assert.Equal(("Error", "Hovering shows a local of this frame, or a part of one", false), hover client 1 expression)
    Assert.Equal(0, client.Evaluations)
    // The Debug Console still compiles.
    Assert.Equal(("Ok", "4"), evaluate client 1 "n + 1")
    Assert.Equal(1, client.Evaluations)
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

/// A session for a package under the console host whose files, in `src`, are `files`, its program built as `nanyx run`
/// builds it, with an expression evaluated as `nanyx run --debug` evaluates one in a package, each module's check told to
/// `listener`. The package's files are read when the session starts.
let rec private packageSession (files: (string * string) list) (listener: NyxCompiler.CompileListener) =
    packageSessionWith $"dependencies = [], {consoleHostEntry}" None None files listener

/// `packageSession`, for a package whose manifest gives `entries` after its `package`, its program served on the port
/// `served` gives, if it gives one, or, for a browser app, its recorded step `step` run, if it gives one.
and private packageSessionWith (entries: string) (served: int option) (step: string option) (files: (string * string) list) (listener: NyxCompiler.CompileListener) =
    let root = Directory.CreateTempSubdirectory("nanyx-dap-package-").FullName
    Directory.CreateDirectory(Path.Combine(root, "src")) |> ignore
    File.WriteAllText(Path.Combine(root, "app.nyxp"), $"(package = (name = \"app\", version = \"0.1.0\", sources = [\"src/**/*.nyx\"]), {entries})")
    for path, text in files do
        File.WriteAllText(Path.Combine(root, "src", path), text)
    let store = testStore ()
    let package =
        match NyxCompiler.Package.findIn store root with
        | Result.Ok package -> package
        | Result.Error problems -> failwith (String.concat "\n" problems)
    let build = Nanyx.LargeStack.run (fun () -> NyxCompiler.Package.buildReporting NyxCompiler.CompileListener.none package)
    Assert.Empty(build.Diagnostics |> List.filter NyxCompiler.Diagnostics.isError)
    let sources = (NyxCompiler.Package.sourceFilesOf store (Path.Combine(root, "src", "main.nyx"))).Value
    let evaluate = CliCommands.PackageEvaluator(store, sources, Func<string, string>(fun shown -> Path.Combine(root, shown)), listener)
    new Client(root, "src/main.nyx", None, Some { Entry = (NyxCompiler.Package.entryResult build).Value; Root = root; Evaluate = lazy evaluate }, served, step)

/// A package of two modules: `shapes`, with a protected type, a private function and an export that binds one of each,
/// and `main`, whose entry calls it.
let private shapesPackage =
    [ "shapes.nyx",
      "module shapes\n\nexport type Count = protected int\n\nexport def Count.of: int -> Count = { n -> Count(n) }\n\ndef doubled = { x: int -> x * 2 }\n\nexport def measure = { side: int ->\n  def count = Count.of(side + 1)\n  def total = doubled(side)\n  (count, total)\n}\n"
      "main.nyx",
      "module main\n\nimport shapes as shapes\nimport nanyx/random as random\n\n@entry\ndef main = {\n  def side = random.below(1) + 2\n  def first = shapes.Count.of(side)\n  def measured = shapes.measure(side)\n  dbg((first, measured))\n  println(side)\n}\n" ]

/// The modules whose check `listener` was told of, by their files' names, in order.
let private checkingListener () =
    let started = Collections.Generic.List<string>()
    let listener =
        { new NyxCompiler.CompileListener with
            member _.FileStarted _ = ()
            member _.ModuleStarted name = lock started (fun () -> started.Add(Path.GetFileName name))
            member _.ModuleFinished(_, _) = ()
            member _.ModuleReused _ = () }
    started, listener

[<Fact>]
let ``An expression in a package's module sees its private functions, its imports and its own protected type`` () =
    let started, listener = checkingListener ()
    use client = packageSession shapesPackage listener
    Assert.Equal<int list>([ 12 ], client.LaunchIn("src/shapes.nyx", [ 12 ]))
    client.Stopped() |> ignore
    Assert.Equal<(string * int) list>([ "measure", 12; "main", 10 ], client.Stack() |> List.take 2)
    let locals = snd (client.Locals 1) |> Map.ofList
    // The protected type reads back in its home module.
    Assert.Equal(("Ok", locals.["count"]), evaluate client 1 "count")
    Assert.Equal(("Ok", "9"), evaluate client 1 "doubled(total) + 1")
    Assert.Equal(("Ok", locals.["count"]), evaluate client 1 "Count.of(3)")
    match evaluate client 1 "println(total)" with
    | "Error", message -> Assert.StartsWith("error NYX0325: Expression at a breakpoint that has effects", message)
    | _, value -> failwith $"println gave {value}"
    // In the entry's frame, the import resolves, a private function of another module doesn't, and the protected type
    // is outside its home module.
    started.Clear()
    let count = locals.["count"]
    Assert.Equal(("Ok", $"({count}, 4)"), evaluate client 2 "shapes.measure(side)")
    started.Clear()
    Assert.Equal(("Ok", "3"), evaluate client 2 "side + 1")
    // A second evaluation in the frame checks its own module again, and reuses the module it imports.
    Assert.Equal<string list>([ "main.nyx" ], List.ofSeq started)
    match evaluate client 2 "shapes.doubled(side)" with
    | "Error", message -> Assert.StartsWith("error NYX", message)
    | _, value -> failwith $"shapes.doubled gave {value}"
    match evaluate client 2 "first" with
    | "Error", message -> Assert.StartsWith("error NYX0324: Value an expression at a breakpoint can't use: 'first' can't be used", message)
    | _, value -> failwith $"first gave {value}"
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

[<Fact>]
let ``An expression in a package sees its files as they were when the program started`` () =
    let _, listener = checkingListener ()
    use client = packageSession shapesPackage listener
    client.LaunchIn("src/shapes.nyx", [ 12 ]) |> ignore
    client.Stopped() |> ignore
    let shapes = Path.Combine(client.Directory, "src", "shapes.nyx")
    File.WriteAllText(shapes, File.ReadAllText(shapes).Replace("x * 2", "x * 3"))
    Assert.Equal(("Ok", "2"), evaluate client 1 "doubled(1)")
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

/// A served program's handler, under the HTTP host: it answers with the path it was asked for, at line 5, and crashes
/// for `/crash`.
let private handler = """module main

@entry
def main: Request -> Response = { request ->
  def path = Request.path(request)
  if path == "/crash" then crash("no such page") else Response.text(200, "seen {path}")
}
"""

/// The body of the stopped event the client gets next: why it stopped, and which thread.
let private stoppedThread (client: Client) =
    let body = (client.Wait(fun message -> Dap.text "type" message = Some "event" && Dap.text "event" message = Some "stopped")).["body"]
    body.["reason"].GetValue<string>(), body.["threadId"].GetValue<int>()

[<Fact>]
let ``A served program's requests are threads, answered one at a time, and a crashing one stops, then answers 500`` () =
    let port = freePort ()
    let entries =
        $"dependencies = [(package = \"nanyx.http\", from = #version(\"{NyxCompiler.Toolchain.version}\"))], host = (package = \"nanyx.http.host\", from = #version(\"{NyxCompiler.Toolchain.version}\"))"
    use client = packageSessionWith entries (Some port) None [ "main.nyx", handler ] NyxCompiler.CompileListener.none
    Assert.Equal<int list>([ 5 ], client.LaunchIn("src/main.nyx", [ 5 ]))
    Assert.True(client.Listening.Wait hung, "The program wasn't served")
    use http = new Net.Http.HttpClient(BaseAddress = Uri $"http://localhost:{port}", Timeout = hung)
    let get (path: string) = http.GetAsync path

    // The first request stops at the breakpoint, as its thread.
    let first = get "/first"
    Assert.Equal(("breakpoint", 1), stoppedThread client)
    // The second comes while the first is stopped, and waits its turn, as a thread with no frames yet.
    let second = get "/second"
    Assert.Equal(2, (client.Event "thread").["threadId"].GetValue<int>())
    let threads =
        (client.Request("threads")).["threads"].AsArray()
        |> Seq.map (fun thread -> thread.["id"].GetValue<int>(), thread.["name"].GetValue<string>())
        |> List.ofSeq
    Assert.Equal<(int * string) list>([ 1, "GET /first"; 2, "GET /second" ], threads)
    let frames (thread: int) =
        (client.Request("stackTrace", [ "threadId", Dap.number thread ])).["stackFrames"].AsArray()
        |> Seq.map (fun frame -> frame.["name"].GetValue<string>(), frame.["line"].GetValue<int>())
        |> List.ofSeq
    Assert.Equal(("main", 5), (frames 1).Head)
    Assert.Empty(frames 2)
    Assert.False(second.IsCompleted, "The second request was answered while the first was stopped")

    // Going on answers the first, then the second stops in its turn.
    client.Resume "continue"
    Assert.Equal("seen /first", first.GetAwaiter().GetResult().Content.ReadAsStringAsync().GetAwaiter().GetResult())
    Assert.Equal(("breakpoint", 2), stoppedThread client)
    client.Resume "continue"
    Assert.Equal("seen /second", second.GetAwaiter().GetResult().Content.ReadAsStringAsync().GetAwaiter().GetResult())

    // A crash stops its request where it crashed; going on answers it with a 500, and the server carries on.
    let crashing = get "/crash"
    Assert.Equal(("breakpoint", 3), stoppedThread client)
    client.Resume "continue"
    let reason, thread = stoppedThread client
    Assert.Equal(("exception", 3), (reason, thread))
    client.Resume "continue"
    Assert.Equal(Net.HttpStatusCode.InternalServerError, crashing.GetAwaiter().GetResult().StatusCode)
    let after = get "/after"
    Assert.Equal(("breakpoint", 4), stoppedThread client)
    client.Resume "continue"
    Assert.Equal("seen /after", after.GetAwaiter().GetResult().Content.ReadAsStringAsync().GetAwaiter().GetResult())

    // Ending the session stops serving: it answers once the program has ended.
    client.Request "terminate" |> ignore
    Assert.ThrowsAny<Net.Http.HttpRequestException>(fun () -> http.GetAsync("/gone").GetAwaiter().GetResult() |> ignore) |> ignore
/// A browser app whose update counts, or rolls a die, which draws a random number.
let private dieApp =
    """module main

import nanyx/random as random

type Msg = #increment | #roll

def update: [Random] int, Msg -> int = { count, msg ->
  match msg
    | #increment ->
      def next = count + 1
      next
    | #roll ->
      def rolled = random.between(1, 6)
      count + rolled
}

def view: int -> Html(Msg) = { count -> text("{count}") }

@entry
def main = (init = 0, update = update, view = view)
"""

/// A session for a recorded step of `dieApp`'s timeline, `step`, as the page's `carry` gives one (see `BrowserStep`).
let private stepSession (step: string) =
    let browserHost =
        $"host = (package = \"nanyx.browser.host\", from = #version(\"{NyxCompiler.Toolchain.version}\")), dependencies = [(package = \"nanyx.http\", from = #version(\"{NyxCompiler.Toolchain.version}\"))]"
    packageSessionWith browserHost None (Some step) [ "main.nyx", dieApp ] NyxCompiler.CompileListener.none

[<Fact>]
let ``A recorded step of a browser app runs its update once under the debugger, given the model before it and its message`` () =
    use client = stepSession "(model=#value(3),message=#value(#increment),raw=\"[]\")"
    Assert.Equal<int list>([ 10 ], client.Launch [ 10 ])
    Assert.Equal(("breakpoint", "update", 10, [ "count", "3" ]), stoppedWith client)
    client.Resume "next"
    let reason, name, line, locals = stoppedWith client
    Assert.Equal(("step", "update", 11), (reason, name, line))
    Assert.Contains(("next", "4"), locals)
    // The step runs the same each time, so the session steps back in it as in a replay.
    client.Resume "stepBack"
    Assert.Equal(("step", "update", 10, [ "count", "3" ]), stoppedWith client)
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

[<Fact>]
let ``A recorded step's effects are answered from what it recorded, the same each time it steps back`` () =
    use client = stepSession "(model=#value(10),message=#value(#roll),raw=\"[[\\\"random\\\",\\\"12345\\\"]]\")"
    Assert.Equal<int list>([ 14 ], client.Launch [ 14 ])
    let reason, name, line, locals = stoppedWith client
    Assert.Equal(("breakpoint", "update", 14), (reason, name, line))
    let rolled = locals |> List.find (fst >> (=) "rolled") |> snd
    client.Resume "stepBack"
    Assert.Equal(("step", "update", 13), (let reason, name, line, _ = stoppedWith client in reason, name, line))
    client.Resume "continue"
    Assert.Equal(("breakpoint", "update", 14, locals), stoppedWith client)
    Assert.Equal(rolled, locals |> List.find (fst >> (=) "rolled") |> snd)
    client.Resume "continue"
    Assert.Equal(0, client.Exited())

[<Fact>]
let ``A recorded step whose update makes a call the step doesn't have stops as a replay that diverged`` () =
    use client = stepSession "(model=#value(10),message=#value(#roll),raw=\"[]\")"
    client.Launch [] |> ignore
    Assert.NotEqual(0, client.Exited())
    Assert.Contains("ReplayDiverged", client.Output.ToString())
    Assert.Contains("Random.bits() is past what the step recorded", client.Output.ToString())

[<Fact>]
let ``A recorded step whose message no longer reads as the app's says so, and runs no update`` () =
    use client = stepSession "(model=#value(3),message=#value(#reset),raw=\"[]\")"
    client.Launch [ 10 ] |> ignore
    Assert.Equal(0, client.Exited())
    Assert.Equal<string list>([ "The message no longer reads as Msg: Msg no longer has the tag #reset" ], client.Notes)

[<Fact>]
let ``nanyx run --step is refused without --debug, and for a program that doesn't run in a web page`` () =
    use directory = new TempDirectory()
    directory.Write "main.nyx" "println(1)\n"
    directory.Write "step.txt" "(model=#value(1),message=#value(#increment),raw=\"[]\")"
    let undebugged = nanyxIn directory.Path [ "run"; "--step"; "step.txt"; "main.nyx" ]
    Assert.Equal(2, undebugged.ExitCode)
    Assert.Contains("--step names a step of a browser app's timeline to debug: give --debug too.", undebugged.StandardError)
    let script = nanyxIn directory.Path [ "run"; "--debug"; "--step"; "step.txt"; "main.nyx" ]
    Assert.Equal(2, script.ExitCode)
    Assert.Contains("--step debugs a step of a browser app's timeline, which a script isn't", script.StandardError)