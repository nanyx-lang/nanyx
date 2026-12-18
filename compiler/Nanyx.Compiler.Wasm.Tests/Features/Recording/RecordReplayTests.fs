/// `nanyx run --record` and `--replay` (#2042): a run's calls of WASI written to a file, and a replay answered from it,
/// which reads what the recorded run read whatever is there now, and stops where the program asks for something else.
module TranspilerWasmTests.Features.Recording.RecordReplay

open System.IO
open System.Text
open Xunit
open NyxCompiler
open Nanyx.Runtime.Recording
open TranspilerWasmTestHelpers

/// A program that reads an environment variable, a file, the clock and a random number.
let private program =
    """::install nanyx.fs

import (
  nanyx/random as random
  nanyx.fs/file as file
  nanyx.fs/path as path
)

println("start")
println(variable("GREETING"))
println(file.read(path.of("data.txt")))
println(now())
println(random.below(1_000_000_000))
"""

/// A directory with `program` as `main.nyx` and `data.txt` holding `data`.
let private directoryWith (data: string) =
    let directory = new TempDirectory()
    directory.Write "main.nyx" program
    directory.Write "data.txt" data
    directory

let private runIn (directory: TempDirectory) (greeting: string) (options: string list) =
    nanyxInWithVariables directory.Path [ "GREETING", greeting ] ([ "run" ] @ options @ [ "main.nyx" ])

/// The recording `run.rec` in `directory`, made of the program reading `hello` with the greeting `hi`, and the output.
let private recorded (directory: TempDirectory) =
    let outcome = runIn directory "hi" [ "--record"; "run.rec" ]
    Assert.Equal(0, outcome.ExitCode)
    outcome.StandardOutput

[<Fact>]
let ``A replay reads what the recorded run read: the environment, a file, the clock and random numbers`` () =
    use directory = directoryWith "hello"
    let output = recorded directory
    Assert.StartsWith("start\n#some(hi)\n#some(hello)\n", output)
    // Everything the program reads changes: the variable, the file, and the time and random numbers of a new run.
    directory.Write "data.txt" "changed"
    let replayed = runIn directory "bye" [ "--replay"; "run.rec" ]
    Assert.Equal("", replayed.StandardError)
    Assert.Equal(0, replayed.ExitCode)
    Assert.Equal(output, replayed.StandardOutput)
    // A plain run reads them as they are now.
    Assert.StartsWith("start\n#some(bye)\n#some(changed)\n", (runIn directory "bye" []).StandardOutput)

[<Fact>]
let ``Recording says the recording holds everything the program reads, in full`` () =
    use directory = directoryWith "hello"
    let outcome = runIn directory "hi" [ "--record"; "run.rec" ]
    Assert.Contains("Recording the run to run.rec. A recording holds everything the program reads, in full", outcome.StandardError)
    Assert.True(File.Exists(Path.Combine(directory.Path, "run.rec")))

[<Fact>]
let ``A replay that asks for something else stops there, naming the call and what differs`` () =
    use directory = directoryWith "hello"
    recorded directory |> ignore
    // The recording opened `data.txx`, as far as the replay can tell.
    let file = Path.Combine(directory.Path, "run.rec")
    let bytes = File.ReadAllBytes file
    let at = Encoding.ASCII.GetString(bytes).IndexOf "data.txt"
    bytes.[at + 7] <- byte 'x'
    File.WriteAllBytes(file, bytes)
    let replayed = runIn directory "hi" [ "--replay"; "run.rec" ]
    Assert.Equal(1, replayed.ExitCode)
    Assert.Contains("error NYX0321: Replay that diverged", replayed.StandardError)
    Assert.Contains("the program called 'path_open'", replayed.StandardError)
    Assert.Contains("with 'data.txt', where the recording has 'data.txx'", replayed.StandardError)
    // With the stack where it diverged, the program's own line among it, and none of the trampoline's.
    Assert.Contains("<top level> (main.nyx:11)", replayed.StandardError)
    // What the program wrote before it diverged is written again.
    Assert.StartsWith("start\n#some(hi)\n", replayed.StandardOutput)

[<Fact>]
let ``A replay of a recording cut short stops where it ends`` () =
    use directory = directoryWith "hello"
    recorded directory |> ignore
    let file = Path.Combine(directory.Path, "run.rec")
    let read = RecordingFile.read (File.ReadAllBytes file)
    let header, entries =
        match read with
        | Ok found -> found
        | Error error -> failwith $"%A{error}"
    // The recording up to the first read of the clock.
    let clock = entries |> List.findIndex (function ImportName(_, _, "clock_time_get") -> true | _ -> false)
    use stream = File.Create file
    use writer = new BinaryWriter(stream)
    RecordingFile.writeHeader writer header
    entries |> List.take clock |> List.iter (RecordingFile.writeEntry writer)
    writer.Close()
    let replayed = runIn directory "hi" [ "--replay"; "run.rec" ]
    Assert.Equal(1, replayed.ExitCode)
    Assert.Contains("the program called 'clock_time_get'", replayed.StandardError)
    Assert.Contains("but the recording ends before it, cut short", replayed.StandardError)

[<Fact>]
let ``A recording of the program before it changed, or made by another compiler, isn't replayed`` () =
    use directory = directoryWith "hello"
    recorded directory |> ignore
    directory.Write "main.nyx" (program + "println(\"more\")\n")
    let changed = runIn directory "hi" [ "--replay"; "run.rec" ]
    Assert.Equal(1, changed.ExitCode)
    Assert.Contains("error NYX0320: Recording of another program", changed.StandardError)
    Assert.Contains("the program's code or its build options have changed since it was made", changed.StandardError)
    Assert.Equal("", changed.StandardOutput)
    let file = Path.Combine(directory.Path, "other.rec")
    using (new BinaryWriter(File.Create file)) (fun writer ->
        RecordingFile.writeHeader writer { FormatVersion = RecordingFile.formatVersion; CompilerVersion = "0.0.1"; ProgramHash = [||] })
    let other = runIn directory "hi" [ "--replay"; "other.rec" ]
    Assert.Equal(1, other.ExitCode)
    Assert.Contains($"the recording was made by nanyx 0.0.1, and this is nanyx {Toolchain.version}", other.StandardError)

/// The calls `run.rec` in `directory` holds before its first call of `name`.
let private callsBefore (directory: TempDirectory) (name: string) =
    match RecordingFile.read (File.ReadAllBytes(Path.Combine(directory.Path, "run.rec"))) with
    | Ok (_, entries) ->
        let id = entries |> List.pick (function ImportName(id, _, called) when called = name -> Some id | _ -> None)
        entries |> List.choose (function CallMade call -> Some call | _ -> None) |> List.findIndex (fun call -> call.Import = id)
    | Error error -> failwith $"%A{error}"

[<Fact>]
let ``A replay with --live goes on live where the changed program asks for something else, and says where`` () =
    use directory = directoryWith "hello"
    recorded directory |> ignore
    // The program now reads another file, then the one it read before.
    directory.Write
        "main.nyx"
        """::install nanyx.fs

import (
  nanyx.fs/file as file
  nanyx.fs/path as path
)

println("start")
println(variable("GREETING"))
println(file.read(path.of("other.txt")))
println(file.read(path.of("data.txt")))
"""
    directory.Write "other.txt" "fresh"
    directory.Write "data.txt" "changed"
    let replayed = runIn directory "bye" [ "--replay"; "run.rec"; "--live" ]
    Assert.Equal(0, replayed.ExitCode)
    // The greeting is answered from the recording; both files, read once it went live, are read as they are now.
    Assert.Equal("start\n#some(hi)\n#some(fresh)\n#some(changed)\n", replayed.StandardOutput.ReplaceLineEndings "\n")
    let answered = callsBefore directory "path_open"
    Assert.Contains(
        $"The replay went live at its call {answered + 1}, 'path_open', having answered {answered} recorded calls: the program called 'path_open' as its call {answered + 1} with ",
        replayed.StandardError)
    // With the program's stack where it went live.
    Assert.Contains("<top level> (main.nyx:10)", replayed.StandardError)
    Assert.DoesNotContain("NYX0321", replayed.StandardError)

[<Fact>]
let ``A replay with --live goes on live past the end of a recording cut short, and one without stops there`` () =
    use directory = directoryWith "hello"
    let output = recorded directory
    let answered = callsBefore directory "clock_time_get"
    let file = Path.Combine(directory.Path, "run.rec")
    let header, entries =
        match RecordingFile.read (File.ReadAllBytes file) with
        | Ok found -> found
        | Error error -> failwith $"%A{error}"
    // The recording up to the first read of the clock.
    let clock = entries |> List.findIndex (function ImportName(_, _, "clock_time_get") -> true | _ -> false)
    using (new BinaryWriter(File.Create file)) (fun writer ->
        RecordingFile.writeHeader writer header
        entries |> List.take clock |> List.iter (RecordingFile.writeEntry writer))
    directory.Write "data.txt" "changed"
    let replayed = runIn directory "bye" [ "--replay"; "run.rec"; "--live" ]
    Assert.Equal(0, replayed.ExitCode)
    // What the recording holds is answered from it; the clock and the random number are read for real.
    Assert.StartsWith("start\n#some(hi)\n#some(hello)\n", replayed.StandardOutput.ReplaceLineEndings "\n")
    Assert.NotEqual<string>(output, replayed.StandardOutput)
    Assert.Contains(
        $"The replay went live at its call {answered + 1}, 'clock_time_get', having answered {answered} recorded calls: the program called 'clock_time_get' as its call {answered + 1}, but the recording ends before it, cut short",
        replayed.StandardError)
    // Without --live, a divergence is still NYX0321.
    let stopped = runIn directory "bye" [ "--replay"; "run.rec" ]
    Assert.Equal(1, stopped.ExitCode)
    Assert.Contains("error NYX0321: Replay that diverged", stopped.StandardError)

[<Fact>]
let ``A replay with --live of a program that ends before the recording does ends as the program does`` () =
    use directory = directoryWith "hello"
    recorded directory |> ignore
    // The program as it was, up to its greeting: its calls are the first of the recording's.
    directory.Write "main.nyx" (program.Substring(0, program.IndexOf "println(file.read"))
    let replayed = runIn directory "bye" [ "--replay"; "run.rec"; "--live" ]
    Assert.Equal(0, replayed.ExitCode)
    Assert.Equal("start\n#some(hi)\n", replayed.StandardOutput.ReplaceLineEndings "\n")
    Assert.Equal("", replayed.StandardError)

[<Fact>]
let ``--live without --replay isn't run`` () =
    use directory = directoryWith "hello"
    let outcome = runIn directory "hi" [ "--live" ]
    Assert.Equal(2, outcome.ExitCode)
    Assert.Contains("--live says how a replay goes on where it diverges: give it with --replay", outcome.StandardError)

[<Fact>]
let ``A file that isn't a recording, or isn't there, isn't replayed`` () =
    use directory = directoryWith "hello"
    directory.Write "notes.txt" "not a recording"
    let notOne = runIn directory "hi" [ "--replay"; "notes.txt" ]
    Assert.Equal(1, notOne.ExitCode)
    Assert.Contains("error NYX0322: Unreadable recording", notOne.StandardError)
    Assert.Contains("notes.txt can't be replayed: it isn't a recording of a run", notOne.StandardError)
    let missing = runIn directory "hi" [ "--replay"; "missing.rec" ]
    Assert.Equal(1, missing.ExitCode)
    Assert.Contains("there is no recording at missing.rec", missing.StandardError)

[<Fact>]
let ``--record and --replay together, or with --profile, a memory check or --dbg-to, aren't run`` () =
    use directory = directoryWith "hello"
    for options in
        [ [ "--record"; "a.rec"; "--replay"; "b.rec" ]
          [ "--profile"; "p.json"; "--record"; "a.rec" ]
          [ "--check-memory"; "--replay"; "a.rec" ]
          [ "--dbg-to"; "hits.jsonl"; "--record"; "a.rec" ] ] do
        let outcome = runIn directory "hi" options
        Assert.Equal(2, outcome.ExitCode)
        Assert.Contains("error NYX0323: Run that can't be recorded", outcome.StandardError)
        Assert.Equal("", outcome.StandardOutput)

[<Fact>]
let ``A replay answers each HTTP request from the recording, with no server to ask`` () =
    use directory = new TempDirectory()
    let server = new TestServer(fun _ path _ _ -> 200, [ "X-Greeting", "hi" ], $"Hello from {path}")
    directory.Write
        "main.nyx"
        $"""::install nanyx.http

import nanyx.http/client as client

match client.get("{server.Url}/first")
  | #some(response) -> println("{{response.status}} {{Response.bodyText(response) ?? ""}}")
  | e -> println("failed: {{e}}")

match client.get("{server.Url}/second")
  | #some(response) -> println(Response.bodyText(response) ?? "")
  | e -> println("failed: {{e}}")
"""
    let recorded = nanyxIn directory.Path [ "run"; "--record"; "run.rec"; "main.nyx" ]
    Assert.Equal("200 Hello from /first\nHello from /second\n", recorded.StandardOutput.ReplaceLineEndings "\n")
    (server :> System.IDisposable).Dispose()
    let replayed = nanyxIn directory.Path [ "run"; "--replay"; "run.rec"; "main.nyx" ]
    Assert.Equal("", replayed.StandardError)
    Assert.Equal(recorded.StandardOutput, replayed.StandardOutput)
    // With no server, a plain run can't connect.
    Assert.Contains("failed", (nanyxIn directory.Path [ "run"; "main.nyx" ]).StandardOutput)

[<Fact>]
let ``A request that waits replays where the recorded run found it answered, and the recording knows how the program waited`` () =
    use directory = new TempDirectory()
    use server = new TestServer(fun _ path _ _ -> 200, [], $"Hello from {path}")
    directory.Write
        "main.nyx"
        $"::install nanyx.http\n\nimport nanyx.http/client as client\n\nprintln(client.get(\"{server.Url}/waited\"))\n"
    // Every call that can wait stops once, so the program polls the request and waits for it.
    let run (options: string list) = nanyxIn directory.Path ([ "run"; "--yield-at-every-wait" ] @ options @ [ "main.nyx" ])
    let recorded = run [ "--record"; "run.rec" ]
    Assert.Equal(0, recorded.ExitCode)
    let replayed = run [ "--replay"; "run.rec" ]
    Assert.Equal("", replayed.StandardError)
    Assert.Equal(recorded.StandardOutput, replayed.StandardOutput)
    let calls =
        match RecordingFile.read (File.ReadAllBytes(Path.Combine(directory.Path, "run.rec"))) with
        | Ok (_, entries) -> entries |> List.choose (function ImportName(_, moduleName, name) -> Some $"{moduleName}.{name}" | _ -> None)
        | Error error -> failwith $"%A{error}"
    Assert.Contains("nanyx:http.poll", calls)
    // A replay made without the flag is of another build.
    let other = nanyxIn directory.Path [ "run"; "--replay"; "run.rec"; "main.nyx" ]
    Assert.Contains("error NYX0320: Recording of another program", other.StandardError)

[<Fact>]
let ``A call of WASI the standard library doesn't make can't be recorded`` () =
    use engine = new Wasmtime.Engine()
    let wat =
        """(module
  (import "wasi_snapshot_preview1" "sched_yield" (func (result i32)))
  (import "wasi_snapshot_preview1" "fd_write" (func (param i32 i32 i32 i32) (result i32)))
  (memory (export "memory") 1))"""
    use module' = Wasmtime.Module.FromText(engine, "test", wat)
    Assert.Equal<string list>([ "wasi_snapshot_preview1.sched_yield" ], RecordedImports.unsupported module')

[<Fact>]
let ``A served program isn't recorded`` () =
    use directory = new TempDirectory()
    let version = Toolchain.version
    directory.Write
        "server.nyxp"
        $"""(
  package = (name = "server", version = "0.1.0", sources = ["src/**/*.nyx"])
  host = (package = "nanyx.http.host", from = #version("{version}"))
  dependencies = [(package = "nanyx.http", from = #version("{version}"))]
)
"""
    directory.Write "src/main.nyx" "module main\n\n@entry\ndef handle: Request -> Response = { _ -> Response.text(\"hi\") }\n"
    let outcome = nanyxIn directory.Path [ "run"; "--record"; "run.rec" ]
    Assert.Equal(2, outcome.ExitCode)
    Assert.Contains("error NYX0323: Run that can't be recorded", outcome.StandardError)
    Assert.Contains("the program is served", outcome.StandardError)
