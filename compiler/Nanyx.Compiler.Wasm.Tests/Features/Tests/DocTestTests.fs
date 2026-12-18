/// Tests in doc comments: a code block fenced ```nanyx test in a doc comment is a test of the package's test build, run
/// by `nanyx test` as a module of its own that imports the documented module, so it sees only what that exports, named
/// by what its comment documents, and reported at its line in the comment (see `DocTests`).
module TranspilerWasmTests.Features.Tests.DocTest

open Xunit
open TranspilerWasmTestHelpers

let private geometry =
    String.concat
        "\n"
        [ "--| Shapes."
          ""
          "  ```nanyx test"
          "  assert(geometry.double(1) == 2)"
          "  ```"
          "export module geometry"
          ""
          "--| Doubles `n`."
          ""
          "  ```nanyx test"
          "  assert(double(2) == 4)"
          "  ```"
          ""
          "  And negatives:"
          ""
          "  ```nanyx test"
          "  assert(double(-3) == -7)"
          "  ```"
          "export def double: int -> int = { n -> n * 2 }"
          ""
          "--| Halves `n`, which isn't a test:"
          ""
          "  ```nanyx fragment"
          "  half(8)"
          "  ```"
          "export def half: int -> int = { n -> n // 2 }"
          "" ]

/// What `nanyx test`, with `options`, did for the package whose files are `files`: its exit code, standard output and
/// standard error.
let private testing (options: string list) (files: (string * string) list) =
    use directory = testedPackage "" files
    let outcome = nanyxIn directory.Path ([ "test" ] @ options)
    outcome.ExitCode, outcome.StandardOutput.ReplaceLineEndings "\n", outcome.StandardError.ReplaceLineEndings "\n"

[<Fact>]
let ``A block fenced nanyx test in a doc comment runs as a test named by what the comment documents`` () =
    let exitCode, output, _ = testing [ "--seed"; "7" ] [ "src/geometry.nyx", geometry ]
    Assert.Equal(1, exitCode)
    let lines = output.Split('\n') |> List.ofArray
    Assert.Contains("Running 3 tests in tested", lines)
    Assert.Contains("PASS geometry.`example 1`", lines)
    Assert.Contains("PASS geometry.double.`example 1`", lines)
    Assert.Contains("FAIL geometry.double.`example 2`  src/geometry.nyx:16:3", lines)
    Assert.Contains("2 passed, 1 failed", lines)

[<Fact>]
let ``A failed assert in a doc test is reported at its line in the doc comment`` () =
    let _, output, _ = testing [] [ "src/geometry.nyx", geometry ]
    Assert.Contains("  src/geometry.nyx:17:3: assert(double(-3) == -7)\n    expected: -7\n    actual:   -6\n", output)
    Assert.Contains("    example 2 (src/geometry.nyx:17)\n", output)
    Assert.DoesNotContain("#docs", output)

[<Fact>]
let ``nanyx test --list lists the doc tests at their opening fences, and --test runs one by its name`` () =
    let exitCode, listed, _ = testing [ "--list" ] [ "src/geometry.nyx", geometry ]
    Assert.Equal(0, exitCode)
    Assert.Equal(
        "geometry.`example 1`  src/geometry.nyx:3:3\ngeometry.double.`example 1`  src/geometry.nyx:10:3\ngeometry.double.`example 2`  src/geometry.nyx:16:3\n",
        listed
    )
    let exitCode, output, _ = testing [ "--test"; "geometry.double.`example 1`" ] [ "src/geometry.nyx", geometry ]
    Assert.Equal(0, exitCode)
    Assert.Equal("Running 1 test in tested\n\nPASS geometry.double.`example 1`\n\n1 passed\n", output)

[<Fact>]
let ``A doc test sees only what its module exports, and a private name is an error at its line in the comment`` () =
    let secretive =
        "export module secretive\n\n--| One.\n\n  ```nanyx test\n  assert(one == secret)\n  ```\nexport def one: int = 1\n\ndef secret: int = 1\n"
    let exitCode, output, errors = testing [] [ "src/secretive.nyx", secretive ]
    Assert.Equal(1, exitCode)
    Assert.Contains("FAIL secretive.one.`example 1`  src/secretive.nyx:5:3", output)
    Assert.Contains("src/secretive.nyx:6:17: error NYX0104: Not exported 'secret'", output)
    // The file is named as any diagnostic's is, with the system's separators.
    assertDiagnostic "NYX0104" "Not exported 'secret'" "secretive.nyx:6:17" "'secretive' defines 'secret' but does not export it" errors
    Assert.DoesNotContain("#docs", errors)

[<Fact>]
let ``A doc test takes @test's arguments after test, and an import at the top of its block`` () =
    let marked =
        String.concat
            "\n"
            [ "export module marked"
              ""
              "--| Fails on purpose."
              ""
              "  ```nanyx test(#crashes(\"no\"))"
              "  fail()"
              "  ```"
              ""
              "  ```nanyx test"
              "  import nanyx/math as (max)"
              ""
              "  assert(max(1, 2) == 2)"
              "  ```"
              "export def fail: () -> () = { _ -> crash(\"no\") }"
              "" ]
    let exitCode, output, _ = testing [] [ "src/marked.nyx", marked ]
    Assert.Equal(0, exitCode)
    Assert.Contains("PASS marked.fail.`example 1` (crashes)\n", output)
    Assert.Contains("PASS marked.fail.`example 2`\n", output)

[<Fact>]
let ``A doc test with skip=#issue after it is not run`` () =
    let skipped =
        "export module skipped\n\n--| One.\n\n  ```nanyx test skip=#1\n  assert(one == 2)\n  ```\n\n  ```nanyx test\n  assert(one == 1)\n  ```\nexport def one: int = 1\n"
    let exitCode, output, _ = testing [] [ "src/skipped.nyx", skipped ]
    Assert.Equal(0, exitCode)
    Assert.Contains("PASS skipped.one.`example 2`\n", output)
    Assert.DoesNotContain("example 1", output)

[<Fact>]
let ``Each file of a module split across files has its doc tests`` () =
    let first = "@partial export module split\n\n--| One.\n\n  ```nanyx test\n  assert(one == 1)\n  ```\nexport def one: int = 1\n"
    let second = "@partial module split\n\n--| Two.\n\n  ```nanyx test\n  assert(two == 2)\n  ```\nexport def two: int = 2\n"
    let exitCode, output, _ = testing [] [ "src/split.one.nyx", first; "src/split.two.nyx", second ]
    Assert.Equal(0, exitCode)
    Assert.Contains("PASS split.one.`example 1`\n", output)
    Assert.Contains("PASS split.two.`example 1`\n", output)

[<Fact>]
let ``nanyx test --coverage counts what a doc test runs in its module, and lists no made-up file`` () =
    let covered = "export module covered\n\n--| One.\n\n  ```nanyx test\n  assert(one() == 1)\n  ```\nexport def one: () -> int = { _ -> 1 }\n"
    let exitCode, output, _ = testing [ "--coverage" ] [ "src/covered.nyx", covered ]
    Assert.Equal(0, exitCode)
    Assert.Contains("  src/covered.nyx  100% (1/1)", output)
    Assert.DoesNotContain("#docs", output)

/// What `nanyx test`, with `options`, did for the script `name` whose text is `source`, alone in a directory: its exit
/// code, standard output and standard error.
let private testingScript (name: string) (source: string) (options: string list) =
    use directory = new TempDirectory()
    directory.Write name source
    let outcome = nanyxIn directory.Path ([ "test" ] @ options @ [ name ])
    outcome.ExitCode, outcome.StandardOutput.ReplaceLineEndings "\n", outcome.StandardError.ReplaceLineEndings "\n"

let private adder =
    "--| This adds two numbers.\n\n  ```nanyx test\n  assert(add(2, 3) == 5)\n  ```\ndef add = { x, y -> x + y }\n\n@test\ndef `adds` = {\n  assert(add(1, 1) == 2)\n}\n"

[<Fact>]
let ``A script's doc tests run with its other tests, and see its definitions it doesn't export`` () =
    let exitCode, output, _ = testingScript "adder.nyx" adder []
    Assert.Equal(0, exitCode)
    Assert.Equal("Running 2 tests in adder.nyx\n\nPASS adder.adds\nPASS adder.add.`example 1`\n\n2 passed\n", output)

[<Fact>]
let ``A script that declares a module runs its tests and its doc tests, shown by its module`` () =
    let exitCode, output, errors = testingScript "sums.nyx" ("module adder\n\n" + adder) []
    Assert.Equal(0, exitCode)
    Assert.Equal("Running 2 tests in sums.nyx\n\nPASS adder.adds\nPASS adder.add.`example 1`\n\n2 passed\n", output)
    Assert.DoesNotContain("NYX0015", errors)

[<Fact>]
let ``A script's failing doc test is reported, and listed, at its line in the script`` () =
    let failing = adder.Replace("assert(add(2, 3) == 5)", "assert(add(2, 3) == 6)")
    let exitCode, output, _ = testingScript "adder.nyx" failing []
    Assert.Equal(1, exitCode)
    Assert.Contains("FAIL adder.add.`example 1`  adder.nyx:3:3\n  adder.nyx:4:3: assert(add(2, 3) == 6)\n", output)
    Assert.DoesNotContain("#docs", output)
    let _, listed, _ = testingScript "adder.nyx" failing [ "--list" ]
    Assert.Equal("adder.adds  adder.nyx:9:1\nadder.add.`example 1`  adder.nyx:3:3\n", listed)

[<Fact>]
let ``A doc test whose block gives back a value is NYX0310 at its fence, saying to assert it, and nothing else`` () =
    let valued = "export module valued\n\n--| Adds.\n\n  ```nanyx test\n  add(2, 3) == 5\n  ```\nexport def add: int, int -> int = { x, y -> x + y }\n"
    let exitCode, _, errors = testing [] [ "src/valued.nyx", valued ]
    Assert.Equal(1, exitCode)
    assertDiagnostic
        "NYX0310"
        "Test that isn't a test's type"
        "valued.nyx:5:3"
        "An example fenced ```nanyx test is a test, which gives back `()`, but this one gives back 'bool': check what it gives with `assert(...)`, as `assert(add(2, 3) == 5)`, or fence it ```nanyx fragment"
        errors
    Assert.DoesNotContain("NYX0201", errors)
    Assert.DoesNotContain("__doc", errors)

[<Fact>]
let ``A script's doc test can start with an import, whose names are in scope in its block`` () =
    // The import stayed in the block, where the backend can't compile one, and nanyx test crashed (#4005).
    let imports =
        "--| Adds one.\n\n  ```nanyx test\n  import nanyx/memory\n  assert(addOne(1) == 2)\n  def kept = memory { MRef.new(1) \\MRef.get }\n  assert(kept == 1)\n  ```\ndef addOne = { n: int -> n + 1 }\n"
    let exitCode, output, errors = testingScript "adder.nyx" imports []
    Assert.Equal("", errors)
    Assert.Equal(0, exitCode)
    Assert.Equal("Running 1 test in adder.nyx\n\nPASS adder.addOne.`example 1`\n\n1 passed\n", output)

[<Fact>]
let ``A test the backend can't compile is a diagnostic at its place, not a crash`` () =
    let nesting =
        "type Nest(a) = #leaf(a) | #deeper(Nest(list(a)))\n\n@test\ndef `nests` = {\n  def depth: Nest(int) -> int = { t -> 1 }\n  assert(depth(#leaf(1)) == 1)\n}\n"
    let exitCode, _, errors = testingScript "nesting.nyx" nesting []
    Assert.Equal(1, exitCode)
    Assert.Contains("error NYX0301", errors)
    Assert.Contains("nesting.nyx:", errors)
    Assert.DoesNotContain("Unhandled exception", errors)

[<Fact>]
let ``A doc test can pass a qualified function as a value`` () =
    // It was NYX0301, "a reference to 'list'", from the name the assert's message showed (#4019).
    let lengths =
        "--| The lengths of `xss`.\n\n  ```nanyx test\n  assert([[1], [2, 3]] \\list.map(list.length) == [1, 2])\n  ```\ndef lengths: list(list(int)) -> list(int) = { xss -> xss \\list.map(list.length) }\n"
    let exitCode, output, errors = testingScript "lengths.nyx" lengths []
    Assert.Equal("", errors)
    Assert.Equal(0, exitCode)
    Assert.Equal("Running 1 test in lengths.nyx\n\nPASS lengths.lengths.`example 1`\n\n1 passed\n", output)
