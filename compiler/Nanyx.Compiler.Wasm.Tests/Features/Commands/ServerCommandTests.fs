module TranspilerWasmTests.Features.Commands.Server

open System
open System.Collections.Generic
open System.IO
open System.Net.Sockets
open System.Text
open Xunit
open TranspilerWasmTestHelpers

/// What the compile server sent back for a command: its exit code and what it wrote to stdout and stderr.
type private Served = { ExitCode: int; Output: string; Error: string }

/// Sends `request` to the server listening in `socketDirectory`, and reads what comes back.
let private send (socketDirectory: string) (request: ServerRequest) : Served =
    use socket =
        match ServerSocket.Connect socketDirectory |> Option.ofObj with
        | Some socket -> socket
        | None -> failwith $"No compile server listens in {socketDirectory}"
    use stream = new NetworkStream(socket, false)
    request.Write stream
    use output = new StringWriter()
    use error = new StringWriter()
    let mutable exitCode = 0
    Assert.True(ServerClient.Copy(stream, output, error, &exitCode), "The server closed the connection before it began")
    { ExitCode = exitCode; Output = output.ToString(); Error = error.ToString() }

/// What the compile server sent back for a `run`: what it wrote, the programs it gave the client to run, each with its
/// arguments, and whether it left the command to the client.
type private ServedRun = { Served: Served; Programs: (string list * byte array) list; Declined: bool }

/// `send`, for a `run`: a program the server gives back is kept, not run, and the command's exit code is the server's.
let private sendRun (socketDirectory: string) (request: ServerRequest) : ServedRun =
    use socket = ServerSocket.Connect socketDirectory
    use stream = new NetworkStream(socket, false)
    request.Write stream
    use output = new StringWriter()
    use error = new StringWriter()
    let programs = List<string list * byte array>()
    let mutable declined = false
    let mutable exitCode = 0
    let program = Func<string array, string array, byte array, int>(fun arguments _ wasm -> programs.Add(List.ofArray arguments, wasm); 0)
    let ended = ServerClient.Copy(stream, output, error, &exitCode, program, Action(fun () -> declined <- true))
    Assert.Equal(not declined, ended)
    { Served = { ExitCode = exitCode; Output = output.ToString(); Error = error.ToString() }; Programs = List.ofSeq programs; Declined = declined }

/// A request to run `nanyx <arguments>` in `directory`, with this process's environment and no terminal.
let private run (directory: string) (arguments: string list) =
    let variables = Dictionary<string, string>()
    for entry in Environment.GetEnvironmentVariables() |> Seq.cast<Collections.DictionaryEntry> do
        variables[string entry.Key] <- string entry.Value
    ServerRequest(ServerRequestKind.Run, Array.ofList arguments, directory, variables, null, null, UTF8Encoding(false))

let private stop = ServerRequest(ServerRequestKind.Stop, [||], "", Dictionary<string, string>(), null, null, UTF8Encoding(false))

/// Starts a compile server whose socket goes under `runtime`, and waits for it to listen.
let private startServer (runtime: string) =
    let start = dotnetNanyx AppContext.BaseDirectory
    start.ArgumentList.Add "server"
    start.ArgumentList.Add "start"
    start.RedirectStandardInput <- true
    start.RedirectStandardOutput <- true
    start.RedirectStandardError <- true
    start.Environment["XDG_RUNTIME_DIR"] <- runtime
    let server = startChild start
    let socketDirectory = Path.Combine(runtime, "nanyx")
    let deadline = DateTime.UtcNow.AddSeconds 60.0
    while not (File.Exists(ServerSocket.SocketPath socketDirectory)) && DateTime.UtcNow < deadline && not server.HasExited do
        Threading.Thread.Sleep 50
    server

[<Fact>]
let ``Server - runs commands in the client's directory, gives their exit codes, and stops when asked`` () =
    // Where the socket goes is read from XDG_RUNTIME_DIR on Linux and macOS; Windows has no variable for it.
    if not (OperatingSystem.IsWindows()) then
        use runtime = new TempDirectory()
        use project = new TempDirectory()
        project.Write "good.nyx" "def main = { -> println(\"hi\") }\n"
        project.Write "bad.nyx" "def main() =\n  1\n"
        project.Write "hello.nyx" "@entry\ndef main = {\n  println(\"hi\")\n}\n"
        project.Write "served.nyx" "::host nanyx.http.host\n\n@entry\ndef main: Request -> Response = { request -> Response.text(200, \"hi\") }\n"
        use server = startServer runtime.Path
        let socketDirectory = Path.Combine(runtime.Path, "nanyx")
        let bad = send socketDirectory (run project.Path [ "check"; "bad.nyx" ])
        Assert.Equal(1, bad.ExitCode)
        Assert.Contains("error NYX0001: Syntax error\n  --> bad.nyx:1:5", bad.Output.ReplaceLineEndings "\n")
        let good = send socketDirectory (run project.Path [ "check"; "good.nyx" ])
        Assert.Equal(0, good.ExitCode)
        // A run is built there and its program given back, to run here: the server runs none of it.
        let ran = sendRun socketDirectory (run project.Path [ "run"; "hello.nyx"; "one" ])
        Assert.False ran.Declined
        Assert.Equal(0, ran.Served.ExitCode)
        Assert.Equal("", ran.Served.Output)
        let arguments, wasm = Assert.Single ran.Programs
        Assert.Equal<string list>([ "hello.nyx"; "one" ], arguments)
        use printed = new MemoryStream()
        use errors = new MemoryStream()
        let io = Nanyx.Runtime.Redirected(Path.Combine(project.Path, "hello.nyx"), printed, errors, [])
        Assert.Equal(Ok (), Nanyx.Runtime.WasmRunner.runBinary io arguments [ project.Path ] wasm)
        Assert.Equal("hi\n", (Encoding.UTF8.GetString(printed.ToArray())).ReplaceLineEndings "\n")
        // One that doesn't compile is reported there, and nothing is given back.
        let broken = sendRun socketDirectory (run project.Path [ "run"; "bad.nyx" ])
        Assert.Equal(1, broken.Served.ExitCode)
        Assert.Empty broken.Programs
        Assert.Contains("NYX0001", broken.Served.Error)
        // A served program is left to the client, with nothing written.
        let served = sendRun socketDirectory (run project.Path [ "run"; "served.nyx" ])
        Assert.True served.Declined
        Assert.Empty served.Programs
        Assert.Equal(("", ""), (served.Served.Output, served.Served.Error))
        Assert.Equal(0, (send socketDirectory stop).ExitCode)
        Assert.True(server.WaitForExit 30000, "The server didn't stop")
        Assert.False(File.Exists(ServerSocket.SocketPath socketDirectory), "The server left its socket")

[<Fact>]
let ``Server - a client that goes away stops its command, and the server serves the next`` () =
    // An editor stops a test run by killing the `nanyx` it started, whose connection to the server then closes.
    if not (OperatingSystem.IsWindows()) then
        use runtime = new TempDirectory()
        use project = new TempDirectory()
        project.Write "good.nyx" "def main = { -> println(\"hi\") }\n"
        project.Write
            "spins.nyx"
            "::install nanyx.fs\n\nimport (\n  nanyx.fs/file as file\n  nanyx.fs/path as path\n)\n\ndef spin: int -> int = { n -> spin(n + 1) }\n\n@test(#io)\ndef `never ends` = {\n  assert(file.write(path.of(\"started.txt\"), \"started\") == ok)\n  assert(spin(0) == 0)\n}\n"
        use server = startServer runtime.Path
        let socketDirectory = Path.Combine(runtime.Path, "nanyx")
        do
            use socket = ServerSocket.Connect socketDirectory
            use stream = new NetworkStream(socket, false)
            (run project.Path [ "test"; "--timeout"; "600"; "spins.nyx" ]).Write stream
            let started = Path.Combine(project.Path, "started.txt")
            let deadline = DateTime.UtcNow.AddMinutes 3.0
            while not (File.Exists started) && DateTime.UtcNow < deadline do
                Threading.Thread.Sleep 50
            Assert.True(File.Exists started, "The test never started")
        // The test is stopped well before the server's limit for a command whose client has gone.
        let watch = Diagnostics.Stopwatch.StartNew()
        let good = send socketDirectory (run project.Path [ "check"; "good.nyx" ])
        Assert.Equal(0, good.ExitCode)
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds 20.0, $"The next command waited {watch.Elapsed}")
        Assert.False(server.HasExited, "The server stopped with its client")
        Assert.Equal(0, (send socketDirectory stop).ExitCode)
        Assert.True(server.WaitForExit 30000, "The server didn't stop")

[<Fact>]
let ``Server - a connection that asks nothing is closed, and the server serves the next`` () =
    // Another server checks that this one listens by connecting and closing at once.
    if not (OperatingSystem.IsWindows()) then
        use runtime = new TempDirectory()
        use project = new TempDirectory()
        project.Write "good.nyx" "def main = { -> println(\"hi\") }\n"
        use server = startServer runtime.Path
        let socketDirectory = Path.Combine(runtime.Path, "nanyx")
        do
            use _ = ServerSocket.Connect socketDirectory
            ()
        Assert.Equal(0, (send socketDirectory (run project.Path [ "check"; "good.nyx" ])).ExitCode)
        Assert.False(server.HasExited, "The server stopped for a connection that asked nothing")
        Assert.Equal(0, (send socketDirectory stop).ExitCode)
        Assert.True(server.WaitForExit 30000, "The server didn't stop")

[<Fact>]
let ``Server - a run whose connection ends after the server gave it its program ends with the program's exit code`` () =
    // On Windows a connection can end without the frames sent last, while the client runs its program.
    use frames = new MemoryStream()
    ServerFrames.WriteProgram(frames, [| "main.nyx" |], [||], [| 0uy |])
    frames.Position <- 0L
    use output = new StringWriter()
    use error = new StringWriter()
    let mutable exitCode = 0
    let program = Func<string array, string array, byte array, int>(fun _ _ _ -> 3)
    Assert.True(ServerClient.Copy(frames, output, error, &exitCode, program))
    Assert.Equal(3, exitCode)
    Assert.Equal("", error.ToString())

// A command's peak is mostly memory nothing uses, so a server it left over half its limit gives back what it can, and
// exits only if it is over the limit still.

/// Whether a server that holds `before`, and `after` once it has given memory back, exits, with whether it gave any back.
[<Fact>]
let ``Server - a test run after an edit runs the tests the edit reaches, and every test with --all`` () =
    if not (OperatingSystem.IsWindows()) then
        use runtime = new TempDirectory()
        let twice (body: string) = $"export module twice\n\nexport def twice: int -> int = {{ n -> {body} }}\n\n@test\ndef `doubles` = {{\n  assert(twice(2) == 4)\n}}\n"
        use project =
            testedPackage ""
                [ "src/twice.nyx", twice "n * 2"
                  "src/thrice.nyx", "export module thrice\n\nexport def thrice: int -> int = { n -> n * 3 }\n\n@test\ndef `triples` = {\n  assert(thrice(2) == 6)\n}\n" ]
        use server = startServer runtime.Path
        let socketDirectory = Path.Combine(runtime.Path, "nanyx")
        let tested (arguments: string list) =
            let served = send socketDirectory (run project.Path ("test" :: arguments))
            Assert.Equal(0, served.ExitCode)
            served.Output.ReplaceLineEndings "\n"
        // The server's first run of the program has nothing kept of its tests.
        Assert.Contains("Running 2 tests in tested\n", tested [])
        project.Write "src/twice.nyx" (twice "2 * n")
        Assert.Contains("Running 1 test in tested, and not 1 other test, which no change reaches\n", tested [])
        Assert.Contains("Running 2 tests in tested\n", tested [ "--all" ])
        Assert.Equal(0, (send socketDirectory stop).ExitCode)
        Assert.True(server.WaitForExit 30000, "The server didn't stop")

let private holdsTooMuch (before: int64) (after: int64) =
    let mutable gaveBack = false
    let exits = CompileServer.HoldsTooMuch((fun () -> if gaveBack then after else before), (fun () -> gaveBack <- true), 1000L, 2000L)
    exits, gaveBack

[<Fact>]
let ``Server - one a command left holding little goes on, and gives nothing back`` () =
    Assert.Equal((false, false), holdsTooMuch 1000L 0L)

[<Fact>]
let ``Server - one a command left over its limit gives memory back, and goes on if that brings it under`` () =
    Assert.Equal((false, true), holdsTooMuch 2100L 1300L)
    Assert.Equal((false, true), holdsTooMuch 1001L 1001L)

[<Fact>]
let ``Server - one still over its limit once it has given memory back exits`` () =
    Assert.Equal((true, true), holdsTooMuch 2500L 2001L)
