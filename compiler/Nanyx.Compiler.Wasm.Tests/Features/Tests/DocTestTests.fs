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
    Assert.Contains("src/secretive.nyx:6:17: error NYX0101: Unknown identifier 'secret'", output)
    // The file is named as any diagnostic's is, with the system's separators.
    assertDiagnostic "NYX0101" "Unknown identifier 'secret'" "secretive.nyx:6:17" "'secret' is not in scope" errors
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
