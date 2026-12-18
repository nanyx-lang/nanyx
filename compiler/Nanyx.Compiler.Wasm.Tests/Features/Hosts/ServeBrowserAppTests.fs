/// `nanyx run` for a package under the browser host (#3683): it builds the program as `nanyx build` does, serves the
/// directory it wrote with the headers that make the page cross-origin isolated, and builds it again when a source file
/// changes, which the page sees at `/__nanyx/reload` and reloads for. And `nanyx new --host nanyx.browser.host`, which
/// starts such a package with a counter.
module TranspilerWasmTests.Features.Hosts.ServeBrowserApp

open System
open System.IO
open System.Net
open System.Net.Http
open Xunit
open NyxCompiler
open Nanyx.Runtime
open TranspilerWasmTestHelpers

let private counter =
    """module main

type Msg = #increment | #decrement

def update: int, Msg -> int = { count, msg ->
  match msg
    | #increment -> count + 1
    | #decrement -> count - 1
}

def view: int -> Html(Msg) = { count ->
  div([]) {
    button([onClick(#decrement)]) { text("-") }
    text("{count}")
    button([onClick(#increment)]) { text("+") }
  }
}

@entry
def main = (init = 0, update = update, view = view)
"""

/// The package `app` in `directory`, under the browser host serving on `port`, with `main` as its one source file.
let private writeApp (directory: string) (port: int) (main: string) =
    Directory.CreateDirectory(Path.Combine(directory, "src")) |> ignore
    File.WriteAllText(
        Path.Combine(directory, "app.nyxp"),
        $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), host = (package = "nanyx.browser.host", from = #version("{Toolchain.version}"), settings = (port = {port})))
"""
    )
    File.WriteAllText(Path.Combine(directory, "src", "main.nyx"), main)

/// What `client` gets for `path`.
let private get (client: HttpClient) (path: string) = client.GetAsync(path: string).GetAwaiter().GetResult()

/// The value of the header `name` of `response`, from its headers or its content's.
let private header (response: HttpResponseMessage) (name: string) =
    match response.Headers.TryGetValues name with
    | true, values -> String.concat ", " values
    | _ ->
        match response.Content.Headers.TryGetValues name with
        | true, values -> String.concat ", " values
        | _ -> ""

/// The number of the build `nanyx run` serves, as the page asks for it.
let private build (client: HttpClient) = (get client SiteServer.reloadPath).Content.ReadAsStringAsync().GetAwaiter().GetResult()

/// Waits until the build `nanyx run` serves is `number`, or fails.
let private waitForBuild (client: HttpClient) (number: string) =
    let deadline = DateTime.UtcNow.AddSeconds 60.0
    while build client <> number do
        if DateTime.UtcNow > deadline then
            failwith $"The build served is still {build client}, not {number}"
        Threading.Thread.Sleep 100

[<Fact>]
let ``nanyx run serves the page, the module and the runner, each cross-origin isolated`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeApp directory.Path port counter
    let outcome =
        serving directory.Path port (fun client ->
            let page = get client "/"
            Assert.Equal(HttpStatusCode.OK, page.StatusCode)
            Assert.Contains("nanyx-page.js", page.Content.ReadAsStringAsync().GetAwaiter().GetResult())
            for path, kind in [ "/", "text/html"; "/app.wasm", "application/wasm"; "/nanyx-page.js", "text/javascript"; "/program.json", "application/json" ] do
                let response = get client path
                Assert.Equal(HttpStatusCode.OK, response.StatusCode)
                Assert.StartsWith(kind, header response "Content-Type")
                Assert.Equal("same-origin", header response "Cross-Origin-Opener-Policy")
                Assert.Equal("require-corp", header response "Cross-Origin-Embedder-Policy")
            Assert.Equal(HttpStatusCode.NotFound, (get client "/missing.js").StatusCode)
            // A HEAD request has the headers and no body, and the server goes on serving after it.
            let head = client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/")).GetAwaiter().GetResult()
            Assert.Equal(HttpStatusCode.OK, head.StatusCode)
            Assert.Equal("require-corp", header head "Cross-Origin-Embedder-Policy")
            Assert.Equal("1", build client))
    Assert.Contains($"Serving http://localhost:{port}/ (Ctrl+C to stop): the page reloads when a source file changes", outcome.StandardError)
    Assert.Equal(0, outcome.ExitCode)

[<Fact>]
let ``A change to a source file builds the program again, for the page to reload, and a build that fails keeps the last`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeApp directory.Path port counter
    let main = Path.Combine(directory.Path, "src", "main.nyx")
    let outcome =
        serving directory.Path port (fun client ->
            let first = (get client "/app.wasm").Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            File.WriteAllText(main, counter.Replace("init = 0", "init = 10"))
            waitForBuild client "2"
            let second = (get client "/app.wasm").Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            Assert.NotEqual<byte array>(first, second)
            // A write to what the build writes is no change to the program.
            File.WriteAllText(Path.Combine(directory.Path, "out", "notes.txt"), "built")
            File.WriteAllText(main, counter.Replace("init = 0", "init = \"ten\" +"))
            let deadline = DateTime.UtcNow.AddSeconds 5.0
            while DateTime.UtcNow < deadline do
                Assert.Equal("2", build client)
                Threading.Thread.Sleep 200
            Assert.Equal<byte array>(second, (get client "/app.wasm").Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()))
    Assert.Contains("Built again: the page reloads.", outcome.StandardError)
    Assert.Contains("The build failed, so the page keeps the last one.", outcome.StandardError)
    Assert.Equal(0, outcome.ExitCode)

/// The shape hashes the module `nanyx run` serves holds, the model's and the message's, as its custom section
/// `nanyx.shapes` holds them: 16 hexadecimal digits each, one to a line.
let private shapes (client: HttpClient) =
    let response = get client "/app.wasm"
    let wasm = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
    let name = Text.Encoding.UTF8.GetBytes "nanyx.shapes"
    let said () =
        let start = Text.Encoding.UTF8.GetString(wasm, 0, min wasm.Length 200)
        let kind = header response "Content-Type"
        $"/app.wasm answered {int response.StatusCode} {kind}, {wasm.Length} bytes, starting: {start}"
    Assert.True(response.StatusCode = HttpStatusCode.OK && (header response "Content-Type").StartsWith "application/wasm", said ())
    match wasm |> Array.windowed name.Length |> Array.tryFindIndex ((=) name) with
    | Some at -> Text.Encoding.UTF8.GetString(wasm, at + name.Length, 33).Split('\n') |> List.ofArray
    | None -> failwith $"The module has no section nanyx.shapes: {said ()}"

[<Fact>]
let ``nanyx run builds for development, with the shape hashes of the model and the message, and hears the page's replays and reloads`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeApp directory.Path port counter
    let main = Path.Combine(directory.Path, "src", "main.nyx")
    let outcome =
        serving directory.Path port (fun client ->
            let first = shapes client
            Assert.All(first, fun hash -> Assert.Matches("^[0-9a-f]{16}$", hash))
            // A case added to the message changes its hash, and not the model's.
            File.WriteAllText(main, counter.Replace("type Msg = #increment | #decrement", "type Msg = #increment | #decrement | #reset").Replace("    | #decrement -> count - 1", "    | #decrement -> count - 1\n    | #reset -> 0"))
            waitForBuild client "2"
            let second = shapes client
            Assert.Equal(first.[0], second.[0])
            Assert.NotEqual<string>(first.[1], second.[1])
            // Asked to replay from the start, it counts the replay, and it prints what the page's reload did.
            let post (path: string) (body: string) = client.PostAsync(path, new StringContent(body)).GetAwaiter().GetResult().Content.ReadAsStringAsync().GetAwaiter().GetResult()
            Assert.Equal("0", (get client SiteServer.replayPath).Content.ReadAsStringAsync().GetAwaiter().GetResult())
            Assert.Equal("1", post SiteServer.replayPath "")
            Assert.Equal("1", (get client SiteServer.replayPath).Content.ReadAsStringAsync().GetAwaiter().GetResult())
            post SiteServer.reloadedPath "Kept the model" |> ignore)
    Assert.Contains("Replaying from the start: the page reloads.", outcome.StandardError)
    Assert.Contains("[reload] Kept the model", outcome.StandardError)
    Assert.Equal(0, outcome.ExitCode)

[<Fact>]
let ``A change to a static file is copied beside the page with no build: a stylesheet restyles it, and another file reloads it (#3775)`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeApp directory.Path port counter
    let file (name: string) = Path.Combine(directory.Path, "static", name)
    Directory.CreateDirectory(Path.Combine(directory.Path, "static")) |> ignore
    File.WriteAllText(file "app.css", "body { color: red; }\n")
    File.WriteAllText(file "logo.svg", "<svg/>\n")
    let text (client: HttpClient) (path: string) = (get client path).Content.ReadAsStringAsync().GetAwaiter().GetResult()
    /// Waits until `client` gets `expected` for `path`, or fails.
    let waitFor (client: HttpClient) (path: string) (expected: string) =
        let deadline = DateTime.UtcNow.AddSeconds 30.0
        while text client path <> expected do
            if DateTime.UtcNow > deadline then
                failwith $"{path} is still '{text client path}', not '{expected}'"
            Threading.Thread.Sleep 100
    let outcome =
        serving directory.Path port (fun client ->
            Assert.Equal("body { color: red; }\n", text client "/app.css")
            Assert.StartsWith("text/css", header (get client "/app.css") "Content-Type")
            // A stylesheet is copied, and the build served stays, so the page restyles in place.
            File.WriteAllText(file "app.css", "body { color: blue; }\n")
            waitFor client "/app.css" "body { color: blue; }\n"
            Assert.Equal("1", build client)
            // Any other static file is copied too, and the page reloads for it.
            File.WriteAllText(file "logo.svg", "<svg width=\"1\"/>\n")
            waitFor client "/logo.svg" "<svg width=\"1\"/>\n"
            waitForBuild client "2")
    Assert.Contains("Copied app.css: the page restyles.", outcome.StandardError)
    Assert.Contains("Copied logo.svg: the page reloads.", outcome.StandardError)
    Assert.DoesNotContain("Built again", outcome.StandardError)
    Assert.Equal(0, outcome.ExitCode)

[<Theory>]
[<InlineData("--check-memory")>]
[<InlineData("--debug")>]
let ``An option that changes how nanyx runs the program is refused for one that runs in a page`` (option: string) =
    use directory = new TempDirectory()
    writeApp directory.Path (freePort ()) counter
    let outcome = nanyxIn directory.Path [ "run"; option ]
    Assert.Equal(
        $"error: {option} changes how nanyx runs a program, and app's runs in a web page under nanyx.browser.host, which nanyx only serves: leave it out.",
        outcome.StandardError.Trim())
    Assert.Equal(2, outcome.ExitCode)

[<Theory>]
[<InlineData("/", "index.html")>]
[<InlineData("/js/page.js", "js/page.js")>]
[<InlineData("/js/", "js/index.html")>]
let ``The server finds a path's file, and a directory's index.html`` (path: string, file: string) =
    use directory = new TempDirectory()
    for name in [ "index.html"; "js/page.js"; "js/index.html" ] do
        directory.Write name ""
    Assert.Equal(Some(Path.GetFullPath(Path.Combine(directory.Path, file))), SiteServer.fileFor directory.Path path)

[<Theory>]
[<InlineData("/../secret.txt")>]
[<InlineData("/%2E%2E/secret.txt")>]
[<InlineData("/missing.html")>]
let ``The server serves nothing outside its directory, nor what isn't there`` (path: string) =
    use directory = new TempDirectory()
    directory.Write "site/index.html" ""
    directory.Write "secret.txt" ""
    Assert.Equal(None, SiteServer.fileFor (Path.Combine(directory.Path, "site")) path)

[<Fact>]
let ``nanyx new --host nanyx.browser.host makes a counter that nanyx run serves`` () =
    use directory = new TempDirectory()
    Assert.Equal(0, (nanyxIn directory.Path [ "new"; "acme.counter"; "--host"; Hosts.browserPackage ]).ExitCode)
    let package = Path.Combine(directory.Path, "counter")
    let manifest = Path.Combine(package, "acme.counter.nyxp")
    Assert.EndsWith(
        """host = (package = "nanyx.browser.host", settings = (port = 3000))
"""
            .ReplaceLineEndings "\n",
        File.ReadAllText manifest)
    Assert.Equal(counter, File.ReadAllText(Path.Combine(package, "src", "main.nyx")))
    let port = freePort ()
    File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("port = 3000", $"port = {port}"))
    let outcome =
        serving package port (fun client ->
            Assert.Equal($"""{{"module":"acme.counter.wasm","settings":{{"port":{port},"title":"","stylesheets":[]}}}}""", (get client "/program.json").Content.ReadAsStringAsync().GetAwaiter().GetResult().Trim())
            Assert.Equal(HttpStatusCode.OK, (get client "/acme.counter.wasm").StatusCode))
    Assert.Equal(0, outcome.ExitCode)

/// A saved timeline of a counter, saved by a build whose types have the shape hashes `shapes`, of two increments.
let private timelineFile (shapes: string list) =
    let hashes = shapes |> List.map (fun hash -> $"\"{hash}\"") |> String.concat ", "
    $$"""{ "format": "nanyx-timeline", "version": 1, "shapes": [{{hashes}}], "saved": "(dropped=false,messages=[(message=#value(#increment),raw=\"[]\"),(message=#value(#increment),raw=\"[]\")])" }"""

[<Fact>]
let ``nanyx run --replay opens a saved timeline that fits the build, which the page asks for`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeApp directory.Path port counter
    // The shapes of the app's types, as a development build writes them.
    let mutable built = []
    serving directory.Path port (fun client -> built <- shapes client) |> ignore
    // Nothing is opened without --replay.
    serving directory.Path port (fun client -> Assert.Equal("", (get client SiteServer.openedPath).Content.ReadAsStringAsync().GetAwaiter().GetResult())) |> ignore
    let file = timelineFile built
    File.WriteAllText(Path.Combine(directory.Path, "counter.nyxtimeline"), file)
    let outcome =
        servingWith [] [ "--replay"; "counter.nyxtimeline" ] directory.Path port (fun client ->
            let opened = get client SiteServer.openedPath
            Assert.StartsWith("application/json", header opened "Content-Type")
            Assert.Equal(file, opened.Content.ReadAsStringAsync().GetAwaiter().GetResult()))
    Assert.Contains("open it to see the timeline, paused at its last step", outcome.StandardError)
    Assert.Equal(0, outcome.ExitCode)

[<Fact>]
let ``A timeline another build's types saved is refused, and opened with --live`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeApp directory.Path port counter
    let file = timelineFile [ "0000000000000000"; "0000000000000000" ]
    File.WriteAllText(Path.Combine(directory.Path, "other.nyxtimeline"), file)
    let refused = nanyxIn directory.Path [ "run"; "--replay"; "other.nyxtimeline" ]
    Assert.Equal(1, refused.ExitCode)
    Assert.Contains("error NYX0320: Recording of another program", refused.StandardError)
    Assert.Contains("give --live to read them as this build's types are", refused.StandardError)
    let live =
        servingWith [] [ "--replay"; "other.nyxtimeline"; "--live" ] directory.Path port (fun client ->
            Assert.Equal(file, (get client SiteServer.openedPath).Content.ReadAsStringAsync().GetAwaiter().GetResult()))
    Assert.Equal(0, live.ExitCode)

[<Fact>]
let ``A file that isn't a saved timeline, or isn't there, isn't opened`` () =
    use directory = new TempDirectory()
    writeApp directory.Path (freePort ()) counter
    File.WriteAllText(Path.Combine(directory.Path, "notes.txt"), "not a timeline")
    let notOne = nanyxIn directory.Path [ "run"; "--replay"; "notes.txt" ]
    Assert.Equal(1, notOne.ExitCode)
    Assert.Contains("error NYX0322: Unreadable recording", notOne.StandardError)
    Assert.Contains("notes.txt can't be opened: it isn't a saved timeline of a browser app", notOne.StandardError)
    let missing = nanyxIn directory.Path [ "run"; "--replay"; "missing.nyxtimeline" ]
    Assert.Contains("there is no timeline at missing.nyxtimeline", missing.StandardError)