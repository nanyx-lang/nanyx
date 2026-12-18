/// `nanyx test --impacted`: the tests a change reaches, told from what each test last ran, as the project's
/// `.nanyx/coverage` keeps it (see `Nanyx.Runtime.CoverageStore`), and every test's coverage carried onto the code as it
/// is now. The tests count the tests a run runs, not how long it takes.
module TranspilerWasmTests.Features.Tests.Impacted

open System.IO
open System.Text.Json
open Xunit
open TranspilerWasmTestHelpers

let private shapes =
    """export module shapes

export def double: int -> int = { n -> n * 2 }

export def triple: int -> int = { n -> n * 3 }

@test
def doubles = {
  assert(double(2) == 4)
}

@test
def triples = {
  assert(triple(2) == 6)
}
"""

let private signs =
    """export module signs

export def negate: int -> int = { n -> 0 - n }

@test
def negates = {
  assert(negate(2) == 0 - 2)
}
"""

/// A package with the two modules above.
let private package () = testedPackage "" [ "src/shapes.nyx", shapes; "src/signs.nyx", signs ]

/// Each line `nanyx test --impacted --format json` wrote in `directory`, read as JSON.
let private run (directory: TempDirectory) =
    let outcome = nanyxIn directory.Path [ "test"; "--impacted"; "--format"; "json" ]
    outcome.StandardOutput.ReplaceLineEndings("\n").Split('\n', System.StringSplitOptions.RemoveEmptyEntries)
    |> Array.map (fun line -> JsonDocument.Parse(line).RootElement.Clone())
    |> List.ofArray

/// The tests a run ran, by their own names, in order.
let private ran (objects: JsonElement list) =
    objects |> List.filter (fun element -> element.GetProperty("type").GetString() = "test") |> List.map (fun test -> test.GetProperty("test").GetString()) |> List.sort

/// What `directory`'s file `path` holds once `change` is made to it.
let private change (directory: TempDirectory) (path: string) (change: string -> string) =
    directory.Write path (change (File.ReadAllText(Path.Combine(directory.Path, path))))

[<Fact>]
let ``A first run runs every test, keeps what each ran, and a run with nothing changed runs none`` () =
    use directory = package ()
    Assert.Equal<string list>([ "doubles"; "negates"; "triples" ], ran (run directory))
    Assert.True(File.Exists(Path.Combine(directory.Path, ".nanyx", "coverage", "coverage.json")))
    Assert.True(File.Exists(Path.Combine(directory.Path, ".nanyx", "coverage", ".gitignore")))
    let again = run directory
    Assert.Equal<string list>([], ran again)
    let start = again |> List.find (fun element -> element.GetProperty("type").GetString() = "start")
    Assert.Equal(3, start.GetProperty("notImpacted").GetInt32())

[<Fact>]
let ``Changing a function runs again only the tests that ran it, and changing a test only that test`` () =
    use directory = package ()
    run directory |> ignore
    change directory "src/shapes.nyx" (fun text -> text.Replace("n * 3", "n + n + n"))
    Assert.Equal<string list>([ "triples" ], ran (run directory))
    change directory "src/shapes.nyx" (fun text -> text.Replace("assert(double(2) == 4)", "assert(double(3) == 6)"))
    Assert.Equal<string list>([ "doubles" ], ran (run directory))

[<Fact>]
let ``A change to a file other than to a function runs again every test that ran in it, and no other`` () =
    use directory = package ()
    run directory |> ignore
    change directory "src/shapes.nyx" (fun text -> text.Replace("export def double", "export type Size = int\n\nexport def double"))
    Assert.Equal<string list>([ "doubles"; "triples" ], ran (run directory))

[<Fact>]
let ``A new test runs, and a change to the manifest runs every test`` () =
    use directory = package ()
    run directory |> ignore
    change directory "src/signs.nyx" (fun text -> text + "\n@test\ndef `negates twice` = {\n  assert(negate(negate(2)) == 2)\n}\n")
    Assert.Equal<string list>([ "negates twice" ], ran (run directory))
    change directory "tested.nyxp" (fun text -> text.Replace("\"0.1.0\"", "\"0.1.1\""))
    Assert.Equal<string list>([ "doubles"; "negates"; "negates twice"; "triples" ], ran (run directory))

[<Fact>]
let ``The coverage of a test that didn't run again moves with its code, and where it failed with it`` () =
    use directory = package ()
    change directory "src/shapes.nyx" (fun text -> text.Replace("assert(triple(2) == 6)", "assert(triple(2) == 7)"))
    run directory |> ignore
    // Lines above the functions move them down; no function changes, so no test runs.
    change directory "src/shapes.nyx" (fun text -> text.Replace("export module shapes\n", "export module shapes\n\n-- Shapes.\n"))
    let objects = run directory
    Assert.Equal<string list>([], ran objects)
    let points =
        objects
        |> List.find (fun element -> element.GetProperty("type").GetString() = "points")
        |> fun element -> element.GetProperty("files").EnumerateArray() |> Seq.find (fun file -> file.GetProperty("file").GetString() = "src/shapes.nyx")
        |> fun file -> file.GetProperty("points").EnumerateArray() |> Seq.map (fun point -> point.EnumerateArray() |> Seq.map _.GetInt32() |> List.ofSeq) |> List.ofSeq
    let coverage = objects |> List.find (fun element -> element.GetProperty("type").GetString() = "coverage")
    let entry name = coverage.GetProperty("tests").EnumerateArray() |> Seq.find (fun test -> test.GetProperty("name").GetString() = $"shapes.{name}")
    let linesRan name =
        (entry name).GetProperty("covered").GetProperty("src/shapes.nyx").EnumerateArray() |> Seq.map (fun index -> points.[index.GetInt32()].[0]) |> Set.ofSeq
    // `double`'s body, at line 5 now, and the test's assert, at line 11.
    Assert.Equal<Set<int>>(set [ 5; 11 ], linesRan "doubles")
    let triples = entry "triples"
    Assert.Equal("failed", triples.GetProperty("outcome").GetString())
    let failedAt = triples.GetProperty "failedAt"
    Assert.Equal((16, 3), (failedAt.GetProperty("line").GetInt32(), failedAt.GetProperty("column").GetInt32()))
    Assert.Contains("assert(triple(2) == 7)", failedAt.GetProperty("message").GetString())

[<Fact>]
let ``A run in CI keeps nothing, and runs every test`` () =
    use directory = package ()
    let outcome = nanyxInWithVariables directory.Path [ "CI", "true" ] [ "test"; "--impacted" ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.False(Directory.Exists(Path.Combine(directory.Path, ".nanyx", "coverage")))
    Assert.Contains("Running 3 tests in tested\n", outcome.StandardOutput.ReplaceLineEndings("\n"))

[<Fact>]
let ``Across a project each package runs the tests a change reaches, and a change to a dependency reaches its dependents`` () =
    use directory = new TempDirectory()
    directory.Write "util/util.nyxp" "(package = (name = \"acme.util\", version = \"0.1.0\"))\n"
    directory.Write "util/strings.nyx" "export module strings\n\nexport def shout = { s: string -> s ++ \"!\" }\n\n@test\ndef `shouts` = {\n  assert(shout(\"a\") == \"a!\")\n}\n"
    directory.Write "app/app.nyxp" "(\n  package = (name = \"app\", version = \"0.1.0\")\n  dependencies = [(package = \"acme.util\", from = #path(\"../util\"))]\n)\n"
    directory.Write "app/main.nyx" "export module main\n\nimport acme.util/strings\n\ndef greet = { name: string -> shout(\"hi {name}\") }\n\n@test\ndef `greets` = {\n  assert(greet(\"ada\") == \"hi ada!\")\n}\n"
    directory.Write "acme.nyxproj" "project = (name = \"acme\")\npackages = [\"app\", \"util\"]\n"
    let tested () = (nanyxIn directory.Path [ "test"; "--impacted" ]).StandardOutput.ReplaceLineEndings "\n"
    let first = tested ()
    Assert.Contains("Running 1 test in acme.util\n", first)
    Assert.Contains("Running 1 test in app\n", first)
    let again = tested ()
    Assert.Contains("Running 0 tests in acme.util, and not 1 other test, which no change reaches\n", again)
    Assert.Contains("Running 0 tests in app, and not 1 other test, which no change reaches\n", again)
    change directory "app/main.nyx" (fun text -> text.Replace("shout(\"hi {name}\")", "shout(\"hi \" ++ name)"))
    let afterApp = tested ()
    Assert.Contains("Running 0 tests in acme.util,", afterApp)
    Assert.Contains("Running 1 test in app\n", afterApp)
    change directory "util/strings.nyx" (fun text -> text.Replace("s ++ \"!\"", "\"{s}!\""))
    let afterUtil = tested ()
    Assert.Contains("Running 1 test in acme.util\n", afterUtil)
    Assert.Contains("Running 1 test in app\n", afterUtil)

[<Fact>]
let ``A run stopped part way keeps what the tests that ended ran, so a fix runs them again`` () =
    // A watch stops a run when a file changes. The red results of the tests that ended are shown, so what they ran is
    // kept: otherwise, once the bug that failed them is fixed, the code is as the store last had it, and they don't run.
    use directory = new TempDirectory()
    directory.Write
        "checks.nyx"
        "::install nanyx.fs\n\nimport (\n  nanyx.fs/file as file\n  nanyx.fs/path as path\n)\n\ndef double: int -> int = { n -> n * 2 }\n\ndef spin: int -> int = { n -> spin(n + 1) }\n\n@test\ndef doubles = {\n  assert(double(2) == 4)\n}\n\n@test(#io)\ndef `never ends` = {\n  assert(file.write(path.of(\"started.txt\"), \"started\") == #ok)\n  assert(spin(0) == 0)\n}\n"
    let impacted () =
        (nanyxIn directory.Path [ "test"; "--impacted"; "--list"; "checks.nyx" ]).StandardOutput.ReplaceLineEndings "\n"
    // A first run, that `doubles` ends, and then the test after it is started, which ends `doubles`'s run.
    use stop = new System.Threading.CancellationTokenSource()
    let running = System.Threading.Tasks.Task.Run(fun () -> nanyxInStopping stop.Token directory.Path [ "test"; "--impacted"; "--timeout"; "120"; "checks.nyx" ])
    let started = Path.Combine(directory.Path, "started.txt")
    let deadline = System.DateTime.UtcNow.AddMinutes 3.0
    while not (File.Exists started) && System.DateTime.UtcNow < deadline do
        System.Threading.Thread.Sleep 50
    Assert.True(File.Exists started, "the second test never started")
    stop.Cancel()
    running.Wait()
    Assert.DoesNotContain("checks.doubles", impacted ())
    Assert.Contains("checks.`never ends`", impacted ())
    // A bug in `double`, which `doubles` ran, reaches it again.
    change directory "checks.nyx" (fun text -> text.Replace("n * 2", "n * 3"))
    Assert.Contains("checks.doubles", impacted ())
