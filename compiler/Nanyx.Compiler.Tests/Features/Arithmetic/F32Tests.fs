module Nanyx.Compiler.Tests.Features.F32

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``Float32 is a number of its own name`` () =
    let source =
        """
def f = { (a: Float32), (b: Float32) -> -a * b + a / b - a % b }
def less = { (a: Float32), (b: Float32) -> a < b }
def total: [Num(a)] list(a) -> a = {
  | [] -> zero
  | [x, ...rest] -> x * 2 + total(rest)
}
def floats = total([Float32.fromInt(1), Float32.zero])
"""
    Assert.Equal("Float32, Float32 -> Float32", typeOf source "f")
    Assert.Equal("Float32, Float32 -> bool", typeOf source "less")
    Assert.Equal("Float32", typeOf source "floats")

[<Fact>]
let ``A Float32 is not a float`` () =
    let source = "def mixed = { (a: Float32), (b: float) -> a + b }\n"
    let result = Compiler.compile source
    let diagnostic = Assert.Single(result.Diagnostics)
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, diagnostic.Code)
    Assert.Equal("'Float32' vs 'float'", diagnostic.Message)
