namespace Nanyx.Runtime

open System
open System.IO
open System.Net
open System.Text
open System.Threading

/// Serving a program built under a host whose runner is a web page, as the browser host's is, for local development
/// (`nanyx run`): the files of the directory `nanyx build` wrote, the module beside its runner, each answered with the
/// headers that make the page cross-origin isolated, which a page needs for `SharedArrayBuffer` and so for its worker to
/// wait for events. `reloadPath` answers the number of the build being served, which goes up each time the program is
/// built again: the runner's page asks for it now and then, and reloads when it changes. Served any other way, the page
/// gets no answer there, and never reloads. `replayPath` and `reloadedPath` are the page's in development too: one asks it
/// to replay its app from the start, and it tells the other what each reload did.
module SiteServer =
    /// The path that answers the number of the build being served.
    [<Literal>]
    let reloadPath = "/__nanyx/reload"

    /// The path that answers how many times the page has been asked to replay its app from the start, which a `POST`
    /// asks once more: the page reloads, replaying the messages of its timeline even when the model's type is unchanged
    /// (see the browser host's runner).
    [<Literal>]
    let replayPath = "/__nanyx/replay"

    /// The path the page `POST`s to with what its last reload did, a line such as `Kept the model`, which `nanyx run`
    /// prints.
    [<Literal>]
    let reloadedPath = "/__nanyx/reloaded"

    /// The path that answers the saved timeline `nanyx run --replay <file>` opens, the file's text, which a page that has
    /// nothing carried from a reload starts its app from (#3779): empty when none is opened.
    [<Literal>]
    let openedPath = "/__nanyx/opened"

    /// What a page served for development asks of `nanyx run` besides its files: the number of the build, how many times
    /// it has been asked to replay, to ask it once more, what to do with what a reload did, and the saved timeline it
    /// opens, if one is opened.
    type Development =
        { Build: unit -> int
          Replays: unit -> int
          Replay: unit -> unit
          Reloaded: string -> unit
          Opened: unit -> string option }

    /// The headers every answer has: those that make the page cross-origin isolated, and one that keeps the browser from
    /// keeping a file, so that a reload gets the new build.
    let headers =
        [ "Cross-Origin-Opener-Policy", "same-origin"
          "Cross-Origin-Embedder-Policy", "require-corp"
          "Cache-Control", "no-store" ]

    /// The media type a file is served as, by its extension.
    let contentType (file: string) =
        match Path.GetExtension(file).ToLowerInvariant() with
        | ".html" -> "text/html; charset=utf-8"
        | ".js"
        | ".mjs" -> "text/javascript; charset=utf-8"
        | ".css" -> "text/css; charset=utf-8"
        | ".json" -> "application/json"
        | ".wasm" -> "application/wasm"
        | ".svg" -> "image/svg+xml"
        | ".png" -> "image/png"
        | ".ico" -> "image/x-icon"
        | ".txt" -> "text/plain; charset=utf-8"
        | _ -> "application/octet-stream"

    /// The file of `directory` that `path`, a request's path, names, with `index.html` for a directory: none for a file
    /// that isn't there, or a path that climbs out of it.
    let fileFor (directory: string) (path: string) : string option =
        let root = Path.GetFullPath directory
        let relative = Uri.UnescapeDataString(path).TrimStart('/')
        let full = Path.GetFullPath(Path.Combine(root, relative))
        let inside = full = root || full.StartsWith(Path.TrimEndingDirectorySeparator root + string Path.DirectorySeparatorChar)
        let file = if Directory.Exists full then Path.Combine(full, "index.html") else full
        if inside && File.Exists file then Some file else None

    /// Writes `status`, the media type `kind` and `body` as the answer to `context`, with `headers`: all but the body for
    /// a `HEAD` request.
    let private reply (context: HttpListenerContext) (status: int) (kind: string) (body: byte array) =
        let response = context.Response
        response.StatusCode <- status
        response.ContentType <- kind
        for name, value in headers do
            response.Headers.Add(name, value)
        response.ContentLength64 <- int64 body.Length
        if context.Request.HttpMethod <> "HEAD" then
            response.OutputStream.Write(body, 0, body.Length)
        response.Close()

    /// The path the editor sends a command for the app's timeline to, as a line, `model 3`, and is answered with what the
    /// page's `nanyxTimeline` answers (see `TimelineRelay`).
    [<Literal>]
    let timelinePath = "/__nanyx/timeline"

    /// The path the page asks for the editor's next command at, and the one it sends its answer to.
    let private nextCommandPath = timelinePath + "/next"
    let private answerPath = timelinePath + "/answer"

    /// How long the editor waits for the page to answer a command, and the page for a command, before it is told there is
    /// none.
    let private answerWait = TimeSpan.FromSeconds 5.0
    let private commandWait = TimeSpan.FromSeconds 20.0

    /// Passes the editor's commands for an app's timeline to its page, which has the timeline, and the page's answers back:
    /// the editor can't reach the page, which is in the browser, but both can reach the server. A command waits to be
    /// taken by the page, which asks for one again as soon as it has answered the last; one whose editor stopped waiting
    /// is dropped, so a page opened later doesn't run it.
    type private TimelineRelay() =
        let gate = obj ()
        let waiting = Collections.Generic.Queue<int * string>()
        let answers = Collections.Generic.Dictionary<int, Tasks.TaskCompletionSource<string>>()
        let commandCame = new SemaphoreSlim(0)
        let mutable lastId = 0

        /// The page's answer to `command`, or none if no page answers in time. It waits without holding a thread, so that
        /// a pool short of threads, as a test run's is, can still run the page's side meanwhile (#3815).
        member _.Ask(command: string) : Tasks.Task<string option> =
            let answer = Tasks.TaskCompletionSource<string>(Tasks.TaskCreationOptions.RunContinuationsAsynchronously)
            let id =
                lock gate (fun () ->
                    lastId <- lastId + 1
                    answers.[lastId] <- answer
                    waiting.Enqueue((lastId, command))
                    lastId)
            commandCame.Release() |> ignore
            task {
                try
                    let! given = answer.Task.WaitAsync answerWait
                    return Some given
                with :? TimeoutException ->
                    lock gate (fun () -> answers.Remove id |> ignore)
                    return None
            }

        /// The next command an editor still waits for the answer to, with its number, or none if none comes in time. It
        /// waits without holding a thread, as `Ask` does.
        member _.Next() : Tasks.Task<(int * string) option> =
            task {
                let! came = commandCame.WaitAsync commandWait
                if not came then return None
                else
                    return
                        lock gate (fun () ->
                            let mutable found = None
                            while found.IsNone && waiting.Count > 0 do
                                let id, command = waiting.Dequeue()
                                if answers.ContainsKey id then found <- Some(id, command)
                            found)
            }

        /// Gives the editor waiting for command `id` the page's answer, `text`.
        member _.Answer(id: int, text: string) =
            let waitingFor =
                lock gate (fun () ->
                    match answers.TryGetValue id with
                    | true, answer ->
                        answers.Remove id |> ignore
                        Some answer
                    | false, _ -> None)
            waitingFor |> Option.iter (fun answer -> answer.TrySetResult text |> ignore)

    /// The relay of the app served from each directory, by its full path.
    let private relays = Collections.Concurrent.ConcurrentDictionary<string, TimelineRelay>()

    let private relayOf (directory: string) = relays.GetOrAdd(Path.GetFullPath directory, fun _ -> TimelineRelay())

    /// The body of `context`'s request, as text.
    let private bodyOf (context: HttpListenerContext) =
        use reader = new StreamReader(context.Request.InputStream, Encoding.UTF8)
        reader.ReadToEnd()

    /// Answers a request for the timeline's relay (see `TimelineRelay`): the editor's command, the page's ask for the next,
    /// written as its number and the command on two lines, and the page's answer, written as the command's number and the
    /// answer on the lines after. The first two wait, so they are answered by a task that holds no thread while it does;
    /// one that fails, as one whose client went away does, is dropped.
    let private answerTimeline (directory: string) (context: HttpListenerContext) =
        let relay = relayOf directory
        let text (status: int) (body: string) = reply context status "text/plain; charset=utf-8" (Encoding.UTF8.GetBytes body)
        let later (answering: Tasks.Task<unit>) =
            answering.ContinueWith(fun (answered: Tasks.Task<unit>) -> if answered.IsFaulted then try context.Response.Abort() with _ -> ())
            |> ignore
        match context.Request.Url.AbsolutePath, context.Request.HttpMethod with
        | path, "POST" when path = timelinePath ->
            let command = (bodyOf context).Trim()
            later (task {
                match! relay.Ask command with
                | Some answer -> text 200 answer
                | None -> text 504 "No page of the app answered: open it in a browser, served by nanyx run."
            })
        | path, "GET" when path = nextCommandPath ->
            later (task {
                match! relay.Next() with
                | Some(id, command) -> text 200 $"{id}\n{command}"
                | None -> text 204 ""
            })
        | path, "POST" when path = answerPath ->
            let body = bodyOf context
            let lineEnd = body.IndexOf '\n'
            match (if lineEnd > 0 then Int32.TryParse(body.Substring(0, lineEnd)) else (false, 0)) with
            | true, id ->
                relay.Answer(id, body.Substring(lineEnd + 1))
                text 204 ""
            | _ -> text 400 "An answer is the command's number, then the answer on the lines after."
        | _ -> text 404 "Not Found"

    /// Whether `path`, a request's path, is one of the server's own, not a file: `reloadPath`, or the timeline's relay.
    let isOwnPath (path: string) = path = reloadPath || path = timelinePath || path.StartsWith(timelinePath + "/")

    /// Whether `path`, a request's path, is one `tryAnswer` answers from `directory`: one of the server's own (see
    /// `isOwnPath`), or a file of it.
    let answers (directory: string) (path: string) = isOwnPath path || (fileFor directory path).IsSome

    /// Answers `context` with the number of the build `build` gives at `reloadPath`, the timeline's relay at
    /// `timelinePath`, or a file of `directory`, and gives whether it did: not for a path that names none of them. A file
    /// is read when it is asked for, so a build that writes the directory again is served at once. The HTTP host's server
    /// answers so where its program doesn't, for the browser app its `client` setting names.
    let tryAnswer (directory: string) (build: unit -> int) (context: HttpListenerContext) : bool =
        let path = context.Request.Url.AbsolutePath
        if path = reloadPath then
            reply context 200 "text/plain; charset=utf-8" (Encoding.UTF8.GetBytes(string (build ())))
            true
        elif isOwnPath path then
            answerTimeline directory context
            true
        else
            match fileFor directory path with
            | Some file ->
                let bytes = try Some(File.ReadAllBytes file) with :? IOException -> None
                match bytes with
                | Some bytes -> reply context 200 (contentType file) bytes
                // Being written again, by a build: the page asks again when it reloads.
                | None -> reply context 503 "text/plain; charset=utf-8" (Encoding.UTF8.GetBytes "The program is being built again.")
                true
            | None -> false

    /// Answers `context` at `replayPath`, `reloadedPath` or `openedPath` as `development` says, and gives whether it did.
    let private tryAnswerDevelopment (development: Development) (context: HttpListenerContext) : bool =
        let path = context.Request.Url.AbsolutePath
        let posted = context.Request.HttpMethod = "POST"
        let text (body: string) = reply context 200 "text/plain; charset=utf-8" (Encoding.UTF8.GetBytes body)
        if path = replayPath then
            if posted then development.Replay()
            text (string (development.Replays()))
            true
        elif path = reloadedPath && posted then
            development.Reloaded((bodyOf context).Trim())
            text ""
            true
        elif path = openedPath then
            match development.Opened() with
            | Some opened -> reply context 200 "application/json" (Encoding.UTF8.GetBytes opened)
            | None -> text ""
            true
        else
            false

    /// Stops `listener` and lets go of it. On Linux, disposing of a listener finds its port's endpoint again, and where
    /// stopping let go of it, binds the port anew to do so, which fails if something has taken the port since, as an
    /// outgoing connection given it may have: what is left to let go of is let go of anyway (#3985).
    let close (listener: HttpListener) =
        try
            if listener.IsListening then listener.Stop()
            (listener :> IDisposable).Dispose()
        with :? HttpListenerException -> ()

    /// A listener started at `http://localhost:{port}/`, with that address, or why it couldn't start. One that couldn't
    /// is let go of here (see `close`). One that did is `close`d by the caller once it has served.
    let listen (port: int) : Result<HttpListener * string, string> =
        let listener = new HttpListener()
        let address = $"http://localhost:{port}/"
        listener.Prefixes.Add address
        try
            listener.Start()
            Ok(listener, address)
        with :? HttpListenerException as ex ->
            close listener
            Error ex.Message

    /// The answer to `context`: what `tryAnswerDevelopment` or `tryAnswer` gives, or a 404.
    let private answer (directory: string) (development: Development) (context: HttpListenerContext) =
        if not (tryAnswerDevelopment development context || tryAnswer directory development.Build context) then
            reply context 404 "text/plain; charset=utf-8" (Encoding.UTF8.GetBytes "Not Found")

    /// Serves the files of `directory` on `port` until `stop` is cancelled, saying its address to `listening` once it
    /// listens, with `development` giving the number of the build being served and answering the page's replays and
    /// reloads. Each request is answered on a thread of the pool, so a page's requests are answered at the same time. Or
    /// why it can't listen.
    let serve (directory: string) (port: int) (development: Development) (stop: CancellationToken) (listening: string -> unit) : Result<unit, RunError> =
        match listen port with
        | Error reason -> Error(CannotServe(port, reason))
        | Ok(listener, address) ->
            listening address
            try
                try
                    while not stop.IsCancellationRequested do
                        let context = listener.GetContextAsync().WaitAsync(stop).GetAwaiter().GetResult()
                        ThreadPool.QueueUserWorkItem(fun _ ->
                            // A request that fails, as one does whose page went away before it had the answer, as a
                            // page does that reloads, is dropped, and the server carries on.
                            try
                                answer directory development context
                            with _ ->
                                try context.Response.Abort() with _ -> ())
                        |> ignore
                with :? OperationCanceledException -> ()
            finally
                close listener
            Ok()
