/// Tests from a table (#3597): `nanyx test` runs a test marked `@test(#cases(rows))` once for each row, in an instance of
/// its own, and reports, lists and traces each row as a test of its own, named by its number, with its values after it.
module TranspilerWasmTests.Features.Tests.TestCaseRuns

open System.Text.Json
open Xunit
open Nanyx.Runtime.Recording
open TranspilerWasmTestHelpers

/// A script whose test `doubles` runs for three rows, the second of which is wrong, and a plain test.
let private script =
    """
def double: int -> int = { n -> n * 2 }

def rows = [
  | input | expected |
  | 1     | 2        |
  | 2     | 5        |
  | 21    | 42       |
]

@test(#cases(rows))
def `doubles` = { (input, expected) ->
  assert(double(input) == expected)
}

@test
def plain = { assert(true) }
"""
        .ReplaceLineEndings "\n"

/// What `nanyx test checks.nyx`, with `options`, did in a directory with `script` in it: its exit code and standard
/// output, and the directory.
let private testing (options: string list) =
    let directory = new TempDirectory()
    directory.Write "checks.nyx" script
    let outcome = nanyxIn directory.Path ([ "test"; "checks.nyx"; "--seed"; "1" ] @ options)
    directory, outcome.ExitCode, outcome.StandardOutput.ReplaceLineEndings "\n"

[<Fact>]
let ``Each row is a test of its own, with a line of its own, its values after its name`` () =
    let directory, exitCode, output = testing [ "--no-traces" ]
    use _ = directory
    Assert.Equal(1, exitCode)
    Assert.StartsWith("Running 4 tests in checks.nyx\n\nPASS checks.doubles [1] (input = 1, expected = 2)\nFAIL checks.doubles [2] (input = 2, expected = 5)  checks.nyx:12:1\n", output)
    Assert.Contains("PASS checks.doubles [3] (input = 21, expected = 42)\nPASS checks.plain\n", output)
    Assert.Contains("3 passed, 1 failed\n", output)

[<Fact>]
let ``A row that fails shows its values with the assert's message, and no frame of the def that runs it`` () =
    let directory, _, output = testing [ "--no-traces" ]
    use _ = directory
    Assert.Contains(
        "FAIL checks.doubles [2] (input = 2, expected = 5)  checks.nyx:12:1\n  checks.nyx:13:3: assert(double(input) == expected)\n    expected: 5\n    actual:   4\n    input = 2\n    doubles (checks.nyx:13)\nPASS",
        output)

[<Fact>]
let ``nanyx test --list lists each row, with its values`` () =
    let directory, exitCode, output = testing [ "--list" ]
    use _ = directory
    Assert.Equal(0, exitCode)
    Assert.Equal(
        "checks.doubles [1] (input = 1, expected = 2)  checks.nyx:12:1\nchecks.doubles [2] (input = 2, expected = 5)  checks.nyx:12:1\nchecks.doubles [3] (input = 21, expected = 42)  checks.nyx:12:1\nchecks.plain  checks.nyx:17:1\n",
        output)

[<Fact>]
let ``nanyx test --list --format json gives each row its number and its values, and a plain test neither`` () =
    let directory, _, output = testing [ "--list"; "--format"; "json" ]
    use _ = directory
    let tests =
        output.Split('\n', System.StringSplitOptions.RemoveEmptyEntries)
        |> Array.map (fun line -> JsonDocument.Parse(line).RootElement.Clone())
        |> Array.filter (fun json -> json.GetProperty("type").GetString() = "test")
    let row (json: JsonElement) =
        match json.TryGetProperty "row" with
        | true, number -> Some(number.GetInt32(), json.GetProperty("values").GetString())
        | _ -> None
    Assert.Equal<(string * string * (int * string) option) list>(
        [ "checks.doubles [1]", "doubles", Some(1, "(input = 1, expected = 2)")
          "checks.doubles [2]", "doubles", Some(2, "(input = 2, expected = 5)")
          "checks.doubles [3]", "doubles", Some(3, "(input = 21, expected = 42)")
          "checks.plain", "plain", None ],
        tests |> Array.map (fun json -> json.GetProperty("name").GetString(), json.GetProperty("test").GetString(), row json) |> List.ofArray)

[<Fact>]
let ``nanyx test --test runs every row by the test's name, and one row by its own`` () =
    let directory, exitCode, output = testing [ "--no-traces"; "--test"; "checks.doubles" ]
    use _ = directory
    Assert.Equal(1, exitCode)
    Assert.StartsWith("Running 3 tests in checks.nyx\n", output)
    let directory, exitCode, output = testing [ "--no-traces"; "--test"; "checks.doubles [3]" ]
    use _ = directory
    Assert.Equal(0, exitCode)
    Assert.Equal("Running 1 test in checks.nyx\n\nPASS checks.doubles [3] (input = 21, expected = 42)\n\n1 passed\n", output)

[<Fact>]
let ``Each row keeps a trace of its own, which replays that row alone`` () =
    let directory, _, _ = testing []
    use directory = directory
    let traces = TraceStore.list directory.Path None
    Assert.Equal<string list>(
        [ "doubles [1]"; "doubles [2]"; "doubles [3]"; "plain" ],
        traces |> List.map _.Header.Function.Name |> List.sort)
    let second = traces |> List.find (fun trace -> trace.Header.Function.Name = "doubles [2]")
    let replayed = nanyxIn directory.Path [ "traces"; "replay"; second.Path ]
    Assert.Equal(1, replayed.ExitCode)
    Assert.Contains("Running 1 test in", replayed.StandardOutput)
    Assert.Contains("FAIL checks.doubles [2] (input = 2, expected = 5)", replayed.StandardOutput)

[<Fact>]
let ``A test that compares a row's fields runs with the types its rows give them`` () =
    use directory = new TempDirectory()
    directory.Write "checks.nyx" "@test(#cases([(a = \"x\", b = \"y\"), (a = \"z\", b = \"z\")]))\ndef differ = { (a, b) -> assert(a != b) }\n"
    let outcome = nanyxIn directory.Path [ "test"; "checks.nyx"; "--no-traces" ]
    let output = outcome.StandardOutput.ReplaceLineEndings "\n"
    Assert.Contains("PASS checks.differ [1] (a = \"x\", b = \"y\")\nFAIL checks.differ [2] (a = \"z\", b = \"z\")", output)
    Assert.Contains("1 passed, 1 failed\n", output)
[<Fact>]
let ``A row that requires a context the test doesn't allow fails at its deferred error`` () =
    // The error was deferred over the whole def that runs the rows, which then took the context's members, and its
    // callers passed none: the WebAssembly was invalid (#3733).
    use directory = new TempDirectory()
    directory.Write "checks.nyx" "@test(#cases([{ -> println(\"row\") }]))\ndef runsRow: (() -> ()) -> () = { f -> f() }\n"
    let outcome = nanyxIn directory.Path [ "test"; "checks.nyx"; "--no-traces" ]
    let output = outcome.StandardOutput.ReplaceLineEndings "\n"
    Assert.Equal(1, outcome.ExitCode)
    Assert.DoesNotContain("Internal error", output + outcome.StandardError)
    Assert.Contains(
        "FAIL checks.runsRow [1] { -> println(\"row\") }  checks.nyx:2:1\n  checks.nyx:1:7: error NYX0201: Type mismatch: in argument 1 of 'list': Context mismatch: '[Console] () -> ()' vs '() -> ()', where only the first requires 'Console' (deferred from compile time)\n",
        output)
