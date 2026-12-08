namespace Nanyx.Runtime.Debugging

open System
open System.IO
open System.Text.Json.Nodes
open System.Threading
open Nanyx.Runtime
open Nanyx.Runtime.Recording

/// An expression the client asks the value of where the program stopped, in a frame: the frame's file, as the table of
/// places names it, its line, and its locals, each with its value as `dbg` wrote it.
type EvaluationRequest =
    { File: string
      Line: int
      Locals: (string * string) list
      Expression: string }

/// The program a debug session runs: the module, with debug probes and places; its command-line arguments, its name
/// first; the directories it may reach, its current directory first; how a file the table of places names is found on
/// disk (`fileOf`) and the other way round (`shownOf`); the words that say how a run that went wrong ended, with
/// the exit code it ends with (see `RunError`); and whether the program has this process's standard streams, a
/// terminal's, rather than an empty input and its output sent to the client (`InTerminal`); and, for a run recorded or
/// replayed, how (`Recorded`); and how an expression is evaluated where it stopped, giving its value as `dbg` writes it,
/// or why it can't be (`Evaluate`, see the CLI's `EvaluateCommand`).
type DebugTarget =
    { Wasm: byte array
      Arguments: string list
      Directories: string list
      FileOf: string -> string option
      ShownOf: string -> string
      Report: RunError -> string * int
      InTerminal: bool
      /// For a run recorded or replayed, `nanyx run --debug --record` or `--replay`, how, and the name the module
      /// exports its start function by, which it runs once the recording is connected (see `RecordedImports`).
      Recorded: (RecordingMode * string) option
      Evaluate: EvaluationRequest -> Result<string, string>
      /// For `nanyx test --debug`, how the tests run in place of a program, each in an instance of its own: given what to
      /// call before each test starts, and the listener to answer its probes (see `WasmTester.runListening`).
      Tests: ((unit -> unit) -> IProbeListener -> Result<unit, RunError>) option
      /// For a served program, how it is served in place of a run, with its standard streams, until the token is
      /// cancelled, each request a thread of the session (see `WasmServer.serveDebugging`).
      Serve: (ProgramIo -> ServingDebugger -> CancellationToken -> Result<unit, RunError>) option
      /// For a recorded step of a browser app (`nanyx run --debug --step`), how it runs in place of the program's start,
      /// with its standard streams and the listener to answer its probes (see `BrowserStep`). It runs the same each time,
      /// so the session steps back in it as in a replay.
      Step: (ProgramIo -> IProbeListener -> Result<unit, RunError>) option }

/// A frame where the program stopped, with the locals the debugger has for it and the line it had them at: the last
/// time it asked for them, which for a frame it didn't stop in may be never (see `DebugServer`).
type private StoppedFrame =
    { Frame: Frame
      Locals: ((string * string) list * int) option }

/// Raised in a probe to end a program the client asked to end.
exception private Terminated

/// `nanyx run --debug`: a Debug Adapter Protocol server over a pair of streams, which runs a program with debug probes
/// and stops it at breakpoints, after a step, when the client pauses it, and when it crashes (see `DebugSession`). The
/// stack is the shadow stack's, and a frame's variables are the locals its probes wrote, read into trees (see
/// `ValueTree`). It asks for the locals only where it stops, so a frame further out has those of the last time the
/// program stopped in it, and none if it never did. What the program writes is sent as `output` events, and its input is
/// empty, but for one that runs in a terminal (`DebugTarget.InTerminal`), whose streams are the process's. A run is the
/// protocol's one thread; a served program's requests are its threads, each from when it comes until it is answered,
/// numbered in the order they came, and answered one at a time, so that what the session keeps of a run is that of the
/// request being answered.
module DebugServer =
    /// The thread a run is, the only one the protocol knows of a program that isn't served.
    let private runThread = 1

    /// Serves a session for `target` on `input` and `output`, and gives the exit code it ends with. `describe` is given,
    /// once the session has set up, what says the state the session's program is in, as text, for a test that waits too
    /// long for it to say anything (#3727): read from any thread, while the program runs, so only for a reader to see.
    let serveDescribing (input: Stream) (output: Stream) (target: DebugTarget) (describe: (unit -> string) -> unit) : int =
        let table = SpanTable.read target.Wasm
        let statements = table |> Option.map SpanTable.statementLines |> Option.defaultValue Map.empty
        let mutable sequence = 0
        // The thread the program runs as: the run's, or the request being answered. A served program's requests in flight,
        // by number, with their names, under `gate`, which stops serving when the session ends.
        let threadId = ref runThread
        let requests = Collections.Generic.SortedDictionary<int, string>()
        use servingStopped = new CancellationTokenSource()
        let send (message: JsonObject) =
            message.["seq"] <- Dap.number (Interlocked.Increment(&sequence))
            Dap.write output message
        let event (name: string) (body: (string * JsonNode) list) =
            send (Dap.object [ "type", Dap.string "event"; "event", Dap.string name; "body", Dap.object body ])
        let respond (request: JsonObject) (body: (string * JsonNode) list) =
            send (
                Dap.object
                    [ "type", Dap.string "response"
                      "request_seq", Dap.number (request.["seq"].GetValue<int>())
                      "success", Dap.boolean true
                      "command", Dap.string (request.["command"].GetValue<string>())
                      "body", Dap.object body ])
        let refuse (request: JsonObject) (message: string) =
            send (
                Dap.object
                    [ "type", Dap.string "response"
                      "request_seq", Dap.number (request.["seq"].GetValue<int>())
                      "success", Dap.boolean false
                      "command", Dap.string (request.["command"].GetValue<string>())
                      "message", Dap.string message ])

        // What the program writes goes to files, sent on as `output` events as they grow.
        let folder = Directory.CreateTempSubdirectory("nanyx-debug-").FullName
        let emptyInput = Path.Combine(folder, "input")
        File.WriteAllText(emptyInput, "")
        let streams = [ "stdout", Path.Combine(folder, "stdout"), ref 0L; "stderr", Path.Combine(folder, "stderr"), ref 0L ]
        for _, file, _ in streams do
            File.WriteAllText(file, "")
        let flush () =
            lock streams (fun () ->
                for category, file, offset in streams do
                    use stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
                    if stream.Length > offset.Value then
                        stream.Seek(offset.Value, SeekOrigin.Begin) |> ignore
                        let bytes = Array.zeroCreate<byte> (int (stream.Length - offset.Value))
                        let read = stream.Read(bytes, 0, bytes.Length)
                        offset.Value <- offset.Value + int64 read
                        event "output" [ "category", Dap.string category; "output", Dap.string (Text.Encoding.UTF8.GetString(bytes, 0, read)) ])

        // The session's state, which the program's thread and the client's share, under `gate`.
        let gate = obj ()
        let mutable session = DebugSession.start
        let mutable stopOnEntry = false
        // Whether the program is writing a probe's locals (see the listener's `Probe`).
        let mutable writing = false
        let mutable terminating = false
        let mutable resumed: (Resume option) = None
        // Stepping back, in a replay: the program is run again from its start to the statement it steps back to, by its
        // count, which `rewindTo` says while the run it steps back from ends, and `aiming` while the next runs to it, with
        // why it stops there. Each run counts its statements (`steps`) and keeps where each was (`history`), from which
        // the statement it steps back to is found (see `DebugSession.stepBack`). A run again writes what the program writes
        // only from the furthest statement a run had reached when it started (`echoFrom`): it wrote what came before.
        let isReplay = target.Step.IsSome || (match target.Recorded with Some (Replaying _, _) -> true | _ -> false)
        let mutable rewinding = false
        let mutable rewindTo: (int64 * StopReason) option = None
        let mutable aiming: (int64 * StopReason) option = None
        let mutable steps = 0L
        let history = Collections.Generic.List<Location * bool>()
        let mutable furthest = 0L
        let mutable echoFrom = 0L
        let mutable stoppedAt: (int64 * Location) option = None
        // A pause the client asked for, which the program's thread takes into the session at its next probe. It is set
        // without `gate`, which a program running a tight loop takes and releases at every probe: a lock isn't fair, so
        // the client's thread could wait on it for as long as the loop runs.
        let pauseAsked = ref false
        // Under `gate`: the session with the pause the client asked for since the last probe, if it asked.
        let takePause () =
            if Volatile.Read(&pauseAsked.contents) then
                Volatile.Write(&pauseAsked.contents, false)
                session <- DebugSession.pause session
        let stack = ShadowStack()
        // Each frame's locals as of its last statement, by its depth, with the line it was at: written within a budget
        // where the program went on, and in full where it stopped (see `LocalsWanted`).
        let frameLocals = Collections.Generic.Dictionary<int, (string * string) list * int>()
        let written = ResizeArray<string * string>()
        let mutable pending: (StopReason * Location) option = None
        // Where a probe the program goes on from asked for the locals, which are kept as its frame's without stopping: a
        // statement's, within a budget, and one before a call that never returns, in full, so that the crash shows them.
        let mutable recordingAt: Location option = None
        let mutable stopped: StoppedFrame list = []
        // What each variables reference stands for, while the program is stopped: a frame's locals, or a value's parts.
        let references = Collections.Generic.Dictionary<int, (string * ValueTree) list>()
        // Each frame's locals read back as trees, by the frame and the local's name, as hovering asks for them, while the
        // program is stopped: hovering over the same name again doesn't read its text again.
        let hovered = Collections.Generic.Dictionary<struct (int * string), ValueTree>()

        // The calls a recorded or replayed run has made, under `gate`, which the Calls scope shows, newest first, a page at
        // a time: a run makes thousands. It is a scope of the frame the program stopped in, by a reference of its own.
        let calls = Collections.Generic.List<ShownCall>()
        let callsReference = Int32.MaxValue
        let isLibrary = match table with Some table -> SpanTable.isLibrary table | None -> (fun _ -> false)
        let called (import: string * string) (call: Call) =
            lock gate (fun () ->
                calls.Add { Number = calls.Count + 1; Member = RecordedCalls.memberOf isLibrary stack.Frames; Import = import; Call = call })

        let referenceOf (parts: (string * ValueTree) list) =
            if parts.IsEmpty then 0
            else
                let reference = references.Count + 1
                references.[reference] <- parts
                reference

        /// Stops the program's thread until the client resumes it, having told the client why it stopped.
        let stopHere (reason: string) (description: string option) (at: Location option) =
            flush ()
            lock gate (fun () ->
                // A function the compiler made, such as the host's start, is left out, as a crash's stack leaves it out.
                let frames = stack.Frames
                stopped <-
                    frames
                    |> List.mapi (fun index frame ->
                        let depth = frames.Length - index
                        { Frame = frame; Locals = (match frameLocals.TryGetValue depth with | true, found -> Some found | _ -> None) })
                    |> List.filter (fun stoppedFrame -> not (stoppedFrame.Frame.Name.StartsWith "__"))
                references.Clear()
                hovered.Clear()
                // Where it stopped, by its statement, for stepping back: where it stopped, or a crash's last statement.
                stoppedAt <- (match at with Some at -> Some at | None when history.Count > 0 -> Some (fst history.[history.Count - 1]) | None -> None) |> Option.map (fun at -> steps, at)
                resumed <- None)
            event
                "stopped"
                [ yield "reason", Dap.string reason
                  yield "threadId", Dap.number threadId.Value
                  yield "allThreadsStopped", Dap.boolean true
                  match description with
                  | Some text -> yield "text", Dap.string text
                  | None -> () ]
            let resume =
                lock gate (fun () ->
                    while resumed.IsNone && not terminating do
                        Monitor.Wait gate |> ignore
                    resumed)
            if terminating || rewinding then raise Terminated
            match resume, at with
            | Some resume, Some at ->
                lock gate (fun () ->
                    // A pause asked for while the program was stopped is undone by resuming it, as the session's is.
                    Volatile.Write(&pauseAsked.contents, false)
                    stoppedAt <- None
                    session <- DebugSession.resume resume at session)
            | _ -> ()

        let reasonName (reason: StopReason) =
            match reason with
            | AtBreakpoint -> "breakpoint"
            | AfterStep -> "step"
            | Paused -> "pause"

        let locationOf (probe: Probe) =
            match probe.Place with
            | (_, file, line, _) :: _ -> Some { File = file; Line = line; Depth = stack.Depth }
            | [] -> None

        let listener =
            { new IProbeListener with
                member _.Probe probe =
                    if terminating || rewinding then raise Terminated
                    // While a probe's locals are written, the printers run code of their own, a map's `toList`, whose
                    // probes would write its locals again, without end: those probes are passed over, their entries and
                    // returns in pairs, so the stack is as it was.
                    if writing then NoLocals
                    else
                    let wanted =
                        let before = stack.Depth
                        stack.Pass probe
                        match probe.Kind with
                        | Entry _ ->
                            // A new frame: what the debugger had at its depth was another's.
                            frameLocals.Remove(stack.Depth) |> ignore
                            match locationOf probe with
                            | None -> NoLocals
                            | Some at ->
                                let reason =
                                    lock gate (fun () ->
                                        takePause ()
                                        let reason, next = DebugSession.onEntry at session
                                        session <- next
                                        reason)
                                match reason with
                                | Some reason when isLibrary at.File ->
                                    stopHere (reasonName reason) None (Some at)
                                    NoLocals
                                | Some reason ->
                                    written.Clear()
                                    pending <- Some(reason, at)
                                    InFull
                                | None -> NoLocals
                        | Return ->
                            frameLocals.Remove before |> ignore
                            locationOf probe |> Option.iter (fun at -> lock gate (fun () -> session <- DebugSession.passed at session))
                            NoLocals
                        // Just before a call that never returns: the locals are always asked for, and kept as the frame's.
                        // It runs once, on the way into a crash, so it costs nothing a run that doesn't crash pays.
                        | Crashing ->
                            match locationOf probe with
                            | None -> NoLocals
                            | Some at when isLibrary at.File -> NoLocals
                            | Some at ->
                                written.Clear()
                                recordingAt <- Some at
                                InFull
                        | Statement ->
                            match locationOf probe with
                            | None -> NoLocals
                            | Some at ->
                                steps <- steps + 1L
                                furthest <- max furthest steps
                                history.Add((at, stack.Innermost |> Option.exists (fun frame -> not (frame.Name.StartsWith "__"))))
                                // The pause asked for taken, and the session read and written, at once, so that none is lost.
                                let reason =
                                    lock gate (fun () ->
                                        takePause ()
                                        let reason, next =
                                            match aiming with
                                            // A run again stops at the statement it steps back to, and nowhere before it.
                                            | Some (step, reason) when step = steps ->
                                                aiming <- None
                                                Some reason, { session with StoppedAt = None }
                                            | Some _ -> None, session
                                            | None when stopOnEntry ->
                                                stopOnEntry <- false
                                                Some Paused, { session with StoppedAt = None }
                                            | None -> DebugSession.onStatement at session
                                        session <- next
                                        reason)
                                written.Clear()
                                match reason with
                                // A frame of the standard library's or a package's has no locals the debugger writes:
                                // their code makes values a part at a time, an array before its elements, which a
                                // printer would read half made. It stops there with none.
                                | Some reason when isLibrary at.File ->
                                    stopHere (reasonName reason) None (Some at)
                                    NoLocals
                                | None when isLibrary at.File -> NoLocals
                                | Some reason ->
                                    // It stops once the locals are written, before the statement runs (see `Written`), and
                                    // shows them whole.
                                    pending <- Some(reason, at)
                                    InFull
                                | None ->
                                    // Each statement's locals are kept as its frame's, so that a frame further out shows its
                                    // locals as of its call. Within a budget each, so that a large value, written at every
                                    // statement, costs no more than a small one (#3253).
                                    recordingAt <- Some at
                                    WithinBudget
                    writing <- wanted <> NoLocals
                    wanted
                member _.Local(name, text) = written.Add((name, text))
                member _.Written() =
                    writing <- false
                    match pending with
                    | Some(reason, at) ->
                        pending <- None
                        frameLocals.[at.Depth] <- (List.ofSeq written, at.Line)
                        stopHere (reasonName reason) None (Some at)
                    | None ->
                        match recordingAt with
                        | Some at ->
                            recordingAt <- None
                            frameLocals.[at.Depth] <- (List.ofSeq written, at.Line)
                        | None -> ()
                member _.Crashed message = stopHere "exception" (Some message) None }

        describe (fun () ->
            let frames = try stack.Frames |> List.map string |> String.concat " < " with ex -> $"(unread: {ex.Message})"
            let pendingText = match pending with Some(reason, at) -> $"{reasonName reason} at {at.File}:{at.Line}" | None -> "none"
            $"pauseAsked {Volatile.Read(&pauseAsked.contents)}, pausing {session.Pausing}, pending {pendingText}, writing {writing}, "
            + $"resumed {resumed.IsSome}, terminating {terminating}, statements passed {steps}, program's stack: {frames}")

        // The program, once the client has set its breakpoints, on a thread of its own, which ends the session.
        let mutable exitCode = 0
        let mutable program: Thread = null
        let runOnce () =
            try
                let io =
                    if target.InTerminal then Inherited
                    else ToFiles(emptyInput, (let _, file, _ = streams.[0] in file), (let _, file, _ = streams.[1] in file), [])
                // Each test is a program of its own: what the debugger kept of the one before is dropped.
                let starting () =
                    stack.Clear()
                    frameLocals.Clear()
                match target.Serve, target.Tests, target.Recorded with
                | _ when target.Step.IsSome -> target.Step.Value io listener
                | Some serveIt, _, _ ->
                    serveIt
                        io
                        { Listener = listener
                          Arrived =
                            fun number name ->
                                lock gate (fun () -> requests.[number] <- name)
                                event "thread" [ "reason", Dap.string "started"; "threadId", Dap.number number ]
                          Starting =
                            fun number ->
                                starting ()
                                // Stepping stays in the request it started in: the next request starts as a run does.
                                lock gate (fun () ->
                                    threadId.Value <- number
                                    session <- { session with Resume = (Continue, 0); StoppedAt = None })
                          Answered =
                            fun number ->
                                lock gate (fun () -> requests.Remove number |> ignore)
                                event "thread" [ "reason", Dap.string "exited"; "threadId", Dap.number number ] }
                        servingStopped.Token
                | None, Some runTests, _ -> runTests starting listener
                | None, None, Some (mode, start) ->
                    WasmRunner.runListeningRecorded io target.Arguments target.Directories target.Wasm start listener mode called (fun () -> steps >= echoFrom)
                | None, None, None -> WasmRunner.runListening io target.Arguments target.Directories target.Wasm listener
            with Terminated -> Ok()
        let run () =
            let mutable outcome = runOnce ()
            // Each step back runs the replay again, from its start, with what the run before kept dropped.
            while lock gate (fun () -> rewinding) do
                flush ()
                lock streams (fun () ->
                    for _, file, offset in streams do
                        File.WriteAllBytes(file, [||])
                        offset.Value <- 0L)
                lock gate (fun () ->
                    rewinding <- false
                    aiming <- rewindTo
                    rewindTo <- None
                    calls.Clear()
                    references.Clear()
                    hovered.Clear())
                stack.Clear()
                frameLocals.Clear()
                history.Clear()
                steps <- 0L
                echoFrom <- furthest
                outcome <- runOnce ()
            flush ()
            exitCode <-
                match outcome with
                | Ok () -> 0
                | Error _ when terminating -> 0
                | Error error ->
                    let text, code = target.Report error
                    // Where the program wrote, after what it wrote.
                    if text <> "" && target.InTerminal then eprintf "%s" text
                    elif text <> "" then event "output" [ "category", Dap.string "stderr"; "output", Dap.string text ]
                    code
            event "exited" [ "exitCode", Dap.number exitCode ]
            event "terminated" []

        // Sends what the program writes on as it writes it, until the session ends.
        use timer = new Timer((fun _ -> try flush () with _ -> ()), null, 100, 100)

        let source (file: string) =
            match target.FileOf file with
            | Some path -> Dap.object [ "name", Dap.string (Path.GetFileName path); "path", Dap.string path ]
            | None -> Dap.object [ "name", Dap.string file; "presentationHint", Dap.string "deemphasize" ]

        let resumeWith (request: JsonObject) (resume: Resume) =
            respond request [ "allThreadsContinued", Dap.boolean true ]
            lock gate (fun () ->
                resumed <- Some resume
                Monitor.PulseAll gate)

        let mutable serving = true
        while serving do
            match Dap.read input with
            | None ->
                // The client has gone: the program ends with it.
                lock gate (fun () ->
                    terminating <- true
                    Monitor.PulseAll gate)
                servingStopped.Cancel()
                serving <- false
            | Some request ->
                let arguments = request.["arguments"]
                match request.["command"].GetValue<string>() with
                | "initialize" ->
                    respond
                        request
                        [ "supportsConfigurationDoneRequest", Dap.boolean true
                          "supportsTerminateRequest", Dap.boolean true
                          "supportsEvaluateForHovers", Dap.boolean true
                          // A replay steps back by running again, which a run of its own can't.
                          "supportsStepBack", Dap.boolean isReplay ]
                    event "initialized" []
                | "launch" ->
                    stopOnEntry <- (match arguments with null -> false | arguments -> match arguments.["stopOnEntry"] with null -> false | value -> value.GetValue<bool>())
                    respond request []
                | "setBreakpoints" ->
                    let path = arguments.["source"].["path"].GetValue<string>()
                    let file = target.ShownOf path
                    let requested =
                        match arguments.["breakpoints"] with
                        | null -> []
                        | breakpoints -> breakpoints.AsArray() |> Seq.map (fun breakpoint -> breakpoint.["line"].GetValue<int>()) |> List.ofSeq
                    let resolved = DebugSession.resolve statements file requested
                    lock gate (fun () -> session <- DebugSession.withBreakpoints file (resolved |> List.choose snd) session)
                    respond
                        request
                        [ "breakpoints",
                          Dap.array (
                              resolved
                              |> List.map (fun (line, actual) ->
                                  match actual with
                                  | Some actual -> Dap.object [ "verified", Dap.boolean true; "line", Dap.number actual ] :> JsonNode
                                  | None ->
                                      Dap.object [ "verified", Dap.boolean false; "line", Dap.number line; "message", Dap.string "No statement is on this line or after it" ]
                                      :> JsonNode)
                          ) ]
                | "configurationDone" ->
                    respond request []
                    if isNull program then
                        program <- Thread(run, IsBackground = true)
                        program.Start()
                | "threads" ->
                    let threads =
                        if target.Serve.IsSome then lock gate (fun () -> requests |> Seq.map (fun request -> request.Key, request.Value) |> List.ofSeq)
                        else [ runThread, "main" ]
                    respond request [ "threads", Dap.array (threads |> List.map (fun (id, name) -> Dap.object [ "id", Dap.number id; "name", Dap.string name ] :> JsonNode)) ]
                | "stackTrace" ->
                    // A request waiting its turn has no frames yet.
                    let frames =
                        lock gate (fun () ->
                            match Dap.integer "threadId" arguments with
                            | Some asked when asked <> threadId.Value -> []
                            | _ -> stopped)
                    respond
                        request
                        [ "stackFrames",
                          Dap.array (
                              frames
                              |> List.mapi (fun index stoppedFrame ->
                                  let frame = stoppedFrame.Frame
                                  Dap.object
                                      [ yield "id", Dap.number (index + 1)
                                        yield "name", Dap.string frame.Name
                                        match frame.Place with
                                        | Some(file, line) ->
                                            yield "source", source file :> JsonNode
                                            yield "line", Dap.number line
                                        | None -> yield "line", Dap.number 0
                                        yield "column", Dap.number (max 1 frame.Column) ]
                                  :> JsonNode)
                          )
                          "totalFrames", Dap.number frames.Length ]
                | "scopes" ->
                    let frames = lock gate (fun () -> stopped)
                    let frameId = Dap.integer "frameId" arguments |> Option.defaultValue 1
                    let scope (name: string) (reference: int) = Dap.object [ "name", Dap.string name; "variablesReference", Dap.number reference; "expensive", Dap.boolean false ]
                    // The calls the run has made so far, on the frame it stopped in, in a run recorded or replayed alone.
                    let callsScope =
                        if frameId = 1 && target.Recorded.IsSome then
                            let count = lock gate (fun () -> calls.Count)
                            [ Dap.object
                                  [ "name", Dap.string "Calls"
                                    "variablesReference", Dap.number (if count = 0 then 0 else callsReference)
                                    "indexedVariables", Dap.number count
                                    "expensive", Dap.boolean false ]
                              :> JsonNode ]
                        else []
                    match frames |> List.tryItem (frameId - 1) with
                    | Some { Locals = Some(locals, line) } ->
                        let parts = locals |> List.map (fun (name, text) -> name, ValueTree.parse text)
                        let reference = lock gate (fun () -> referenceOf parts)
                        let name =
                            if frameId = 1 then "Locals"
                            // Written within a budget as the program went on: a value cut short ends in `…`.
                            elif locals |> List.exists (fun (_, text) -> text.Contains "…") then
                                $"Locals at line {line}, values cut short: stop in this frame to see them whole"
                            else $"Locals at line {line}"
                        respond request [ "scopes", Dap.array ((scope name reference :> JsonNode) :: callsScope) ]
                    | Some { Frame = { Place = Some(file, _) } } when isLibrary file ->
                        respond request [ "scopes", Dap.array ((scope "The standard library's and packages' locals aren't shown" 0 :> JsonNode) :: callsScope) ]
                    | Some _ ->
                        respond request [ "scopes", Dap.array ((scope "No locals yet: this frame hasn't reached a statement" 0 :> JsonNode) :: callsScope) ]
                    | None -> refuse request "There is no such frame"
                | "variables" ->
                    let reference = Dap.integer "variablesReference" arguments |> Option.defaultValue 0
                    let variables =
                        lock gate (fun () ->
                            match references.TryGetValue reference with
                            // A page of the calls, newest first, from `start`, `count` of them, or all that are left.
                            | _ when reference = callsReference ->
                                let start = Dap.integer "start" arguments |> Option.defaultValue 0 |> max 0
                                let count = Dap.integer "count" arguments |> Option.filter (fun count -> count > 0) |> Option.defaultValue calls.Count
                                [ for index in start .. min (calls.Count - 1) (start + count - 1) do
                                      let shown = calls.[calls.Count - 1 - index]
                                      Dap.object
                                          [ "name", Dap.string $"#{shown.Number}"
                                            "value", Dap.string (RecordedCalls.summary shown)
                                            "variablesReference", Dap.number (referenceOf (RecordedCalls.details shown)) ]
                                      :> JsonNode ]
                            | true, parts ->
                                parts
                                |> List.map (fun (name, value) ->
                                    Dap.object
                                        [ "name", Dap.string name
                                          "value", Dap.string value.Text
                                          "variablesReference", Dap.number (referenceOf value.Parts) ]
                                    :> JsonNode)
                            | _ -> [])
                    respond request [ "variables", Dap.array variables ]
                | "stepBack"
                | "reverseContinue" when not isReplay ->
                    refuse request "Stepping back needs a recorded run: debug it with --replay"
                | "stepBack"
                | "reverseContinue" ->
                    match lock gate (fun () -> stoppedAt) with
                    | None -> refuse request "The program isn't stopped"
                    | Some (current, at) ->
                        let earlier = List.ofSeq history |> List.truncate (int current)
                        let target =
                            if request.["command"].GetValue<string>() = "stepBack" then DebugSession.stepBack earlier current at, AfterStep
                            else
                                match DebugSession.reverseContinue session earlier current with
                                | step, true -> step, AtBreakpoint
                                | step, false -> step, Paused
                        respond request []
                        lock gate (fun () ->
                            rewindTo <- Some target
                            rewinding <- true
                            resumed <- Some Continue
                            Monitor.PulseAll gate)
                | "continue" -> resumeWith request Continue
                | "next" -> resumeWith request StepOver
                | "stepIn" -> resumeWith request StepIn
                | "stepOut" -> resumeWith request StepOut
                | "evaluate" ->
                    // In the frame asked for, the one the program stopped in by default, with its locals as the frame has them.
                    let frames = lock gate (fun () -> stopped)
                    let frameId = Dap.integer "frameId" arguments |> Option.defaultValue 1
                    let expression = arguments.["expression"].GetValue<string>()
                    match frames |> List.tryItem (frameId - 1) with
                    // Hovering is answered from the frame's locals alone, a local or a part of one by its path, and never
                    // compiles: the editor asks at every move of the mouse.
                    | Some { Locals = Some(locals, _) } when Dap.text "context" arguments = Some "hover" ->
                        let local name =
                            match hovered.TryGetValue(struct (frameId, name)) with
                            | true, tree -> Some tree
                            | _ ->
                                locals
                                |> List.tryFind (fst >> (=) name)
                                |> Option.map (fun (_, text) ->
                                    let tree = ValueTree.parse text
                                    hovered.[struct (frameId, name)] <- tree
                                    tree)
                        let shown =
                            lock gate (fun () ->
                                match ValueTree.path expression with
                                | Some(name :: parts) -> local name |> Option.bind (fun tree -> ValueTree.partAt tree parts) |> Option.map (fun value -> value, referenceOf value.Parts)
                                | _ -> None)
                        match shown with
                        | Some(value, reference) -> respond request [ "result", Dap.string value.Text; "variablesReference", Dap.number reference ]
                        | None -> refuse request "Hovering shows a local of this frame, or a part of one"
                    | Some { Frame = { Place = Some(file, line) }; Locals = Some(locals, _) } ->
                        match target.Evaluate { File = file; Line = line; Locals = locals; Expression = expression } with
                        | Ok text ->
                            let value = ValueTree.parse text
                            let reference = lock gate (fun () -> referenceOf value.Parts)
                            respond request [ "result", Dap.string text; "variablesReference", Dap.number reference ]
                        | Error message -> refuse request message
                    | Some _ -> refuse request "This frame has no locals yet: an expression is evaluated in a frame that has reached a statement"
                    | None -> refuse request "The program isn't stopped"
                | "pause" ->
                    Volatile.Write(&pauseAsked.contents, true)
                    respond request []
                | "disconnect"
                | "terminate" ->
                    lock gate (fun () ->
                        terminating <- true
                        Monitor.PulseAll gate)
                    servingStopped.Cancel()
                    if not (isNull program) then program.Join(TimeSpan.FromSeconds 10.0) |> ignore
                    respond request []
                    if request.["command"].GetValue<string>() = "disconnect" then serving <- false
                | command -> refuse request $"'{command}' isn't supported"
        if not (isNull program) then program.Join(TimeSpan.FromSeconds 10.0) |> ignore
        try Directory.Delete(folder, true) with _ -> ()
        exitCode

    /// Serves a session for `target` on `input` and `output`, and gives the exit code it ends with (see `serveDescribing`).
    let serve (input: Stream) (output: Stream) (target: DebugTarget) : int = serveDescribing input output target ignore
