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
        |> Array.map (fun line -> use parsed = JsonDocument.Parse line in parsed.RootElement.GetProperty("line").GetInt32(), parsed.RootElement.GetProperty("value").GetString())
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
    Assert.Contains("loud = \"hi!!\"", replayed.StandardOutput)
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
