module Nanyx.Compiler.Tests.Features.UnitTagPayload

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A tag without a payload is the tag with the unit payload: `#ok` is `#ok()`, as a type, a value and a pattern.

[<Fact>]
let ``A bare tag is given where the tag with a unit payload is expected, and the other way round`` () =
    compileClean (normalized "def a: #some() | #none = #some\ndef b: #some | #none = #some()\n") |> ignore

[<Fact>]
let ``A bare tag is given where a tag with any payload is expected, the payload unit`` () =
    let source =
        normalized """def write: int -> #some | #failed(string) = { n -> if n > 0 then #some else #failed("bad") }

def both: int, int -> #some(int) | #failed(string) = { a, b ->
  proc {
    try write(a)
    try write(b)
    return a + b
  }
}

def wrote = isSome(write(1))
"""
    compileClean source |> ignore

[<Fact>]
let ``A bare pattern matches the tag with a unit payload, and a unit pattern the bare tag`` () =
    let source =
        normalized """def bare: #some() | #none -> string = {
  | #some -> "some"
  | #none -> "none"
}

def unit: #some | #none -> string = {
  | #some() -> "some"
  | #none -> "none"
}
"""
    compileClean source |> ignore

[<Fact>]
let ``A bare tag where the tag's payload is not unit is reported by its payload`` () =
    let source = normalized "def x: #some(int) | #none = #some\n"
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "in the payload of '#some': 'int' vs '()'", "#some"), onlyDiagnostic source)
