/// `nanyx test --coverage`: which places of the project's own files each test runs, its coverage points (see the
/// backend's `Coverage`), recorded as a store to a byte of the module's memory at each, and read once each test ends.
module TranspilerWasmTests.Features.Tests.Coverage

open System.IO
open System.Text.Json
open Xunit
open Nanyx.Runtime.Recording
open TranspilerWasmTestHelpers

/// A module with a match, an if, a lambda, a function no test calls and a function nothing calls, and tests that each
/// take one way through them.
let private shapes =
    """export module shapes

export def describe: int -> string = { n ->
  match n
    | 0 -> "none"
    | _ -> "some"
}

export def sign: int -> int = { n ->
  if n < 0 then 0 - 1 else 1
}

export def doubled: list(int) -> list(int) = { xs ->
  xs \map({ x -> x * 2 })
}

export def untested: int -> int = { n ->
  def m = n + 1
  m * 2
}

def unused: int -> int = { n -> n - 1 }

@test
def `describes none` = {
  assert(describe(0) == "none")
}

@test
def `signs a negative number` = {
  assert(sign(0 - 3) == 0 - 1)
}

@test
def `doubles each` = {
  assert(doubled([1, 2]) == [2, 4])
}
"""

/// What `nanyx test --coverage --format json`, with `options`, wrote for the package whose files are `files`: its exit
/// code and each line it wrote, read as JSON.
let private jsonOf (options: string list) (files: (string * string) list) =
    use directory = testedPackage "" files
    let outcome = nanyxIn directory.Path ([ "test"; "--coverage"; "--no-traces"; "--format"; "json" ] @ options)
    let objects =
        outcome.StandardOutput.ReplaceLineEndings("\n").Split('\n', System.StringSplitOptions.RemoveEmptyEntries)
        |> Array.map (fun line -> JsonDocument.Parse(line).RootElement.Clone())
        |> List.ofArray
    outcome.ExitCode, objects

let private text (element: JsonElement) (name: string) = element.GetProperty(name).GetString()
let private typed (kind: string) (objects: JsonElement list) = objects |> List.filter (fun element -> text element "type" = kind)

/// Each point of `file`, as `points` lists it: its line, column, end line and end column.
let private pointsOf (file: string) (objects: JsonElement list) =
    let points = typed "points" objects |> List.exactlyOne
    points.GetProperty("files").EnumerateArray()
    |> Seq.find (fun each -> text each "file" = file)
    |> fun each -> each.GetProperty("points").EnumerateArray() |> Seq.map (fun point -> point.EnumerateArray() |> Seq.map _.GetInt32() |> List.ofSeq) |> List.ofSeq

/// The numbers of the points of `file` the test named `name` ran.
let private coveredBy (name: string) (file: string) (objects: JsonElement list) =
    let test = typed "test" objects |> List.find (fun element -> text element "test" = name)
    match test.GetProperty("covered").TryGetProperty file with
    | true, numbers -> numbers.EnumerateArray() |> Seq.map _.GetInt32() |> Set.ofSeq
    | _ -> Set.empty

/// The number of the point of `points` that starts at `line` and `column`.
let private pointAt (line: int) (column: int) (points: int list list) =
    points |> List.findIndex (fun point -> point.[0] = line && point.[1] = column)

[<Fact>]
let ``The points are listed after start, each where it is written, and each test gives those it ran`` () =
    let exitCode, objects = jsonOf [] [ "src/shapes.nyx", shapes ]
    Assert.Equal(0, exitCode)
    Assert.Equal<string list>([ "start"; "points"; "test"; "test"; "test"; "coverage"; "summary" ], objects |> List.map (fun element -> text element "type"))
    let points = pointsOf "src/shapes.nyx" objects
    // Each arm of the match, from its value to just after its end.
    Assert.Equal<int list>([ 5; 12; 5; 18 ], points.[pointAt 5 12 points])
    let none, some = pointAt 5 12 points, pointAt 6 12 points
    let negative, positive = pointAt 10 17 points, pointAt 10 28 points
    let describes = coveredBy "describes none" "src/shapes.nyx" objects
    Assert.Contains(none, describes)
    Assert.DoesNotContain(some, describes)
    Assert.DoesNotContain(negative, describes)
    let signs = coveredBy "signs a negative number" "src/shapes.nyx" objects
    Assert.Contains(negative, signs)
    Assert.DoesNotContain(positive, signs)
    // A lambda's body is a point, run by the test that maps with it.
    Assert.Contains(pointAt 14 18 points, coveredBy "doubles each" "src/shapes.nyx" objects)

[<Fact>]
let ``A function no test runs has points that none ran, and so does one the build leaves out as nothing calls it`` () =
    let _, objects = jsonOf [] [ "src/shapes.nyx", shapes ]
    let points = pointsOf "src/shapes.nyx" objects
    let ranByAny = typed "test" objects |> List.map (fun test -> coveredBy (text test "test") "src/shapes.nyx" objects) |> Set.unionMany
    // `untested`'s statements, and `unused`'s body, which the build doesn't have.
    for line, column in [ 18, 3; 19, 3; 22, 33 ] do
        Assert.DoesNotContain(pointAt line column points, ranByAny)

[<Fact>]
let ``A point in a value an assert shows is listed once, and run`` () =
    // An assert keeps one node in its condition and among the values its message shows.
    let _, objects = jsonOf [] [ "src/shapes.nyx", shapes.Replace("assert(doubled([1, 2]) == [2, 4])", "assert([1, 2] \\map({ x -> x + 1 }) == [2, 3])") ]
    let points = pointsOf "src/shapes.nyx" objects
    Assert.Equal(1, points |> List.filter (fun point -> point.[0] = 36 && point.[1] = 29) |> List.length)
    Assert.Contains(pointAt 36 29 points, coveredBy "doubles each" "src/shapes.nyx" objects)

/// A module whose tests fail: at an assert, in a function the test calls, and by running out of time.
let private failing =
    """export module failing

export def remainder: int, int -> int = { a, b ->
  a % b
}

export def spin: int -> int = { n ->
  spin(n + 1)
}

@test
def `asserts wrongly` = {
  assert(remainder(5, 3) == 1)
}

@test
def `divides by zero` = {
  assert(remainder(1, 0) == 0)
}

@test
def `never ends` = {
  assert(spin(0) == 0)
}

@test
def passes = {
  assert(remainder(5, 3) == 2)
}
"""

[<Fact>]
let ``A failing test says where it failed: at the assert, in the frame of its own code it trapped in, or at the last point it ran`` () =
    let exitCode, objects = jsonOf [ "--timeout"; "0.5" ] [ "src/failing.nyx", failing ]
    Assert.Equal(1, exitCode)
    let failedAt name =
        let test = typed "test" objects |> List.find (fun element -> text element "test" = name)
        match test.TryGetProperty "failedAt" with
        | true, place -> Some(text place "file", place.GetProperty("line").GetInt32())
        | _ -> None
    Assert.Equal(Some("src/failing.nyx", 13), failedAt "asserts wrongly")
    Assert.Equal(Some("src/failing.nyx", 4), failedAt "divides by zero")
    Assert.Equal(Some("src/failing.nyx", 8), failedAt "never ends")
    Assert.Equal(None, failedAt "passes")

[<Fact>]
let ``The text report ends with how many of each file's points the tests ran`` () =
    use directory = testedPackage "" [ "src/shapes.nyx", shapes ]
    let outcome = nanyxIn directory.Path [ "test"; "--coverage"; "--no-traces" ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.Matches(@"Coverage: \d+% of \d+ points run\n  src/shapes.nyx  +\d+% \(\d+/\d+\)\n$", outcome.StandardOutput.ReplaceLineEndings("\n"))

[<Fact>]
let ``A run with coverage keeps each test's trace, as a run without does`` () =
    // A point calls nothing outside the test, so its trace holds the calls a run without coverage makes.
    use directory = new TempDirectory()
    directory.Write "checks.nyx" "@test(#io)\ndef `reads the greeting` = {\n  assert(variable(\"GREETING\") == #some(\"hello\"))\n}\n"
    let outcome = nanyxInWithVariables directory.Path [ "GREETING", "hello" ] [ "test"; "--coverage"; "checks.nyx" ]
    Assert.Equal(0, outcome.ExitCode)
    let stored = TraceStore.list directory.Path None |> List.exactlyOne
    match TraceFile.read (File.ReadAllBytes stored.Path) with
    | Ok trace -> Assert.Equal(Ended 0, List.last trace.Entries)
    | Error error -> failwith $"%A{error}"
    let replayed = nanyxInWithVariables directory.Path [] [ "traces"; "replay"; stored.Path ]
    Assert.Equal(0, replayed.ExitCode)

[<Fact>]
let ``--coverage and --debug can't be given together`` () =
    use directory = testedPackage "" [ "src/shapes.nyx", shapes ]
    let outcome = nanyxProcessIn directory.Path [ "test"; "--coverage"; "--debug" ]
    Assert.Equal(2, outcome.ExitCode)
    Assert.Contains("--coverage or --debug", outcome.StandardError)

/// A loop that branches on each element, as a module of `file`.
let private loop =
    """def classify: int -> int = { n ->
  list.init(n, { i -> i }) \fold(0, { total, i ->
    match i % 3
      | 0 -> total + 1
      | _ -> if i % 2 == 0 then total + 2 else total
  })
}
"""

[<Fact>]
let ``A build without coverage has none of its block, and a build with it calls nothing outside it`` () =
    use directory = new TempDirectory()
    directory.Write "loop.nyx" loop
    let file = Path.Combine(directory.Path, "loop.nyx")
    let plain = transpileWatFileWith Transpiler.Wasm.Backend.WasmOptions.Default file
    Assert.DoesNotContain(Transpiler.Wasm.CoverageMarks.block, plain)
    let covered = transpileWatFileWith { Transpiler.Wasm.Backend.WasmOptions.Default with CoverageIn = [ file ] } file
    Assert.Contains($"""(export "{Transpiler.Wasm.CoverageMarks.Exports.block}" """, covered)
    Assert.DoesNotContain("(import", covered.Replace("(import \"wasi_snapshot_preview1\"", ""))
    // The runner reads the exports by the names the backend gives them.
    Assert.Equal(Transpiler.Wasm.CoverageMarks.Exports.block, Nanyx.Runtime.WasmTester.CoverageExports.block)
    Assert.Equal(Transpiler.Wasm.CoverageMarks.Exports.size, Nanyx.Runtime.WasmTester.CoverageExports.size)
    Assert.Equal(Transpiler.Wasm.CoverageMarks.Exports.lastPoint, Nanyx.Runtime.WasmTester.CoverageExports.lastPoint)

[<Fact>]
let ``Recording coverage adds a store at each point a loop runs, and leaves the rest of its work as it was`` () =
    use directory = new TempDirectory()
    directory.Write "loop.nyx" loop
    let file = Path.Combine(directory.Path, "loop.nyx")
    let work (options: Transpiler.Wasm.Backend.WasmOptions) =
        use program = instantiateWat (transpileWatFileWith options file) []
        program.Work("classify", 3000)
    let plain = work checkedOptions
    let covered = work { checkedOptions with CoverageIn = [ file ] }
    // Each of the 3,000 elements runs its lambda's body, an arm and, for two in three, a branch: about 2.7 points, at
    // five instructions each.
    let perPoint = float (covered - plain) / (3000.0 * 8.0 / 3.0)
    Assert.True(perPoint > 3.0 && perPoint < 8.0, $"plain: {plain}, with coverage: {covered}, {perPoint:F1} more for each point run")

[<Fact>]
let ``A module whose points are all it keeps in memory has a memory for them`` () =
    use directory = new TempDirectory()
    directory.Write "double.nyx" "def double: int -> int = { x -> x * 2 }\n"
    let file = Path.Combine(directory.Path, "double.nyx")
    use program = instantiateWat (transpileWatFileWith { Transpiler.Wasm.Backend.WasmOptions.Default with CoverageIn = [ file ] } file) []
    Assert.Equal(8, program.Call("double", 4))

[<Fact>]
let ``A block the compiler made up has no points, so a call at the end of a lambda whose result is annotated stays a tail call`` () =
    // The annotated result is a def of the made-up `__result` that the body gives back (see `LambdaResultSyntax`).
    let source =
        "export module counting\n\nexport def countdown = { (n: int), (acc: int): int -> if n == 0 then acc else countdown(n - 1, acc + 1) }\n\n@test\ndef `counts down a million` = {\n  assert(countdown(1000000, 0) == 1000000)\n}\n"
    let exitCode, objects = jsonOf [] [ "src/counting.nyx", source ]
    Assert.Equal(0, exitCode)
    let points = pointsOf "src/counting.nyx" objects
    Assert.Contains(pointAt 3 79 points, coveredBy "counts down a million" "src/counting.nyx" objects)
