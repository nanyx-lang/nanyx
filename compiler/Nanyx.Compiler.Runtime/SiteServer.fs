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

    /// What a page served for development asks of `nanyx run` besides its files: the number of the build, how many times
    /// it has been asked to replay, to ask it once more, and what to do with what a reload did.
    type Development =
        { Build: unit -> int
          Replays: unit -> int
          Replay: unit -> unit
          Reloaded: string -> unit }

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

    /// Whether `path`, a request's path, is one `tryAnswer` answers from `directory`: `reloadPath`, or a file of it.
    let answers (directory: string) (path: string) = path = reloadPath || (fileFor directory path).IsSome

    /// Answers `context` with the number of the build `build` gives at `reloadPath`, or a file of `directory`, and gives
    /// whether it did: not for a path that names neither. A file is read when it is asked for, so a build that writes the
    /// directory again is served at once. The HTTP host's server answers so where its program doesn't, for the browser
    /// app its `client` setting names.
    let tryAnswer (directory: string) (build: unit -> int) (context: HttpListenerContext) : bool =
        let path = context.Request.Url.AbsolutePath
        if path = reloadPath then
            reply context 200 "text/plain; charset=utf-8" (Encoding.UTF8.GetBytes(string (build ())))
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

    /// Answers `context` at `replayPath` or `reloadedPath` as `development` says, and gives whether it did.
    let private tryAnswerDevelopment (development: Development) (context: HttpListenerContext) : bool =
        let path = context.Request.Url.AbsolutePath
        let posted = context.Request.HttpMethod = "POST"
        let text (body: string) = reply context 200 "text/plain; charset=utf-8" (Encoding.UTF8.GetBytes body)
        if path = replayPath then
            if posted then development.Replay()
            text (string (development.Replays()))
            true
        elif path = reloadedPath && posted then
            use reader = new StreamReader(context.Request.InputStream, Encoding.UTF8)
            development.Reloaded(reader.ReadToEnd().Trim())
            text ""
            true
        else
            false

    /// The answer to `context`: what `tryAnswerDevelopment` or `tryAnswer` gives, or a 404.
    let private answer (directory: string) (development: Development) (context: HttpListenerContext) =
        if not (tryAnswerDevelopment development context || tryAnswer directory development.Build context) then
            reply context 404 "text/plain; charset=utf-8" (Encoding.UTF8.GetBytes "Not Found")

    /// Serves the files of `directory` on `port` until `stop` is cancelled, saying its address to `listening` once it
    /// listens, with `development` giving the number of the build being served and answering the page's replays and
    /// reloads. Each request is answered on a thread of the pool, so a page's requests are answered at the same time. Or
    /// why it can't listen.
    let serve (directory: string) (port: int) (development: Development) (stop: CancellationToken) (listening: string -> unit) : Result<unit, RunError> =
        use listener = new HttpListener()
        let address = $"http://localhost:{port}/"
        listener.Prefixes.Add address
        match (try listener.Start(); None with :? HttpListenerException as ex -> Some ex.Message) with
        | Some reason -> Error(CannotServe(port, reason))
        | None ->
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
                listener.Stop()
            Ok()
