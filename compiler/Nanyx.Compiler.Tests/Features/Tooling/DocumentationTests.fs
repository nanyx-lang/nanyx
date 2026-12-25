module Nanyx.Compiler.Tests.Features.Tooling.Documentation

open System
open System.IO
open Xunit
open NyxCompiler
open Parser.Program
open Nanyx.Compiler.Tests.TestSupport

/// A link target that names the file and the line, so a test can tell where a link goes.
let private linkTo = Func<SourceSpan, string>(fun span -> $"{Path.GetFileName span.File}:{span.StartLine + 1}")

/// The doc comment of the symbol named `name` in `result`, the compile of `source` as the file `file`, as Markdown:
/// a file's own before the standard library's of that name.
let private docsOf (file: string) (source: string) (result: CompileResult) (name: string) =
    let typed = result.Typed.Value
    let symbol =
        typed.Symbols
        |> Map.values
        |> Seq.filter (fun symbol -> symbol.Name = name)
        |> Seq.sortBy (fun symbol -> not (Path.IsPathRooted symbol.Declaration.File))
        |> Seq.head
    let reader = Documentation.Reader(file, result, source.Length, linkTo)
    reader.ForSymbol symbol

[<Fact>]
let ``A def's doc comment is found by its symbol, with links to names in scope`` () =
    let source =
        """--| One more than `n`.

  See [`dec`] and [`missing`].
def inc = { n -> n + 1 }

def dec = { n -> n - 1 }
def two = inc(1)
"""
    let result = Compiler.compileSource "main.nyx" source
    Assert.Equal(Some "One more than `n`.\n\nSee [`dec`](main.nyx:6) and `missing`.", docsOf (Path.GetFullPath "main.nyx") source result "inc")
    Assert.Equal(None, docsOf (Path.GetFullPath "main.nyx") source result "dec")

let private doubling =
    """--| Doubles `n`. See [`half`].
export def double = { n -> n * 2 }

def half = { n -> n // 2 }
"""

[<Fact>]
let ``The doc comment of a def in an imported file is recorded when it is checked, with links to its own names`` () =
    withTempDir (fun dir ->
        File.WriteAllText(Path.Combine(dir, "mod.nyx"), doubling)
        let mainPath = Path.Combine(dir, "main.nyx")
        let source = withFinalNewline """import "./mod.nyx" as m
def four = m.double(2)"""
        File.WriteAllText(mainPath, source)
        let result = Compiler.compileFile mainPath
        // Not read from the file again.
        File.Delete(Path.Combine(dir, "mod.nyx"))
        Assert.Equal(Some "Doubles `n`. See [`half`](mod.nyx:4).", docsOf mainPath source result "double"))

[<Fact>]
let ``A type's and a context member's doc comments are found by their symbols`` () =
    let source =
        """--| A point.
type Point = (x: int, y: int)

--| Things that count.
context Counter = (
  --| The next number.
  next: int -> int
)

def origin = Point(x = 0, y = 0)
def counted: [Counter] int -> int = { n -> next(n) }
"""
    let result = Compiler.compileSource "types.nyx" source
    let file = Path.GetFullPath "types.nyx"
    Assert.Equal(Some "A point.", docsOf file source result "Point")
    Assert.Equal(Some "Things that count.", docsOf file source result "Counter")
    Assert.Equal(Some "The next number.", docsOf file source result "next")

[<Fact>]
let ``A link to a reserved name of the standard library's is never made`` () =
    let written =
        """--| Compares as [`__equals`] does, unlike [`same`].
def same = { a, b -> a == b }
def h = int.hash(3)
"""
    let source = written.ReplaceLineEndings "\n"
    let result = Compiler.compileSource "main.nyx" source
    let file = Path.GetFullPath "main.nyx"
    Assert.Equal(Some "Compares as `__equals` does, unlike [`same`](main.nyx:2).", docsOf file source result "same")
    // Nor does a standard-library definition's doc comment mention one.
    let hash = docsOf file source result "int.hash"
    Assert.True(hash.IsSome)
    Assert.DoesNotContain(ReservedNames.prefix, hash.Value)

[<Fact>]
let ``A standard-library definition's doc comment is found by its symbol`` () =
    let source = "def lengths = list.map([[1], [2, 3]], list.length)\n"
    let result = Compiler.compileSource "main.nyx" source
    Assert.Equal(
        Some "`f` applied to each element, in order. Stack-safe: it works on a list of any length.",
        docsOf (Path.GetFullPath "main.nyx") source result "list.map")

[<Fact>]
let ``A field's and a tag's doc comments are found by the type whose definition declares them`` () =
    let source =
        """type Shape =
  --| Round, of radius [`unit`].
  | #circle(float)
  | #square(float)

type Size = (
  --| How far across.
  width: float
)

type Other =
  --| Also round.
  | #circle(int)
  | #oval

def unit = 1.0
def shape: Shape = #circle(unit)
def size = Size(width = 2.0)
"""
    let source = source.ReplaceLineEndings "\n"
    let result = Compiler.compileSource "parts.nyx" source
    let typed = result.Typed.Value
    let reader = Documentation.Reader(Path.GetFullPath "parts.nyx", result, source.Length, linkTo)
    let typeOf name = typed.Symbols |> Map.values |> Seq.find (fun symbol -> symbol.Name = name) |> fun symbol -> typed.SymbolTypes |> Map.tryFind symbol.Id
    Assert.Equal(Some "Round, of radius [`unit`](parts.nyx:16).", reader.ForPart("circle", typeOf "shape"))
    Assert.Equal(Some "How far across.", reader.ForPart("width", typeOf "size"))
    // A tag two types document is found only by its type.
    Assert.Equal(None, reader.ForPart("circle", None))
    Assert.Equal(None, reader.ForPart("square", typeOf "shape"))