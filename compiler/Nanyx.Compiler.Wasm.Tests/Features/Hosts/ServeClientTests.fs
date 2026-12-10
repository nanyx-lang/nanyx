/// The HTTP host's `client` setting (#3769): a server serves a browser app's page beside its routes, from one origin.
/// `nanyx build` of the server builds the client into its `out/client`, and `nanyx run` serves that at `/`, with the
/// headers that make the page cross-origin isolated, wherever no route of the server's matches.
module TranspilerWasmTests.Features.Hosts.ServeClient

open System
open System.IO
open System.Net
open System.Net.Http
open Xunit
open NyxCompiler
open Nanyx.Runtime
open TranspilerWasmTestHelpers

/// A workspace in `directory` of three packages: `shared`, a library; `server`, under the HTTP host on `port`, which
/// answers `/api/hello` with `shared`'s greeting, and whose host's `client` names `client` (`clientSetting`); and
/// `client`, under the browser host, which shows the greeting too. Both depend on `shared` by its path.
let private writeWorkspace (directory: string) (port: int) (clientSetting: string) =
    let write (relative: string) (text: string) =
        let path = Path.Combine(directory, relative)
        Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
        File.WriteAllText(path, text)
    let version = Toolchain.version
    write "shared/shared.nyxp" """package = (name = "shared", version = "0.1.0", sources = ["src/**/*.nyx"])
"""
    write "shared/src/greetings.nyx" """export module greetings

export def hello: string -> string = { name -> "Hello, {name}" }
"""
    write
        "server/server.nyxp"
        $"""package = (name = "server", version = "0.1.0", sources = ["src/**/*.nyx"])
host = (package = "nanyx.http.host", from = #version("{version}"), settings = (port = {port}, client = "{clientSetting}"))
dependencies = [(package = "shared", from = #path("../shared"))]
"""
    write "server/src/main.nyx" """module main

import shared/greetings as greetings

@entry
def main: Request -> Response = { request ->
  match Request.segments(request)
    | ["api", "hello"] -> Response.text(200, greetings.hello("server"))
    | _ -> Response.text(404, "There is nothing at {Request.path(request)}")
}
"""
    write
        "client/client.nyxp"
        $"""package = (name = "client", version = "0.1.0", sources = ["src/**/*.nyx"])
host = (package = "nanyx.browser.host", from = #version("{version}"))
dependencies = [(package = "shared", from = #path("../shared"))]
"""
    write "client/src/main.nyx" """module main

import shared/greetings as greetings

def update: int, () -> int = { count, _ -> count + 1 }

def view: int -> Html(()) = { _ -> div([]) { text(greetings.hello("page")) } }

@entry
def main = (init = 0, update = update, view = view)
"""

/// The value of the header `name` of `response`, from its headers or its content's.
let private header (response: HttpResponseMessage) (name: string) =
    match response.Headers.TryGetValues name with
    | true, values -> String.concat ", " values
    | _ ->
        match response.Content.Headers.TryGetValues name with
        | true, values -> String.concat ", " values
        | _ -> ""

/// What `client` gets for `path`, and its body.
let private get (client: HttpClient) (path: string) =
    let response = client.GetAsync(path: string).GetAwaiter().GetResult()
    response, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

[<Fact>]
let ``nanyx build of a server builds its client into out/client`` () =
    use directory = new TempDirectory()
    writeWorkspace directory.Path (freePort ()) "../client"
    let outcome = nanyxIn (Path.Combine(directory.Path, "server")) [ "build" ]
    Assert.True((outcome.ExitCode = 0), $"nanyx build failed:\n{outcome.StandardOutput}\n{outcome.StandardError}")
    let out = Path.Combine(directory.Path, "server", "out")
    Assert.True(File.Exists(Path.Combine(out, "server.wasm")))
    for file in [ "client.wasm"; "index.html"; "nanyx-page.js"; "nanyx-worker.js"; "program.json" ] do
        Assert.True(File.Exists(Path.Combine(out, "client", file)), $"out/client/{file} wasn't written")

[<Fact>]
let ``nanyx run of a server serves its client's page at / beside its routes, cross-origin isolated`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeWorkspace directory.Path port "../client"
    let mutable answered = 0
    let outcome =
        serving (Path.Combine(directory.Path, "server")) port (fun client ->
            // The server's route, which uses `shared`, as the client does.
            let hello, text = get client "/api/hello"
            Assert.Equal((HttpStatusCode.OK, "Hello, server"), (hello.StatusCode, text))
            answered <- answered + 1
            // Where no route matches, the client's files, each with the headers the page needs.
            for path, kind in [ "/", "text/html"; "/client.wasm", "application/wasm"; "/nanyx-page.js", "text/javascript"; "/program.json", "application/json" ] do
                let response, _ = get client path
                Assert.Equal(HttpStatusCode.OK, response.StatusCode)
                Assert.StartsWith(kind, header response "Content-Type")
                Assert.Equal("same-origin", header response "Cross-Origin-Opener-Policy")
                Assert.Equal("require-corp", header response "Cross-Origin-Embedder-Policy")
                answered <- answered + 1
            // The number of the client's build, which the page reloads when it changes.
            let reload, build = get client SiteServer.reloadPath
            Assert.Equal(HttpStatusCode.OK, reload.StatusCode)
            Assert.True(fst (Int32.TryParse build), build)
            answered <- answered + 1
            // A path that names neither a route nor a file is the server's own 404.
            let missing, why = get client "/elsewhere"
            Assert.Equal((HttpStatusCode.NotFound, "There is nothing at /elsewhere"), (missing.StatusCode, why))
            answered <- answered + 1)
    Assert.Equal(7, answered)
    Assert.Contains($"Serving http://localhost:{port}/, with the client's page (Ctrl+C to stop)", outcome.StandardError)
    Assert.Equal(0, outcome.ExitCode)

[<Fact>]
let ``A change to the client builds it again while the server serves, for the page to reload`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeWorkspace directory.Path port "../client"
    let main = Path.Combine(directory.Path, "client", "src", "main.nyx")
    let outcome =
        serving (Path.Combine(directory.Path, "server")) port (fun client ->
            let build () = snd (get client SiteServer.reloadPath)
            let first = build ()
            File.WriteAllText(main, File.ReadAllText(main).Replace("greetings.hello(\"page\")", "greetings.hello(\"reader\")"))
            // The build is waited for, not timed: the limit is there only so that one that never comes fails the test.
            let deadline = DateTime.UtcNow.AddSeconds 60.0
            while build () = first do
                Assert.True(DateTime.UtcNow < deadline, "The client wasn't built again")
                Threading.Thread.Sleep 100
            Assert.Equal(HttpStatusCode.OK, (fst (get client "/")).StatusCode))
    Assert.Contains("Built the client again: the page reloads.", outcome.StandardError)
[<Fact>]
let ``A served client's build number counts only its own builds, not another client's in the process`` () =
    // It counted every client built in the process, so another test's `nanyx build` of a server with a client told this
    // page to reload, and the test above took it for the rebuild it waits for (#3578).
    use directory = new TempDirectory()
    use other = new TempDirectory()
    let port = freePort ()
    writeWorkspace directory.Path port "../client"
    writeWorkspace other.Path (freePort ()) "../client"
    let mutable builds = []
    serving (Path.Combine(directory.Path, "server")) port (fun client ->
        let build () = snd (get client SiteServer.reloadPath)
        let first = build ()
        Assert.Equal(0, (nanyxIn (Path.Combine(other.Path, "server")) [ "build" ]).ExitCode)
        builds <- [ first; build () ])
    |> ignore
    Assert.Equal<string list>([ "1"; "1" ], builds)

[<Fact>]
let ``A client that isn't a browser app is an error that says so`` () =
    use directory = new TempDirectory()
    writeWorkspace directory.Path (freePort ()) "../shared"
    let outcome = nanyxIn (Path.Combine(directory.Path, "server")) [ "build" ]
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains("error: server's host's `client` names", outcome.StandardError)
    Assert.Contains("which isn't a browser app", outcome.StandardError)
