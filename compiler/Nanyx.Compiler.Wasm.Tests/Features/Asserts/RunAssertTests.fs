/// `assert` at run time (#2934): nothing when its condition holds; otherwise a crash with where it is, the `assert` as
/// written, and the values in it, printed as `dbg` prints them.
module TranspilerWasmTests.Features.Asserts.RunAssert

open System.IO
open Xunit
open Transpiler.Wasm.CodeGen
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

/// The crash `outcome` stopped at, from a run up to an `assert` that fails: what it printed before, and its message from
/// where the `assert` is written, without the file's path and the stack.
let private crashOf (outcome: RunOutcome) =
    Assert.Equal(1, outcome.ExitCode)
    let error = outcome.StandardError.ReplaceLineEndings "\n"
    let start = error.IndexOf "main.nyx:"
    Assert.True(start >= 0, error)
    // The header, then for an `==` what was expected and what came back, with a caret line, and a line for each value
    // shown, `  label = value`; the stack's lines after them are left out.
    let lines = error.Substring(start + "main.nyx:".Length).Split('\n')
    let isShown (line: string) =
        line.StartsWith "  expected: " || line.StartsWith "  actual:   " || line.Trim() = "^" || (line.StartsWith "  " && line.Contains " = ")
    let shown = lines |> Array.skip 1 |> Array.takeWhile isShown
    outcome.StandardOutput, (Array.append [| lines[0] |] shown |> Array.map (fun line -> line + "\n") |> String.concat "")

/// The crash `source` stops at (see `crashOf`).
let private failing (source: string) = crashOf (runSource (normalized source))

[<Fact>]
let ``Run - an assert that holds does nothing`` () =
    runSource (normalized "assert(1 + 1 == 2)\nassert(true)\nprintln(\"done\")\n") |> assertRan "done\n"

[<Fact>]
let ``Run - a failed == shows what was expected and what came back, then each name it reads`` () =
    let source =
        """type Point = (x: int, y: int)

def scale: Point, int -> Point = { p, k -> Point(x = p.x * k, y = p.y * k + 1) }

def p = Point(x = 1, y = 2)
assert(scale(p, 2) == Point(x = 2, y = 4))
"""
    Assert.Equal(
        ("", "6:1: assert(scale(p, 2) == Point(x = 2, y = 4))\n  expected: (x = 2, y = 4)\n  actual:   (x = 2, y = 5)\n  p = (x = 1, y = 2)\n"),
        failing source)

[<Fact>]
let ``Run - a failed == of strings marks the first character that differs`` () =
    let source =
        """def clock: int -> string = { n -> "00:0{n}" }
assert(clock(5) == "0:05")
"""
    Assert.Equal(("", "2:1: assert(clock(5) == \"0:05\")\n  expected: \"0:05\"\n  actual:   \"00:05\"\n              ^\n"), failing source)

[<Fact>]
let ``Run - the caret counts characters, not bytes, and marks the end of the shorter`` () =
    Assert.Equal(
        ("", "2:1: assert(word == \"héllo!\")\n  expected: \"héllo!\"\n  actual:   \"héllo\"\n                  ^\n"),
        failing "def word = \"héllo\"\nassert(word == \"héllo!\")\n")

[<Fact>]
let ``Run - another comparison shows each side not written out in full, and no caret`` () =
    Assert.Equal(("", "2:1: assert(n * 2 < 4)\n  n * 2 = 6\n  n = 3\n"), failing "def n = 3\nassert(n * 2 < 4)\n")

[<Fact>]
let ``Run - a failed call shows the names it reads`` () =
    let source =
        """def n = 3
def isEven = { k: int -> k % 2 == 0 }
assert(isEven(n + 2))
"""
    Assert.Equal(("", "3:1: assert(isEven(n + 2))\n  n = 3\n"), failing source)

[<Fact>]
let ``Run - a failed name shows nothing more`` () =
    Assert.Equal(("", "2:1: assert(ready)\n"), failing "def ready = 1 > 2\nassert(ready)\n")

[<Fact>]
let ``Run - a failed pipe shows the names it reads, but not a lambda's parameter`` () =
    let source =
        """def xs = [1, -2]
assert(xs \list.all { x -> x > 0 })
"""
    Assert.Equal(("", "2:1: assert(xs \\list.all { x -> x > 0 })\n  xs = [1, -2]\n"), failing source)

[<Fact>]
let ``Run - a value whose type has no ToString is shown as dbg shows it`` () =
    let source =
        """type Secret = protected (code: int)

def s = Secret(code = 7)
assert(s.code == 8)
"""
    Assert.Equal(("", "4:1: assert(s.code == 8)\n  expected: 8\n  actual:   7\n  s = Secret(code = 7)\n"), failing source)

[<Fact>]
let ``Run - a side is computed once, for the condition and the message`` () =
    let source =
        """def next: [Console] () -> int = { ->
  println("computed")
  2
}

def main: [Console] () -> () = { assert(next() == 3) }

main()
"""
    Assert.Equal(("computed\n", "6:34: assert(next() == 3)\n  expected: 3\n  actual:   2\n"), failing source)

[<Fact>]
let ``Run - a failed assert in a file with CRLF line endings shows its own text and its sides'`` () =
    // The parser measures spans with the line endings made `\n`, so the text is taken from the source made so (#3040).
    let source =
        """def divide = { x, y -> x / y }

def x = 1
assert(x == 2)
"""
    use directory = new TempDirectory()
    // Named `main.nyx`, as `runSource` names its file, and written with CRLF, which `TempDirectory.Write` would undo.
    let path = Path.Combine(directory.Path, "main.nyx")
    File.WriteAllText(path, (normalized source).Replace("\n", "\r\n"))
    Assert.Equal(("", "4:1: assert(x == 2)\n  expected: 2\n  actual:   1\n"), crashOf (runFile path))

[<Fact>]
let ``A release build keeps an assert`` () =
    let wat = transpileWatWith { WasmOptions.Default with Release = true } (normalized "def n = 3\nassert(n == 4)\n")
    Assert.Contains("assert(n == 4)", wat)

[<Fact>]
let ``Run - a failed assert names its file as a crash's place does, by its name in a script and from the root in a package`` () =
    // Not by its full path, which would show the machine's directories (#2969).
    let script = runSource (normalized "def n = 3\nassert(n == 4)\n")
    Assert.StartsWith("main.nyx:2:1: assert(n == 4)\n  expected: 4\n  actual:   3\n", script.StandardError.ReplaceLineEndings "\n")
    let main = "module main\n\n@entry\ndef main = {\n  def n = 3\n  assert(n == 4)\n}\n"
    let package, _ = nanyxOnPackage [ "main.nyx", main ] [ "run"; "{package}" ]
    Assert.Equal(1, package.ExitCode)
    Assert.StartsWith("src/main.nyx:6:3: assert(n == 4)\n  expected: 4\n  actual:   3\n", package.StandardError.ReplaceLineEndings "\n")
    Assert.Contains("main (src/main.nyx:6)", package.StandardError)

[<Fact>]
let ``Run - an assert that passes a qualified function as a value shows no value for its module or type`` () =
    // `list` in `list.length` was shown as a name the condition reads, and the backend can't compile a reference to it
    // (#4019).
    let source =
        normalized """type Box = (n: int)

def Box.size: Box -> int = { b -> b.n }

assert(list.map([[1], [2, 3]], list.length) == [1, 2])
assert(list.map([Box(n = 4)], Box.size) != [5])
println("done")
"""
    runSource source |> assertRan "done\n"
    let _, crash = failing "def xs = [[1], [2, 3]]\nassert(list.map(xs, list.length) == [1, 3])\n"
    Assert.Contains("list.map(xs, list.length) == [1, 3]", crash)
    Assert.Contains("  xs = [[1], [2, 3]]\n", crash)
    Assert.DoesNotContain("  list = ", crash)
