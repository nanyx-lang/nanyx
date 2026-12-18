/// The HTTP host, `nanyx.http.host`, whose entry is a `Request -> Response` handler: `nanyx run` serves it on the port of the
/// host's `port` setting, answering each request with a fresh instance of the program (#1786, see
/// docs/src/content/deep-dives/hosts.md).
module TranspilerWasmTests.Features.Hosts.HttpHost

open System
open System.IO
open System.Net
open System.Net.Http
open System.Net.Sockets
open System.Threading
open System.Threading.Tasks
open Xunit
open Nanyx.Runtime.Debugging
open TranspilerWasmTestHelpers

/// The program of the HTTP server walkthrough page, its ```nanyx block that is the module `main`: a fragment there, since
/// it is one file of a package, which is run here, under the HTTP host.
let private walkthroughProgram () =
    let page = Path.Combine(docsContentDirectory, "walkthroughs", "http-server.md")
    docExamplesOf page |> Map.values |> Seq.map _.Code |> Seq.find _.StartsWith("module main\n")

/// The status and body of the answer to GET `path`.
let private get (client: HttpClient) (path: string) =
    let response = client.GetAsync(path: string).GetAwaiter().GetResult()
    int response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

[<Fact>]
let ``nanyx run serves the HTTP server walkthrough's program`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port (walkthroughProgram ())
    let outcome =
        serving directory.Path port (fun client ->
            Assert.Equal((200, "Welcome to Nanyx!"), get client "/")
            Assert.Equal((200, "Hello, Ada!"), get client "/hello/Ada")
            Assert.Equal((200, "Hello, Grace!"), get client "/hello/Grace?greeting=hi")
            Assert.Equal((404, "Not Found"), get client "/goodbye"))
    Assert.Equal(0, outcome.ExitCode)
    Assert.Contains($"Serving http://localhost:{port}/ (Ctrl+C to stop)", outcome.StandardError)

[<Fact>]
let ``A handler that traps answers its request with a 500, and the next request is answered`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port """module main

@entry
def main: Request -> Response = { request ->
  match Request.path(request)
    | "/divide" -> Response.text(200, "{10 // array.length(request.body)}")
    | path -> Response.text(200, "{request.method} {path} {Request.bodyText(request) ?? ""}")
}
"""
    let outcome =
        serving directory.Path port (fun client ->
            Assert.Equal((500, "Internal Server Error"), get client "/divide")
            let posted = client.PostAsync("/echo", new StringContent("hello")).GetAwaiter().GetResult()
            Assert.Equal(HttpStatusCode.OK, posted.StatusCode)
            Assert.Equal("#post /echo hello", posted.Content.ReadAsStringAsync().GetAwaiter().GetResult())
            Assert.Equal((200, "#get /after "), get client "/after"))
    Assert.Equal(0, outcome.ExitCode)
    Assert.Contains("error: the program stopped while answering GET /divide", outcome.StandardError)

[<Fact>]
let ``A body of any bytes goes through the HTTP host unchanged, and one that isn't UTF-8 isn't text`` () =
    // A body is bytes, not text (#2761): every byte value, and bytes that aren't UTF-8, come back as they were sent.
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port """module main

@entry
def main: Request -> Response = { request ->
  match Request.path(request)
    | "/text" -> Response.text(200, "{Request.bodyText(request)}")
    | _ -> Response(status = 200, headers = [("content-type", "application/octet-stream")], body = request.body)
}
"""
    let post (client: HttpClient) (path: string) (bytes: byte array) =
        let response = client.PostAsync(path, new ByteArrayContent(bytes)).GetAwaiter().GetResult()
        Assert.Equal(HttpStatusCode.OK, response.StatusCode)
        response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
    let everyByte = [| for b in 0..255 -> byte b |]
    let notUtf8 = [| 0x61uy; 0xC3uy; 0x28uy; 0xFFuy |]
    let outcome =
        serving directory.Path port (fun client ->
            Assert.Equal<byte array>(everyByte, post client "/echo" everyByte)
            Assert.Equal<byte array>(notUtf8, post client "/echo" notUtf8)
            Assert.Equal("#invalidUtf8", Text.Encoding.UTF8.GetString(post client "/text" notUtf8))
            Assert.Equal("#some(é)", Text.Encoding.UTF8.GetString(post client "/text" (Text.Encoding.UTF8.GetBytes "é"))))
    Assert.Equal(0, outcome.ExitCode)

[<Fact>]
let ``Debugging a served program serves it, its address in the program's terminal, until the session ends`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port """module main

@entry
def main: Request -> Response = { request -> Response.text(200, "ok") }
"""
    let portFile = Path.Combine(directory.Path, "debug.port")
    // As the editor starts it: a process of its own, with the program last, which the session connects to.
    let host = Environment.GetEnvironmentVariable "DOTNET_HOST_PATH" |> Option.ofObj |> Option.defaultValue "dotnet"
    let start = Diagnostics.ProcessStartInfo(host, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory.Path)
    for argument in [ Path.Combine(AppContext.BaseDirectory, "nanyx.dll"); "run"; "--debug"; "--dap-port"; "0"; "--dap-port-file"; portFile; Path.Combine(directory.Path, "src", "main.nyx") ] do
        start.ArgumentList.Add argument
    use program = startChild start
    let errors = Text.StringBuilder()
    program.ErrorDataReceived.Add(fun line -> if not (isNull line.Data) then lock errors (fun () -> errors.AppendLine line.Data |> ignore))
    program.BeginErrorReadLine()
    use session = connectToDebugger program portFile 120.0
    let stream = session.GetStream()
    let request (sequence: int) (command: string) =
        Dap.write stream (Dap.object [ "seq", Dap.number sequence; "type", Dap.string "request"; "command", Dap.string command; "arguments", Dap.object [] ])
    request 1 "initialize"
    request 2 "launch"
    request 3 "configurationDone"
    use client = new HttpClient(BaseAddress = Uri $"http://localhost:{port}", Timeout = TimeSpan.FromSeconds 60.0)
    let rec answered (tries: int) =
        try get client "/"
        with :? HttpRequestException when tries > 0 ->
            Thread.Sleep 200
            answered (tries - 1)
    Assert.Equal((200, "ok"), answered 300)
    // Ending the session stops serving, and the process with it.
    request 4 "disconnect"
    Assert.True(program.WaitForExit 30_000, "nanyx kept serving after the session ended")
    Assert.Equal(0, program.ExitCode)
    Assert.Contains($"Serving http://localhost:{port}/ under the debugger", lock errors (fun () -> errors.ToString()))

[<Fact>]
let ``A handler that crashes answers with a 500, and the server's log says where it crashed and why`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port """module main

@entry
def main: Request -> Response = { request ->
  if Request.path(request) == "/crash" then crash("no such page") else Response.text(200, "ok")
}
"""
    let outcome = serving directory.Path port (fun client -> Assert.Equal((500, "Internal Server Error"), get client "/crash"))
    Assert.Equal(0, outcome.ExitCode)
    Assert.Contains("it crashed at src/main.nyx:5:45: no such page", outcome.StandardError.ReplaceLineEndings "\n")

[<Fact>]
let ``What a handler's dbg prints goes to the server's log with its request, not into the response (#2058)`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port """module main

@entry
def main: Request -> Response = { request ->
  def path = dbg(Request.path(request))
  Response.text(200, "at {path}")
}
"""
    let outcome = serving directory.Path port (fun client -> Assert.Equal((200, "at /seen"), get client "/seen"))
    Assert.Contains("dbg (GET /seen): [src/main.nyx:5] \"/seen\"\n", outcome.StandardError)
    Assert.DoesNotContain("dbg", outcome.StandardOutput)

[<Fact>]
let ``A handler's own Clock is its own, beside the host's (#3415)`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port """module main

context Clock = (today: () -> int)

def day: [Clock] () -> int = { _ -> today() }

@entry
def main: Request -> Response = { _ ->
  use Clock(today = { 3 })
  Response.text(200, "day {day()}")
}
"""
    let outcome = serving directory.Path port (fun client -> Assert.Equal((200, "day 3"), get client "/"))
    Assert.Equal(0, outcome.ExitCode)

[<Fact>]
let ``A handler reads the time through the host's Clock`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port """module main

@entry
def main: [Clock] Request -> Response = { _ ->
  def start = ticks()
  Response.text(200, "{now() \since(Instant.epoch) // 1ms} {ticks() >= start}")
}
"""
    let before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
    let outcome =
        serving directory.Path port (fun client ->
            let status, body = get client "/time"
            let after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            Assert.Equal(200, status)
            match body.Split ' ' with
            | [| time; rising |] ->
                Assert.InRange(Int64.Parse time, before - 1000L, after + 1000L)
                Assert.Equal("true", rising)
            | _ -> Assert.Fail $"Unexpected body: {body}")
    Assert.Equal(0, outcome.ExitCode)

[<Fact>]
let ``A handler makes requests of its own, through Http`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port $"""module main

import nanyx.http/client as client

@entry
def main: [Async, Http] Request -> Response = {{ request ->
  match Request.path(request)
    | "/proxy" ->
      match client.get("http://localhost:{port}/inner")
        | #some(inner) -> Response.text(200, "proxied: {{Response.bodyText(inner) ?? ""}}")
        | _ -> Response.text(502, "Bad Gateway")
    | _ -> Response.text(200, "inner")
}}
"""
    serving directory.Path port (fun client -> Assert.Equal((200, "proxied: inner"), get client "/proxy")) |> ignore

[<Fact>]
let ``The HTTP host provides no Console`` () =
    use directory = new TempDirectory()
    writeHttpHostPackage directory.Path (freePort ()) """module main

@entry
def main: Request -> Response = { request ->
  println("hi")
  Response.text(200, "")
}
"""
    let outcome = nanyxIn directory.Path [ "check" ]
    Assert.Equal(1, outcome.ExitCode)
    assertDiagnostic "NYX0102" "Unknown function 'println'" "" "'println' is not in scope" (outcome.StandardOutput + outcome.StandardError)

[<Theory>]
[<InlineData("(colour = \"red\")", "NYX0021", "The host 'nanyx.http.host' takes no setting 'colour': it takes port")>]
[<InlineData("(port = \"3000\")", "NYX0023", "The host's setting 'port' is 3000 by default, so it can't be the string \"3000\"")>]
let ``A setting the host doesn't take, or of another kind, is an error at the setting`` (settings: string) (code: string) (message: string) =
    use directory = new TempDirectory()
    let manifest =
        $"""(
  package = (name = "server", version = "0.1.0", sources = ["src/**/*.nyx"])
  host = (package = "nanyx.http.host", from = #version("{NyxCompiler.Toolchain.version}"), settings = {settings})
)
"""
    Directory.CreateDirectory(Path.Combine(directory.Path, "src")) |> ignore
    File.WriteAllText(Path.Combine(directory.Path, "server.nyxp"), manifest)
    File.WriteAllText(Path.Combine(directory.Path, "src", "main.nyx"), walkthroughProgram ())
    let outcome = nanyxIn directory.Path [ "check" ]
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains($"error {code}: {message}", outcome.StandardError)

[<Fact>]
let ``A request is answered while another's handler waits on a request of its own`` () =
    use slow = new HttpListener()
    let slowPort = freePort ()
    slow.Prefixes.Add $"http://localhost:{slowPort}/"
    slow.Start()
    // The slow server holds its answer until the quick request has been answered, so the order of the answers is
    // what the test checks, not how long either took.
    use received = new ManualResetEventSlim()
    use release = new ManualResetEventSlim()
    // On a thread of its own, as `serving` runs the server, since it holds it until the test releases it.
    let answeringSlowly =
        Task.Factory.StartNew((fun () ->
            try
                let context = slow.GetContext()
                received.Set()
                release.Wait()
                let bytes = Text.Encoding.UTF8.GetBytes "late"
                context.Response.OutputStream.Write(bytes, 0, bytes.Length)
                context.Response.Close()
            with _ -> ()), TaskCreationOptions.LongRunning)
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port $"""module main

import nanyx.http/client as client

@entry
def main = {{ request: Request ->
  match Request.path(request)
    | "/wait" ->
      match client.get("http://localhost:{slowPort}/")
        | #some(answer) -> Response.text(200, Response.bodyText(answer) ?? "")
        | _ -> Response.text(502, "Bad Gateway")
    | _ -> Response.text(200, "quick")
}}
"""
    serving directory.Path port (fun client ->
        try
            let waiting = client.GetStringAsync "/wait"
            Assert.True(received.Wait(TimeSpan.FromSeconds 30.0), "The handler of /wait never made its request")
            Assert.Equal((200, "quick"), get client "/quick")
            Assert.False(waiting.IsCompleted)
            release.Set()
            Assert.Equal("late", waiting.GetAwaiter().GetResult())
        finally
            release.Set())
    |> ignore
    slow.Stop()
    answeringSlowly.Wait()

/// A handler that keeps a count, and what is put, in the host's `KeyValue`: POST `/count` counts, PUT `/<key>` keeps
/// the body under the key, DELETE `/<key>` removes it, GET `/keys` lists the keys, and GET `/<key>` gives the value.
let private keeping = """module main

@entry
def main: [KeyValue] Request -> Response = { request ->
  def key = string.removePrefix(Request.path(request), "/")

  match (request.method, key)
    | (#post, "count") ->
      def n =
        match get("count")
          | #some(text) ->
            match int.fromString(text)
              | #some(n) -> n
              | #invalidInt -> 0
          | #notFound -> 0

      set("count", "{n + 1}")
      Response.text(200, "{n + 1}")
    | (#put, _) ->
      set(key, Request.bodyText(request) ?? "")
      Response.text(200, "kept")
    | (#delete, _) ->
      delete(key)
      Response.text(200, "deleted")
    | (#get, "keys") -> Response.text(200, string.join(keys(), ","))
    | _ ->
      match get(key)
        | #some(value) -> Response.text(200, value)
        | #notFound -> Response.text(404, "Not Found")
}
"""

/// The status and body of the answer to a request of `method` for `path`, with `body`.
let private send (client: HttpClient) (method: string) (path: string) (body: string) =
    use request = new HttpRequestMessage(HttpMethod method, path, Content = new StringContent(body))
    let response = client.SendAsync(request).GetAwaiter().GetResult()
    int response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

[<Fact>]
let ``A handler keeps state from one request to the next, and across a restart, in the host's KeyValue (#3399)`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port keeping
    let first =
        servingWith [] [ "--no-traces" ] directory.Path port (fun client ->
            Assert.Equal((200, "1"), send client "POST" "/count" "")
            Assert.Equal((200, "2"), send client "POST" "/count" "")
            Assert.Equal((200, "kept"), send client "PUT" "/greeting" "héllo, wörld ☕")
            Assert.Equal((200, "kept"), send client "PUT" "/gone" "soon")
            Assert.Equal((200, "deleted"), send client "DELETE" "/gone" "")
            Assert.Equal((404, "Not Found"), get client "/gone"))
    Assert.Equal(0, first.ExitCode)
    let store = Nanyx.Runtime.KeyValueImport.directoryIn directory.Path
    Assert.True(File.Exists(Path.Combine(store, "store.json")))
    Assert.Equal("*", File.ReadAllLines(Path.Combine(store, ".gitignore")) |> Array.last)
    let second =
        servingWith [] [ "--no-traces" ] directory.Path port (fun client ->
            Assert.Equal((200, "héllo, wörld ☕"), get client "/greeting")
            Assert.Equal((200, "count,greeting"), get client "/keys")
            Assert.Equal((200, "3"), send client "POST" "/count" ""))
    Assert.Equal(0, second.ExitCode)

[<Fact>]
let ``A request's trace holds what its handler read from the store, and what it wrote`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port keeping
    servingWith [] [] directory.Path port (fun client ->
        Assert.Equal((200, "kept"), send client "PUT" "/name" "Ada")
        Assert.Equal((200, "Ada"), get client "/name"))
    |> ignore
    let traces = Nanyx.Runtime.Recording.TraceStore.list directory.Path None
    let callsOf (start: Nanyx.Runtime.Recording.TraceStart) =
        let traced = traces |> List.find (fun trace -> trace.Header.Start = start)
        match Nanyx.Runtime.Recording.TraceFile.read (File.ReadAllBytes traced.Path) with
        | Ok trace ->
            let names = trace.Entries |> List.choose (function Nanyx.Runtime.Recording.ImportName(id, moduleName, name) -> Some(id, $"{moduleName}.{name}") | _ -> None) |> Map.ofList
            trace.Entries |> List.choose (function Nanyx.Runtime.Recording.CallMade call -> Some(names.[call.Import], call) | _ -> None)
        | Error error -> failwith $"%A{error}"
    let text (bytes: byte array) = Text.Encoding.UTF8.GetString bytes
    let put = callsOf (Nanyx.Runtime.Recording.Request("PUT", "/name"))
    let set = put |> List.find (fst >> (=) "nanyx:keyvalue.set") |> snd
    Assert.Equal<string list>([ "name"; "Ada" ], set.Inputs |> List.map text)
    let got = callsOf (Nanyx.Runtime.Recording.Request("GET", "/name"))
    Assert.Equal<string list>([ "nanyx:keyvalue.get"; "nanyx:keyvalue.receive" ], got |> List.map fst |> List.filter _.StartsWith("nanyx:keyvalue"))
    let received = got |> List.find (fst >> (=) "nanyx:keyvalue.receive") |> snd
    Assert.Equal<string list>([ "Ada" ], received.Outputs |> List.map (snd >> text))

/// A handler that reads the clock, and answers with the path and whether the clock goes forward.
let private greeting = """module main

@entry
def main: [Clock] Request -> Response = { request ->
  def start = ticks()
  Response.text(200, "{Request.path(request)} {ticks() >= start}")
}
"""

[<Fact>]
let ``nanyx run keeps a trace of each request, under the program's entry, saying so once`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port greeting
    let outcome =
        servingWith [] [] directory.Path port (fun client ->
            Assert.Equal((200, "/a true"), get client "/a")
            Assert.Equal((200, "/b true"), get client "/b"))
    Assert.Equal(0, outcome.ExitCode)
    Assert.Equal(1, outcome.StandardError.Split("Keeping a trace of each request").Length - 1)
    Assert.Contains("the requests are kept in full", outcome.StandardError)
    let traces = Nanyx.Runtime.Recording.TraceStore.list directory.Path None
    // The server's first request, to see that it answers, is traced too.
    let paths = traces |> List.map (fun trace -> trace.Header.Start) |> List.choose (function Nanyx.Runtime.Recording.Request(method, path) -> Some(method, path) | _ -> None)
    Assert.Contains(("GET", "/a"), paths)
    Assert.Contains(("GET", "/b"), paths)
    Assert.All(traces, fun trace -> Assert.Equal({ Nanyx.Runtime.Recording.Module = "main"; Nanyx.Runtime.Recording.Name = "main" }, trace.Header.Function))
    let traced = traces |> List.find (fun trace -> trace.Header.Start = Nanyx.Runtime.Recording.Request("GET", "/a"))
    match Nanyx.Runtime.Recording.TraceFile.read (File.ReadAllBytes traced.Path) with
    | Ok trace ->
        let names = trace.Entries |> List.choose (function Nanyx.Runtime.Recording.ImportName(_, moduleName, name) -> Some $"{moduleName}.{name}" | _ -> None)
        Assert.Contains("nanyx:serve.request", names)
        Assert.Contains("nanyx:serve.respond", names)
        Assert.Contains("wasi_snapshot_preview1.clock_time_get", names)
    | Error error -> Assert.Fail $"%A{error}"

[<Fact>]
let ``nanyx run of one file of a package keeps its traces under the package's root, not beside the file (#3397)`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port greeting
    let outcome = servingWith [] [ Path.Combine("src", "main.nyx") ] directory.Path port (fun client -> get client "/a" |> ignore)
    Assert.Equal(0, outcome.ExitCode)
    let traces = Nanyx.Runtime.Recording.TraceStore.list directory.Path None
    Assert.Contains(Nanyx.Runtime.Recording.Request("GET", "/a"), traces |> List.map _.Header.Start)
    Assert.False(Directory.Exists(Nanyx.Runtime.Recording.TraceStore.directoryIn (Path.Combine(directory.Path, "src"))))

[<Fact>]
let ``nanyx run keeps no traces of requests with --no-traces, or when the CI variable is true`` () =
    use directory = new TempDirectory()
    writeHttpHostPackage directory.Path (freePort ()) greeting
    for variables, options in [ [], [ "--no-traces" ]; [ "CI", "true" ], [] ] do
        let port = freePort ()
        writeHttpHostPackage directory.Path port greeting
        let outcome = servingWith variables options directory.Path port (fun client -> get client "/a" |> ignore)
        Assert.Equal(0, outcome.ExitCode)
        Assert.DoesNotContain("Keeping a trace", outcome.StandardError)
    Assert.False(Directory.Exists(Nanyx.Runtime.Recording.TraceStore.directoryIn directory.Path))

[<Fact>]
let ``A program nanyx build writes never traces: its start isn't exported, and the build keeps none`` () =
    use directory = new TempDirectory()
    writeHttpHostPackage directory.Path (freePort ()) greeting
    let built = nanyxIn directory.Path [ "build"; "--core" ]
    Assert.True(built.ExitCode = 0, built.StandardError + built.StandardOutput)
    let wasm = Directory.GetFiles(Path.Combine(directory.Path, "out"), "*.wasm") |> Array.exactlyOne
    use engine = new Wasmtime.Engine()
    use built = Wasmtime.Module.FromBytes(engine, "built", File.ReadAllBytes wasm)
    Assert.DoesNotContain(Transpiler.Wasm.Backend.CheckedExports.start, built.Exports |> Seq.map _.Name)
    Assert.False(Directory.Exists(Nanyx.Runtime.Recording.TraceStore.directoryIn directory.Path))

/// A handler that answers with `prefix`, the path and the time in milliseconds, with `extra` before it answers.
let private stamped (prefix: string) (extra: string) =
    $"module main\n\n@entry\ndef main: [Clock] Request -> Response = {{ request ->\n  def at = now() \\since(Instant.epoch) // 1ms\n{extra}  Response.text(200, \"{prefix}{{Request.path(request)}} {{at}}\")\n}}\n"

[<Fact>]
let ``A request's trace replays through the handler as it is now, with the request and the time it had`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port (stamped "" "")
    let mutable body = ""
    serving directory.Path port (fun client -> body <- snd (get client "/a")) |> ignore
    let traced =
        Nanyx.Runtime.Recording.TraceStore.list directory.Path None
        |> List.find (fun trace -> trace.Header.Start = Nanyx.Runtime.Recording.Request("GET", "/a"))
    // An edit that changes the answer: the replay answers the recorded request at the recorded time.
    File.WriteAllText(Path.Combine(directory.Path, "src", "main.nyx"), stamped "hello " "")
    let replayed = nanyxIn directory.Path [ "traces"; "replay"; traced.Path ]
    Assert.Equal(0, replayed.ExitCode)
    let output = replayed.StandardOutput.ReplaceLineEndings "\n"
    Assert.Contains("PASS main.`GET /a`", output)
    Assert.Contains("Response 200", output)
    Assert.Contains($"hello {body}", output)
    Assert.Contains("[src/main.nyx:5]", output)
    // An edit that reads the clock again stops there, as a call the trace doesn't have.
    File.WriteAllText(Path.Combine(directory.Path, "src", "main.nyx"), stamped "" "  def again = ticks()\n")
    let diverged = nanyxIn directory.Path [ "traces"; "replay"; traced.Path; "--format"; "json" ]
    Assert.Equal(1, diverged.ExitCode)
    let test =
        diverged.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        |> Array.map (fun line -> Text.Json.JsonDocument.Parse(line).RootElement)
        |> Array.find (fun element -> element.GetProperty("type").GetString() = "test")
    Assert.Equal("diverged", test.GetProperty("failure").GetProperty("kind").GetString())
    let frames = test.GetProperty("failure").GetProperty("stack").EnumerateArray() |> Seq.map (fun frame -> frame.GetProperty("function").GetString()) |> List.ofSeq
    Assert.Contains("main", frames)

[<Fact>]
let ``A request's replay reads the store from its trace, and keeps nothing in it`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    writeHttpHostPackage directory.Path port keeping
    servingWith [] [] directory.Path port (fun client ->
        Assert.Equal((200, "kept"), send client "PUT" "/name" "Ada")
        Assert.Equal((200, "Ada"), get client "/name"))
    |> ignore
    let traces = Nanyx.Runtime.Recording.TraceStore.list directory.Path None
    let traceOf (start: Nanyx.Runtime.Recording.TraceStart) = (traces |> List.find (fun trace -> trace.Header.Start = start)).Path
    // With the store gone, what the handler reads comes from the trace alone.
    let store = Nanyx.Runtime.KeyValueImport.directoryIn directory.Path
    Directory.Delete(store, true)
    File.WriteAllText(Path.Combine(directory.Path, "src", "main.nyx"), keeping.Replace("""| #some(value) -> Response.text(200, value)""", """| #some(value) -> Response.text(200, "hello {value}")"""))
    let got = nanyxIn directory.Path [ "traces"; "replay"; traceOf (Nanyx.Runtime.Recording.Request("GET", "/name")) ]
    Assert.True(got.ExitCode = 0, got.StandardError + got.StandardOutput)
    Assert.Contains("hello Ada", got.StandardOutput)
    // What a replayed request keeps isn't kept.
    let put = nanyxIn directory.Path [ "traces"; "replay"; traceOf (Nanyx.Runtime.Recording.Request("PUT", "/name")) ]
    Assert.True(put.ExitCode = 0, put.StandardError + put.StandardOutput)
    Assert.Contains("Response 200", put.StandardOutput)
    Assert.False(Directory.Exists store)
