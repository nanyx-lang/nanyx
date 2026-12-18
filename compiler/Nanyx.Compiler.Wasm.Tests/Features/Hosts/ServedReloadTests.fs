/// Hot reloading a served program (#3783): under `nanyx run --watch`, a change to a program under the HTTP host swaps its
/// build under the listener, which never stops. A request finishes on the build it started on, a build that doesn't
/// compile is never loaded, and the project's pinned traces are replayed through the new build. The tests count the
/// requests answered and wait for runs to end; none times anything.
module TranspilerWasmTests.Features.Hosts.ServedReload

open System
open System.IO
open System.Net.Http
open System.Threading
open System.Threading.Tasks
open Xunit
open Nanyx.Runtime.Recording
open TranspilerWasmTestHelpers

/// A handler that answers every request with `text`.
let private answering (text: string) =
    $"module main\n\n@entry\ndef main: Request -> Response = {{ _ -> Response.text(200, \"{text}\") }}\n"

/// Waits until `condition` holds, failing with `what` if it never does: the limit is there only so that a test whose
/// condition never comes fails, rather than hangs.
let private waitUntil (what: string) (condition: unit -> bool) =
    let deadline = DateTime.UtcNow.AddMinutes 2.0
    while not (condition ()) do
        Assert.True(DateTime.UtcNow < deadline, $"Waited too long for {what}")
        Thread.Sleep 50

/// What `client` answers at `path`, or none when nothing does.
let private text (client: HttpClient) (path: string) =
    try Some(client.GetStringAsync(path: string).GetAwaiter().GetResult()) with _ -> None

/// Runs `nanyx run --watch` on the server in `directory`, which serves on `port`, and once it answers, calls `test` with a
/// client and what waits for the run of a number to end; then stops the watch. What it wrote to stderr.
let private watching (directory: string) (port: int) (test: HttpClient -> (int -> unit) -> unit) =
    use stop = new CancellationTokenSource()
    let ended = Collections.Concurrent.ConcurrentDictionary<int, unit>()
    let watch =
        Task.Factory.StartNew(
            (fun () -> nanyxWatching stop.Token directory [ "run"; directory ] (fun number hasEnded -> if hasEnded then ended.TryAdd(number, ()) |> ignore)),
            TaskCreationOptions.LongRunning)
    use client = new HttpClient(BaseAddress = Uri $"http://localhost:{port}", Timeout = TimeSpan.FromSeconds 60.0)
    try
        // As `serving` waits for its server: the first build is the watch's first run, so it may take a while on a busy
        // machine, and a server that doesn't answer says what the watch wrote.
        waitForServer port (TimeSpan.FromMinutes 2.0) watch stop
        Assert.False(watch.IsCompleted, $"The watch stopped, and another server answered on its port:\n{(if watch.IsCompleted then watch.Result.StandardError else String.Empty)}")
        test client (fun number -> waitUntil $"run {number} to end" (fun () -> ended.ContainsKey number))
    finally
        stop.Cancel()
    watch.Result.StandardError.ReplaceLineEndings "\n"

[<Fact>]
let ``A reload swaps the build under the listener, and no request is dropped`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port (answering "one")
    let main = Path.Combine(directory.Path, "src", "main.nyx")
    let mutable answered = 0
    let mutable dropped = 0
    let errors =
        watching directory.Path port (fun client wait ->
            use asking = new CancellationTokenSource()
            // Requests go on being sent, one after another, across the reload.
            let sending =
                Task.Factory.StartNew(
                    (fun () ->
                        while not asking.IsCancellationRequested do
                            match text client "/" with
                            | Some("one" | "two") -> Interlocked.Increment &answered |> ignore
                            | _ -> Interlocked.Increment &dropped |> ignore),
                    TaskCreationOptions.LongRunning)
            File.WriteAllText(main, answering "two")
            wait 2
            waitUntil "the new build to answer" (fun () -> text client "/" = Some "two")
            asking.Cancel()
            sending.Wait())
    Assert.Equal(0, dropped)
    Assert.True(answered > 0, "No request was answered")
    Assert.Contains("[watch] Run 2 reloaded the server", errors)
    // Served once: the listener never stopped.
    Assert.Equal(1, errors.Split('\n') |> Array.filter (fun line -> line.StartsWith "Serving ") |> Array.length)

[<Fact>]
let ``A request in flight across a reload is answered by the build it started on`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    use arrived = new ManualResetEventSlim(false)
    use release = new ManualResetEventSlim(false)
    // What the first build's slow request waits on, held until the new build serves.
    use upstream =
        new TestServer(fun _ path _ _ ->
            if path = "/held" then
                arrived.Set()
                release.Wait(TimeSpan.FromMinutes 2.0) |> ignore
            200, [], "")
    let handler (text: string) =
        $"module main\n\nimport nanyx.http/client as http\n\n@entry\ndef main: [Async, Http] Request -> Response = {{ request ->\n  match Request.path(request)\n    | \"/slow\" ->\n      match http.get(\"{upstream.Url}/held\")\n        | _ -> Response.text(200, \"{text}\")\n    | _ -> Response.text(200, \"{text}\")\n}}\n"
    writeHttpHostPackage directory.Path port (handler "one")
    let main = Path.Combine(directory.Path, "src", "main.nyx")
    let mutable slow = ""
    let errors =
        watching directory.Path port (fun client wait ->
            let inFlight = client.GetStringAsync("/slow")
            Assert.True(arrived.Wait(TimeSpan.FromMinutes 2.0), "The slow request never reached its upstream")
            File.WriteAllText(main, handler "two")
            wait 2
            Assert.Equal(Some "two", text client "/")
            release.Set()
            slow <- inFlight.GetAwaiter().GetResult())
    Assert.Equal("one", slow)
    Assert.Contains("[watch] Run 2 reloaded the server", errors)

[<Fact>]
let ``A build that doesn't compile is never loaded, and the last that did goes on serving`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port (answering "one")
    let main = Path.Combine(directory.Path, "src", "main.nyx")
    let errors =
        watching directory.Path port (fun client wait ->
            File.WriteAllText(main, "module main\n\n@entry\ndef main: Request -> Response = { _ -> Response.text(200, ) }\n")
            wait 2
            Assert.Equal(Some "one", text client "/"))
    Assert.Contains("error NYX", errors)
    Assert.Contains("[watch] Run 2 failed in", errors)
    Assert.Contains("the last build that compiled goes on serving", errors)

[<Fact>]
let ``After a reload, each pinned trace that now diverges is said, with where`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port (answering "one")
    let main = Path.Combine(directory.Path, "src", "main.nyx")
    let errors =
        watching directory.Path port (fun client wait ->
            // The requests the server has answered are traced; one is pinned.
            let traces () = TraceStore.list directory.Path None
            waitUntil "a request's trace" (fun () -> not (List.isEmpty (traces ())))
            TraceStore.pin (List.head (traces ())).Path |> ignore
            // The new build reads the store, which the trace's request never did.
            File.WriteAllText(
                main,
                "module main\n\n@entry\ndef main: [KeyValue] Request -> Response = { _ ->\n  match get(\"visits\")\n    | #some(n) -> Response.text(200, n)\n    | #notFound -> Response.text(200, \"none\")\n}\n"
            )
            wait 2)
    Assert.Contains("[watch] Run 2 reloaded the server", errors)
    Assert.Contains("The pinned trace of GET / now diverges", errors)
    Assert.Contains("(src/main.nyx:", errors)
