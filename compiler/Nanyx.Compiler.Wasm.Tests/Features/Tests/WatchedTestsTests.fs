[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Tests.WatchedTests

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

// `nanyx test --watch` runs, after its first run, only the tests the change reaches: the backend stamps each test with
// the last build that changed a function it can reach (`TestChanges`), and the command leaves out a test that passed
// with the stamp it has now (`WatchedTests`).

let private geometry (double: string) (unused: string) =
    $"export module geometry\n\nexport def add: int, int -> int = {{ a, b -> a + b }}\n\ndef double: int -> int = {{ n -> {double} }}\n\ndef unused: int -> int = {{ n -> {unused} }}\n\n@test\ndef `doubles` = {{\n  assert(double(2) == 4)\n}}\n"

let private geometryTests (add: string) =
    $"module geometry.tests\n\nimport geometry as (add)\n\n@test\ndef `adds up` = {{\n  assert({add} == 3)\n}}\n"

/// What each run of the tests of the package in `directory` wrote, as a watch runs them one after another in a process
/// that keeps its builds: the first as the package is, and one after each of `changes` is made.
let private runsAfter (directory: TempDirectory) (changes: (unit -> unit) list) : string list =
    let watched = WatchedTests()
    let keeping (kept: bool) =
        LowerCache.Enabled <- kept
        InlineCache.Enabled <- kept
        EmitCache.Enabled <- kept
        LastBuild.Enabled <- kept
    let run () =
        let outcome = inProcess directory.Path "" [] (fun shell -> CliCommands.TestIn(shell, [||], seed = "1", noTraces = true, watched = watched))
        outcome.StandardOutput.ReplaceLineEndings "\n"
    keeping true
    try
        run () :: (changes |> List.map (fun change -> change (); run ()))
    finally
        keeping false

/// The first line of a run's report, which says how many tests run, and each test that ran, passed or failed.
let private ran (output: string) =
    output.Split('\n')
    |> Array.filter (fun line -> line.StartsWith "Running " || line.StartsWith "PASS " || line.StartsWith "FAIL ")
    // A failing test's line goes on to say where it is written.
    |> Array.map (fun line -> if line.StartsWith "FAIL " && line.Contains "  " then line.Substring(0, line.IndexOf "  ") else line)
    |> List.ofArray

/// Asserts that runs wrote the lines `expected`, each run's apart, and shows the runs where they differ.
let private assertRan (expected: string list list) (runs: string list) =
    let shown (lines: string list list) = lines |> List.map (String.concat "\n") |> String.concat "\n\n"
    Assert.Equal(shown expected, shown (runs |> List.map ran))

let private geometryPackage () =
    testedPackage "tests/**/*.nyx" [ "src/geometry.nyx", geometry "n * 2" "n"; "tests/geometry_tests.nyx", geometryTests "add(1, 2)" ]

[<Fact>]
let ``Watched tests - after an edit to a function, only the tests that reach it run, in its module or another`` () =
    use directory = geometryPackage ()
    let runs =
        runsAfter
            directory
            [ fun () -> directory.Write "src/geometry.nyx" (geometry "n + n" "n")
              fun () -> directory.Write "src/geometry.nyx" ((geometry "n + n" "n").Replace("a + b", "b + a")) ]
    assertRan
        [ [ "Running 2 tests in tested"; "PASS geometry.doubles"; "PASS geometry.tests.`adds up`" ]
          [ "Running 1 test in tested, and not 1 other test, which no change reaches"; "PASS geometry.doubles" ]
          [ "Running 1 test in tested, and not 1 other test, which no change reaches"; "PASS geometry.tests.`adds up`" ] ]
        runs

[<Fact>]
let ``Watched tests - an edit that reaches no test runs none: a comment, and a function no test calls`` () =
    use directory = geometryPackage ()
    let runs =
        runsAfter
            directory
            [ fun () -> directory.Write "src/geometry.nyx" (geometry "n * 2" "n" + "\n-- A comment.\n")
              fun () -> directory.Write "src/geometry.nyx" (geometry "n * 2" "n - 1") ]
    let none = [ "Running 0 tests in tested, and not 2 other tests, which no change reaches" ]
    assertRan [ none; none ] (List.tail runs)
    Assert.All(runs |> List.tail, fun output -> Assert.EndsWith("\n0 passed\n", output))

[<Fact>]
let ``Watched tests - a test that failed runs again after every change, until it passes`` () =
    use directory = geometryPackage ()
    let runs =
        runsAfter
            directory
            [ fun () -> directory.Write "src/geometry.nyx" (geometry "n * 3" "n")
              fun () -> directory.Write "src/geometry.nyx" (geometry "n * 3" "n + 1")
              fun () -> directory.Write "tests/geometry_tests.nyx" (geometryTests "add(2, 1)")
              fun () -> directory.Write "src/geometry.nyx" (geometry "n * 3" "n + 2")
              fun () -> directory.Write "src/geometry.nyx" (geometry "n * 2" "n + 2")
              fun () -> directory.Write "src/geometry.nyx" (geometry "n * 2" "n + 3") ]
    assertRan
        [ [ "Running 1 test in tested, and not 1 other test, which no change reaches"; "FAIL geometry.doubles" ]
          // Nothing reaches it, and it runs, so that the run says what fails.
          [ "Running 1 test in tested, and not 1 other test, which no change reaches"; "FAIL geometry.doubles" ]
          [ "Running 2 tests in tested"; "FAIL geometry.doubles"; "PASS geometry.tests.`adds up`" ]
          [ "Running 1 test in tested, and not 1 other test, which no change reaches"; "FAIL geometry.doubles" ]
          [ "Running 1 test in tested, and not 1 other test, which no change reaches"; "PASS geometry.doubles" ]
          [ "Running 0 tests in tested, and not 2 other tests, which no change reaches" ] ]
        (runs |> List.tail)

/// A module whose tests reach `scale` through a closure, `limit`, a value built once, and a row of `rows`.
let private reaching (scale: string) (limit: string) (rows: string) =
    $"""export module reaching

def scale: int -> int = {{ n -> {scale} }}

def limit = {limit}

def rows = [
  | input | expected |
{rows}
]

@test
def `scales each` = {{
  assert(([1, 2] \ list.map({{ n -> scale(n) }})) == [3, 6])
}}

@test
def `is under the limit` = {{
  assert(5 < limit)
}}

@test(#cases(rows))
def `adds one` = {{ (input, expected) ->
  assert(input + 1 == expected)
}}

@test
def `stands alone` = {{
  assert(1 + 1 == 2)
}}
"""

[<Fact>]
let ``Watched tests - a change reaches a test through a closure, a top-level value and its rows`` () =
    let rows = "  | 1     | 2        |\n  | 2     | 3        |"
    use directory = testedPackage "" [ "src/reaching.nyx", reaching "n * 3" "10" rows ]
    let runs =
        runsAfter
            directory
            [ fun () -> directory.Write "src/reaching.nyx" (reaching "3 * n" "10" rows)
              fun () -> directory.Write "src/reaching.nyx" (reaching "3 * n" "11" rows)
              fun () -> directory.Write "src/reaching.nyx" (reaching "3 * n" "11" (rows.Replace("| 2     | 3        |", "| 3     | 4        |"))) ]
    let others (count: int) = $"and not {count} other tests, which no change reaches"
    assertRan
        [ [ $"Running 1 test in tested, {others 4}"; "PASS reaching.`scales each`" ]
          [ $"Running 1 test in tested, {others 4}"; "PASS reaching.`is under the limit`" ]
          [ $"Running 2 tests in tested, {others 3}"; "PASS reaching.`adds one` [1] (input = 1, expected = 2)"; "PASS reaching.`adds one` [2] (input = 3, expected = 4)" ] ]
        (runs |> List.tail)

[<Fact>]
let ``Watched tests - a new test runs, and the tests beside it don't`` () =
    use directory = geometryPackage ()
    let added = geometry "n * 2" "n" + "\n@test\ndef `adds` = {\n  assert(add(1, 1) == 2)\n}\n"
    let runs = runsAfter directory [ fun () -> directory.Write "src/geometry.nyx" added ]
    Assert.Equal<string list>(
        [ "Running 1 test in tested, and not 2 other tests, which no change reaches"; "PASS geometry.adds" ],
        ran runs.[1])

[<Fact>]
let ``Watched tests - a test marked #io is always due, and so is one that hasn't passed with the stamp it has`` () =
    let watched = WatchedTests()
    Assert.True(watched.Due("tested", "geometry.doubles", 1L, false))
    watched.Ran("tested", "geometry.doubles", 1L, true)
    Assert.False(watched.Due("tested", "geometry.doubles", 1L, false))
    Assert.True(watched.Due("tested", "geometry.doubles", 1L, true))
    Assert.True(watched.Due("tested", "geometry.doubles", 2L, false))
    Assert.True(watched.Due("other", "geometry.doubles", 1L, false))
    watched.Ran("tested", "geometry.doubles", 2L, false)
    Assert.True(watched.Due("tested", "geometry.doubles", 2L, false))
