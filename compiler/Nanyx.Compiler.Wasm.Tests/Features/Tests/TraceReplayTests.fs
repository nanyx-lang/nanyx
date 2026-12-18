/// Replaying a trace (#3312): `nanyx traces replay` runs a traced test through the code as it is now, each call of what
/// is outside it answered from the trace, showing each value the code binds, and stopping at a call the trace doesn't
/// have.
module TranspilerWasmTests.Features.Tests.TraceReplay

open System.IO
open System.Text.Json
open Xunit
open Nanyx.Runtime.Recording
open TranspilerWasmTestHelpers

/// A script whose `#io` test reads `NAME` and builds a greeting from it with `shout`, which `suffix` ends, with `extra`
/// after it reads `NAME`.
let private greets (suffix: string) (extra: string) =
    $"::install nanyx.fs\n\nimport (\n  nanyx.fs/file as file\n  nanyx.fs/path as path\n)\n\ndef shout = {{ text: string -> text ++ \"{suffix}\" }}\n\n@test(#io)\ndef `greets` = {{\n  def name = variable(\"NAME\")\n{extra}  def loud = shout(\"hi\")\n  assert(loud == \"hi!\")\n}}\n"

/// A directory with the script `greets ...` in it, its test run once with `NAME` set, and the trace that run kept.
let private traced () =
    let directory = new TempDirectory()
    directory.Write "checks.nyx" (greets "!" "")
    Assert.Equal(0, (nanyxInWithVariables directory.Path [ "NAME", "Ada" ] [ "test"; "checks.nyx" ]).ExitCode)
    directory, (TraceStore.list directory.Path None |> List.exactlyOne).Path

[<Fact>]
let ``A replay runs the test through the code as it is now, with what the trace read, and shows its values`` () =
    let directory, trace = traced ()
    use directory = directory
    // NAME isn't set now: the replay reads what the run did.
    let replayed = nanyxIn directory.Path [ "traces"; "replay"; trace ]
    Assert.Equal(0, replayed.ExitCode)
    Assert.Contains("PASS checks.greets", replayed.StandardOutput)
    Assert.Contains("#some(\"Ada\")", replayed.StandardOutput)
    // To a channel, each value at its line, and no new trace is kept.
    let channel = Path.Combine(directory.Path, "values.jsonl")
    Assert.Equal(0, (nanyxIn directory.Path [ "traces"; "replay"; trace; "--dbg-to"; channel ]).ExitCode)
    let values =
        File.ReadAllLines channel
        |> Array.map (fun line -> JsonDocument.Parse(line).RootElement)
        // The functions it lists and enters have no value (see `EnteredFunctionsTests.fs`).
        |> Array.filter (fun json -> json.TryGetProperty("value") |> fst)
        |> Array.map (fun json -> json.GetProperty("line").GetInt32(), json.GetProperty("value").GetString())
    Assert.Contains((12, "#some(\"Ada\")"), values)
    Assert.Contains((13, "\"hi!\""), values)
    Assert.Equal(1, (TraceStore.list directory.Path None).Length)

[<Fact>]
let ``A replay after an edit shows the new values, and an assertion that now fails, with them`` () =
    let directory, trace = traced ()
    use directory = directory
    directory.Write "checks.nyx" (greets "!!" "")
    let replayed = nanyxIn directory.Path [ "traces"; "replay"; trace ]
    Assert.Equal(1, replayed.ExitCode)
    Assert.Contains("FAIL checks.greets", replayed.StandardOutput)
    Assert.Contains("checks.nyx:14:3: assert(loud == \"hi!\")", replayed.StandardOutput)
    Assert.Contains("actual:   \"hi!!\"", replayed.StandardOutput)
    Assert.Contains("#some(\"Ada\")", replayed.StandardOutput)

[<Fact>]
let ``A replay stops at a call the trace doesn't have, and says where, but writes what the code writes`` () =
    let directory, trace = traced ()
    use directory = directory
    // Writing reads nothing, so it is made; reading a file the run didn't read stops the replay there.
    directory.Write "checks.nyx" (greets "!" "  println(\"about to read\")\n  def config = file.read(path.of(\"config.txt\"))\n")
    let replayed = nanyxIn directory.Path [ "traces"; "replay"; trace ]
    Assert.Equal(1, replayed.ExitCode)
    let output = replayed.StandardOutput.ReplaceLineEndings "\n"
    Assert.Contains("FAIL checks.greets", output)
    Assert.Contains("error NYX0321: Replay that diverged", output)
    Assert.Contains("greets (checks.nyx:14)", output)
    Assert.DoesNotContain("__tests.nyx", output)
    Assert.Contains("#some(\"Ada\")", output)
    Assert.Contains("about to read", output)

[<Fact>]
let ``A replay reports as nanyx test --format json does, its values and where it diverged among it`` () =
    let directory, trace = traced ()
    use directory = directory
    directory.Write "checks.nyx" (greets "!" "  def config = file.read(path.of(\"config.txt\"))\n")
    let lines = (nanyxIn directory.Path [ "traces"; "replay"; trace; "--format"; "json" ]).StandardOutput.Split('\n', System.StringSplitOptions.RemoveEmptyEntries)
    let test = lines |> Array.map (fun line -> JsonDocument.Parse(line).RootElement) |> Array.find (fun element -> element.GetProperty("type").GetString() = "test")
    let failure = test.GetProperty("failure")
    Assert.Equal("diverged", failure.GetProperty("kind").GetString())
    Assert.StartsWith("the program called", failure.GetProperty("message").GetString())
    let frames = failure.GetProperty("stack").EnumerateArray() |> Seq.map (fun frame -> frame.GetProperty("function").GetString(), frame.GetProperty("line").GetInt32()) |> List.ofSeq
    Assert.Contains(("greets", 13), frames)
    let values = test.GetProperty("dbg").EnumerateArray() |> Seq.map (fun hit -> hit.GetProperty("kind").GetString(), hit.GetProperty("value").GetString()) |> List.ofSeq
    Assert.Contains(("value", "#some(\"Ada\")"), values)

[<Fact>]
let ``A replay that opens a file of a name of another length names both files, not the call's numbers`` () =
    use directory = new TempDirectory()
    let reads (file: string) =
        $"::install nanyx.fs\n\nimport (\n  nanyx.fs/file as file\n  nanyx.fs/path as path\n)\n\n@test(#io)\ndef `reads` = {{\n  assert(file.read(path.of(\"{file}\")) != #notFound)\n}}\n"
    directory.Write "data.txt" "hello"
    directory.Write "checks.nyx" (reads "data.txt")
    Assert.Equal(0, (nanyxIn directory.Path [ "test"; "checks.nyx" ]).ExitCode)
    let trace = (TraceStore.list directory.Path None |> List.exactlyOne).Path
    // The name's length is an argument of its own, which differs too: the names say more than the numbers.
    directory.Write "checks.nyx" (reads "other-data.txt")
    let output = (nanyxIn directory.Path [ "traces"; "replay"; trace ]).StandardOutput
    Assert.Contains("error NYX0321: Replay that diverged", output)
    Assert.Contains("with 'other-data.txt', where the recording has 'data.txt'", output)
