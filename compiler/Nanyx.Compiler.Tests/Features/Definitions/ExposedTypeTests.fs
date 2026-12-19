module Nanyx.Compiler.Tests.Features.Definitions.ExposedTypes

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The diagnostics compiling `source` gives: each one's code and the text it is reported at.
let private codesAt (source: string) =
    (Compiler.compile source).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, textAt source (spanOf diagnostic))

/// A `module counters =` block whose `Counter` is declared `declared`, with definitions attached to it that export it.
let private counters (declared: string) =
    normalized $"""module counters =
  {declared}

  export def Counter.zero: Counter = Counter(0)
  export def Counter.next: Counter -> Counter = {{ c -> Counter.zero }}
  def Counter.reset: Counter -> Counter = {{ c -> Counter.zero }}
"""

let private exposed = DiagnosticCodes.ExposedUnexportedType.Code

[<Fact>]
let ``An exported definition whose signature names a private type its module doesn't export is an error at the name`` () =
    let source = counters "type Counter = private int"
    Assert.Equal<(string * string) list>([ exposed, "Counter"; exposed, "Counter" ], codesAt source)
    let first = (Compiler.compile source).Diagnostics |> List.head
    Assert.Equal(
        "'Counter.zero' is exported, but its type names 'Counter', a type the module doesn't export: mark 'Counter' `export`, or don't export 'Counter.zero'",
        first.Message)
    let fixedSource = applyEdits source (first.Fixes |> List.exactlyOne).Edits
    Assert.Contains("  export type Counter = private int", fixedSource)
    Assert.Empty(codesAt fixedSource)

[<Fact>]
let ``A protected type its module doesn't export is an error too, and an exported one is not`` () =
    Assert.Equal<(string * string) list>([ exposed, "Counter"; exposed, "Counter" ], codesAt (counters "type Counter = protected int"))
    Assert.Empty(codesAt (counters "export type Counter = protected int"))

[<Fact>]
let ``A structural type its module doesn't export can be named, as what it stands for can`` () =
    Assert.Empty(codesAt (normalized """module points =
  type Point = (x: int, y: int)

  export def origin: Point = (x = 0, y = 0)
"""))

[<Fact>]
let ``An exported definition with no signature is an error where the type it is inferred to have names the type`` () =
    let source = normalized """module counters =
  type Counter = private int

  export def start = { () -> Counter(0) }
  def hidden = { () -> Counter(1) }
"""
    Assert.Equal<(string * string) list>([ exposed, "export def start = { () -> Counter(0) }" ], codesAt source)

[<Fact>]
let ``An exported type whose definition names a type its module doesn't export is an error, unless it is private`` () =
    let source (kind: string) = normalized $"""module shop =
  type Price = private int

  export type Item = {kind} (name: string, price: Price)
"""
    Assert.Equal<(string * string) list>([ exposed, "Price" ], codesAt (source "protected"))
    Assert.Empty(codesAt (source "private"))

[<Fact>]
let ``An exported definition of a file's module that names a type the module doesn't export is an error`` () =
    let result =
        compileImporting
            "module mod\n\ntype Token = private string\n\nexport def Token.make: string -> Token = { s -> Token(s) }\n"
            "import mod\n\ndef t = Token.make(\"a\")\n"
    assertReports DiagnosticCodes.ExposedUnexportedType result
