/// The relay `nanyx run`'s server keeps between the editor's Timeline view and a browser app's page, which has the
/// timeline (#3777): the editor sends a command, the page asks for it, runs it, and sends back the answer the editor is
/// given.
module TranspilerWasmTests.Features.Hosts.TimelineRelay

open System
open System.Net
open System.Net.Http
open System.Text
open System.Threading
open Xunit
open Nanyx.Runtime
open TranspilerWasmTestHelpers

/// Runs `test` with a client of a site server serving an empty directory on a port of its own, stopping it after. The
/// server runs on a thread of its own, as `nanyx run`'s does on its main thread, not on one of the pool, which the
/// test run keeps short of threads (#3815).
let private servingSite (test: HttpClient -> unit) =
    use directory = new TempDirectory()
    let port = freePort ()
    use stop = new CancellationTokenSource()
    use listening = new ManualResetEventSlim(false)
    let development: SiteServer.Development = { Build = (fun () -> 1); Replays = (fun () -> 0); Replay = ignore; Reloaded = ignore; Opened = (fun () -> None) }
    let server = Tasks.Task.Factory.StartNew((fun () -> SiteServer.serve directory.Path port development stop.Token (fun _ -> listening.Set()) |> ignore), Tasks.TaskCreationOptions.LongRunning)
    Assert.True(listening.Wait(TimeSpan.FromSeconds 30.0), "The server never listened")
    use client = new HttpClient(BaseAddress = Uri $"http://localhost:{port}/", Timeout = TimeSpan.FromSeconds 60.0)
    try
        test client
    finally
        stop.Cancel()
        server.Wait(TimeSpan.FromSeconds 30.0) |> ignore

/// What `client` is answered, as its status and its text, for `body` posted to `path`.
let private post (client: HttpClient) (path: string) (body: string) =
    let response = client.PostAsync(path, new StringContent(body, Encoding.UTF8)).GetAwaiter().GetResult()
    response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

/// What `client` is answered, as its status and its text, for `path`.
let private get (client: HttpClient) (path: string) =
    let response = client.GetAsync(path: string).GetAwaiter().GetResult()
    response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

[<Fact>]
let ``The editor's command reaches the page, and the page's answer the editor`` () =
    servingSite (fun client ->
        // The page, which asks for the next command, and answers each as its timeline would: on a thread of its own, as a
        // browser's page is.
        let page =
            Tasks.Task.Factory.StartNew((fun () ->
                [ for _ in 1..2 do
                      let status, text = get client $"{SiteServer.timelinePath}/next"
                      Assert.Equal(HttpStatusCode.OK, status)
                      let id, command = text.Substring(0, text.IndexOf '\n'), text.Substring(text.IndexOf '\n' + 1)
                      let answer =
                          match command with
                          | "count" -> "3"
                          | "model 2" -> "(count = 2,\nname = \"Ada\")"
                          | other -> $"There is no command {other}"
                      Assert.Equal(HttpStatusCode.NoContent, fst (post client $"{SiteServer.timelinePath}/answer" $"{id}\n{answer}"))
                      command ]), Tasks.TaskCreationOptions.LongRunning)
        Assert.Equal((HttpStatusCode.OK, "3"), post client SiteServer.timelinePath "count")
        // An answer of several lines comes whole.
        Assert.Equal((HttpStatusCode.OK, "(count = 2,\nname = \"Ada\")"), post client SiteServer.timelinePath "model 2\n")
        Assert.Equal<string list>([ "count"; "model 2" ], page.GetAwaiter().GetResult()))

[<Fact>]
let ``A command no page answers is answered with why`` () =
    servingSite (fun client ->
        let status, text = post client SiteServer.timelinePath "count"
        Assert.Equal(HttpStatusCode.GatewayTimeout, status)
        Assert.Equal("No page of the app answered: open it in a browser, served by nanyx run.", text))

[<Fact>]
let ``An answer that names no command is refused`` () =
    servingSite (fun client ->
        Assert.Equal(HttpStatusCode.BadRequest, fst (post client $"{SiteServer.timelinePath}/answer" "no number")))
