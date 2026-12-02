/// `nanyx test --debug` (#3293): a package's tests run under the debugger, which stops them at breakpoints in the tests
/// and in the code they call, while the run reports each test as `nanyx test` does.
module TranspilerWasmTests.Features.Debugging.DebugTests

open System
open System.IO
open System.Text.Json.Nodes
open System.Threading
open Xunit
open Nanyx.Runtime.Debugging
open TranspilerWasmTestHelpers

/// A package with a function and a test of it, each with a statement to stop at: line 4 in `double`, line 11 in the test.
let private writePackage (directory: TempDirectory) =
    directory.Write "shop.nyxp" """package = (name = "shop", version = "0.1.0", sources = ["src/**/*.nyx"])
"""
    Directory.CreateDirectory(Path.Combine(directory.Path, "src")) |> ignore
    directory.Write
        "src/prices.nyx"
        """export module prices

def double = { n: int ->
  def twice = n * 2
  twice
}

@test
def `doubles a price` = {
  def doubled = double(21)
  assert(doubled == 42)
}
"""

/// Starts `nanyx test --debug --dap-port 0 --format json` on the package in `directory`, with `options`, as a process of
/// its own, and gives it and the socket its debugger listens on, once it has written the port to its file.
let private debugSession (directory: string) (options: string list) =
    let host = Environment.GetEnvironmentVariable "DOTNET_HOST_PATH" |> Option.ofObj |> Option.defaultValue "dotnet"
    let portFile = Path.Combine(directory, "port")
    let start = Diagnostics.ProcessStartInfo(host, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory)
    for argument in [ Path.Combine(AppContext.BaseDirectory, "nanyx.dll"); "test"; "--debug"; "--dap-port"; "0"; "--dap-port-file"; portFile; "--format"; "json" ] @ options @ [ directory ] do
        start.ArgumentList.Add argument
    let program = Diagnostics.Process.Start start
    let deadline = DateTime.UtcNow.AddSeconds 120.0
    while not (File.Exists portFile) && DateTime.UtcNow < deadline && not program.HasExited do
        Thread.Sleep 50
    if not (File.Exists portFile) then
        program.Kill()
        failwith $"nanyx test --debug wrote no port: {program.StandardError.ReadToEnd()}"
    program, new Net.Sockets.TcpClient("127.0.0.1", int (File.ReadAllText portFile))

[<Fact>]
let ``nanyx test --debug stops at breakpoints in a test and in the function it calls, and reports the test`` () =
    use directory = new TempDirectory()
    writePackage directory
    let program, client = debugSession directory.Path []
    use program = program
    use client = client
    let stream = client.GetStream()
    stream.ReadTimeout <- 60_000
    let seen = Text.StringBuilder()
    let mutable sequence = 0
    let request (command: string) (arguments: (string * JsonNode) list) =
        sequence <- sequence + 1
        Dap.write stream (Dap.object [ "seq", Dap.number sequence; "type", Dap.string "request"; "command", Dap.string command; "arguments", Dap.object arguments ])
        sequence
    let rec until (found: JsonObject -> bool) =
        let read =
            try Dap.read stream
            with :? IOException ->
                program.Kill()
                failwith $"The debugger said nothing for a minute, having sent:\n{seen}\nand written:\n{program.StandardError.ReadToEnd()}"
        match read with
        | Some message ->
            seen.AppendLine(message.ToJsonString()) |> ignore
            if found message then message else until found
        | None -> failwith $"The debugger ended early, having sent:\n{seen}"
    let event (name: string) = until (fun message -> Dap.text "event" message = Some name)
    let response (seq: int) = until (fun message -> Dap.text "type" message = Some "response" && Dap.integer "request_seq" message = Some seq)
    let stack () =
        (response (request "stackTrace" [ "threadId", Dap.number 1 ])).["body"].["stackFrames"].AsArray()
        |> Seq.map (fun frame -> frame.["name"].GetValue<string>(), frame.["line"].GetValue<int>())
        |> List.ofSeq
    request "initialize" [ "adapterID", Dap.string "nanyx" ] |> ignore
    event "initialized" |> ignore
    request "launch" [] |> ignore
    let source = Dap.object [ "path", Dap.string (Path.Combine(directory.Path, "src", "prices.nyx")) ]
    let breakpoints = Dap.array ([ 4; 11 ] |> List.map (fun line -> Dap.object [ "line", Dap.number line ] :> JsonNode))
    let set = response (request "setBreakpoints" [ "source", source; "breakpoints", breakpoints ])
    Assert.Equal<int list>([ 4; 11 ], set.["body"].["breakpoints"].AsArray() |> Seq.map (fun breakpoint -> breakpoint.["line"].GetValue<int>()) |> List.ofSeq)
    request "configurationDone" [] |> ignore

    Assert.Equal("breakpoint", (event "stopped").["body"].["reason"].GetValue<string>())
    let inDouble = stack ()
    Assert.Equal(("double", 4), inDouble.Head)
    Assert.Contains(inDouble, fun (_, line) -> line = 10)
    request "continue" [ "threadId", Dap.number 1 ] |> ignore

    Assert.Equal("breakpoint", (event "stopped").["body"].["reason"].GetValue<string>())
    Assert.Equal(11, snd (stack ()).Head)
    request "continue" [ "threadId", Dap.number 1 ] |> ignore

    Assert.Equal(0, (event "exited").["body"].["exitCode"].GetValue<int>())
    request "disconnect" [] |> ignore
    let output = program.StandardOutput.ReadToEnd()
    program.WaitForExit()
    Assert.Equal(0, program.ExitCode)
    let lines = output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries) |> Array.map JsonNode.Parse
    let test = lines |> Array.find (fun line -> line.["type"].GetValue<string>() = "test")
    Assert.Equal(("prices.`doubles a price`", "passed"), (test.["name"].GetValue<string>(), test.["outcome"].GetValue<string>()))
    Assert.Equal("summary", lines[lines.Length - 1].["type"].GetValue<string>())

[<Fact>]
let ``A debug launch that fails before the debugger listens writes why to the port file, for the editor waiting on it`` () =
    use directory = new TempDirectory()
    writePackage directory
    let file = Path.Combine(directory.Path, "src", "prices.nyx")
    let portFile = Path.Combine(directory.Path, "port")
    let outcome = nanyxProcess [ "run"; "--debug"; "--dap-port"; "0"; "--dap-port-file"; portFile; file ]
    Assert.Equal(2, outcome.ExitCode)
    Assert.Equal(
        $"error: {file} has no program, only tests, which `run` runs as `nanyx test` does: --debug is for a program: debug its tests with `nanyx test --debug {file}`.",
        File.ReadAllText portFile)

[<Fact>]
let ``A debug launch whose tests don't build writes the first error to the port file`` () =
    use directory = new TempDirectory()
    writePackage directory
    directory.Write "src/broken.nyx" "export module broken\n\ndef = 2\n"
    let portFile = Path.Combine(directory.Path, "port")
    let outcome = nanyxProcess [ "test"; "--debug"; "--dap-port"; "0"; "--dap-port-file"; portFile; directory.Path ]
    Assert.Equal(1, outcome.ExitCode)
    Assert.StartsWith("error: NYX", File.ReadAllText portFile)

[<Fact>]
let ``nanyx test --dap-port without --debug is a usage error`` () =
    use directory = new TempDirectory()
    writePackage directory
    let outcome = nanyxProcess [ "test"; "--dap-port"; "0"; directory.Path ]
    Assert.Equal(2, outcome.ExitCode)
    Assert.Contains("give --debug too", outcome.StandardError)
