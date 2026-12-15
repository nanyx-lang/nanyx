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
        Assert.Equal(0, (send socketDirectory stop).ExitCode)
        Assert.True(server.WaitForExit 30000, "The server didn't stop")
        Assert.False(File.Exists(ServerSocket.SocketPath socketDirectory), "The server left its socket")
