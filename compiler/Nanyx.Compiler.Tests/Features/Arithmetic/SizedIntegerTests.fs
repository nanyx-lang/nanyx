module Nanyx.Compiler.Tests.Features.SizedIntegers

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Theory>]
[<InlineData("Int8")>]
[<InlineData("Int16")>]
[<InlineData("Int32")>]
[<InlineData("UInt8")>]
[<InlineData("UInt16")>]
[<InlineData("UInt32")>]
[<InlineData("UInt64")>]
let ``A sized integer type is a number of its own name`` (name: string) =
    let source =
        $"""
def f = {{ (a: {name}), (b: {name}) -> -a * b + a // b - a %% b }}
def less = {{ (a: {name}), (b: {name}) -> a < b }}
def same = {{ (a: {name}), (b: {name}) -> a == b }}
"""
    Assert.Equal($"{name}, {name} -> {name}", typeOf source "f")
    Assert.Equal($"{name}, {name} -> bool", typeOf source "less")
    Assert.Equal($"{name}, {name} -> bool", typeOf source "same")

[<Fact>]
let ``A sized integer is not an int`` () =
    let source = "def mixed = { (a: Int32), (b: int) -> a + b }\n"
    let result = Compiler.compile source
    let diagnostic = Assert.Single(result.Diagnostics)
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, diagnostic.Code)
    Assert.Equal("'Int32' vs 'int'", diagnostic.Message)

[<Fact>]
let ``A sized integer has the compiler's own Num`` () =
    let source =
        """
def total: [Num(a)] list(a) -> a = {
  | [] -> zero
  | [x, ...rest] -> x * 2 + total(rest)
}

def bytes = total([UInt8.fromInt(1), UInt8.fromInt(2)])
def text = Int16.toString(Int16.zero)
"""
    Assert.Equal("UInt8", typeOf source "bytes")
    Assert.Equal("string", typeOf source "text")

[<Fact>]
let ``A definition attached to a sized integer is reached by a pipe`` () =
    let source =
        """
def Int32.halve = { (n: Int32) -> n // Int32.fromInt(2) }
def half = { (n: Int32) -> n \halve }
"""
    Assert.Equal("Int32 -> Int32", typeOf source "half")

[<Theory>]
[<InlineData("int")>]
[<InlineData("Int8")>]
[<InlineData("UInt32")>]
[<InlineData("UInt64")>]
let ``Each integer type has arithmetic that wraps around`` (name: string) =
    let source =
        $"""
def hash = {{ (a: {name}), (b: {name}) -> {name}.wrappingMul({name}.wrappingAdd(a, b), {name}.wrappingSub(a, b)) }}
"""
    Assert.Equal($"{name}, {name} -> {name}", typeOf source "hash")