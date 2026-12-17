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
        let start = dotnetNanyx AppContext.BaseDirectory
        start.ArgumentList.Add "server"
        start.ArgumentList.Add "start"
        start.RedirectStandardInput <- true
        start.RedirectStandardOutput <- true
        start.RedirectStandardError <- true
        start.Environment["XDG_RUNTIME_DIR"] <- runtime.Path
        use server = startChild start
        let socketDirectory = Path.Combine(runtime.Path, "nanyx")
        let deadline = DateTime.UtcNow.AddSeconds 60.0
        while not (File.Exists(ServerSocket.SocketPath socketDirectory)) && DateTime.UtcNow < deadline && not server.HasExited do
            Threading.Thread.Sleep 50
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
