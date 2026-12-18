module Nanyx.Compiler.Tests.Features.NumericLiterals

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``A literal takes the numeric type the code around it expects`` () =
    let source =
        """
def small: UInt8 = 200
def ratio: Float32 = 0.5
def huge: UInt64 = 18_446_744_073_709_551_615
def inc = { (x: Int32) -> x + 1 }
def scale: UInt16 -> UInt16 = { n -> n * 2 }
def scaled = scale(7)
def bytes: list(UInt8) = [1, 2, 255]
def classify = { (b: Int8) ->
  match b
  | -128 -> "smallest"
  | _ -> "other"
}
"""
    Assert.Equal("UInt8", typeOf source "small")
    Assert.Equal("Float32", typeOf source "ratio")
    Assert.Equal("UInt64", typeOf source "huge")
    Assert.Equal("Int32 -> Int32", typeOf source "inc")
    Assert.Equal("UInt16", typeOf source "scaled")
    Assert.Equal("list(UInt8)", typeOf source "bytes")
    Assert.Equal("Int8 -> string", typeOf source "classify")

[<Fact>]
let ``A literal nothing settles is an int, or a float with a decimal point`` () =
    let source =
        """
def big = 3_000_000_000
def half = 0.5
def nan = 0.0 / 0.0
def local = {
  def n = 5
  n
}
def odd = { x -> x % 2 }
"""
    Assert.Equal("int", typeOf source "big")
    Assert.Equal("float", typeOf source "half")
    Assert.Equal("float", typeOf source "nan")
    Assert.Equal("() -> int", typeOf source "local")
    Assert.Equal("int -> int", typeOf source "odd")

[<Theory>]
[<InlineData("def a: UInt8 = 300", "'300' does not fit in UInt8 (0 to 255)", "300")>]
[<InlineData("def b: Int8 = -129", "'-129' does not fit in Int8 (-128 to 127)", "-129")>]
[<InlineData("def c = 9_223_372_036_854_775_808", "'9223372036854775808' does not fit in int (-9223372036854775808 to 9223372036854775807)", "9_223_372_036_854_775_808")>]
[<InlineData("def d: UInt64 = -1", "'-1' does not fit in UInt64 (0 to 18446744073709551615)", "-1")>]
[<InlineData("def e = { (x: UInt16) -> x + 70000 }", "'70000' does not fit in UInt16 (0 to 65535)", "70000")>]
let ``A literal that does not fit its type is an error`` (source: string, message: string, text: string) =
    Assert.Equal((DiagnosticCodes.LiteralOutOfRange.Code, message, text), onlyDiagnostic source)

[<Fact>]
let ``A pattern literal that does not fit its type is an error`` () =
    let source =
        """
def classify = { (b: UInt8) ->
  match b
  | 256 -> "past"
  | _ -> "other"
}
"""
    Assert.Equal((DiagnosticCodes.LiteralOutOfRange.Code, "'256' does not fit in UInt8 (0 to 255)", "256"), onlyDiagnostic source)

[<Fact>]
let ``A decimal literal past the largest Float32 is an error`` () =
    let code, message, text = onlyDiagnostic "def g: Float32 = 1.0e39"
    Assert.Equal(DiagnosticCodes.LiteralOutOfRange.Code, code)
    Assert.StartsWith("'1E+39' does not fit in Float32", message)
    Assert.Equal("1.0e39", text)

[<Theory>]
[<InlineData("def d: float = 1", "'1' is an integer literal, so it cannot be a 'float': write '1.0'", "1")>]
[<InlineData("def d = { (x: Float32) -> x * 2 }", "'2' is an integer literal, so it cannot be a 'Float32': write '2.0'", "2")>]
[<InlineData("def e: string = 2", "'int' vs 'string'", "2")>]
[<InlineData("def f: Int32 = 2.5", "'float' vs 'Int32'", "2.5")>]
let ``A literal is not of a type of another kind`` (source: string, message: string, text: string) =
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, message, text), onlyDiagnostic source)

[<Fact>]
let ``The fix for an integer literal where a float is expected writes it as one`` () =
    let source = "def d: float = 0x1F\n"
    let diagnostic = Assert.Single((Compiler.compile source).Diagnostics)
    let fixedSource = applyFix source (List.exactlyOne diagnostic.Fixes)
    Assert.Equal("def d: float = 31.0\n", fixedSource)
    Assert.Empty((Compiler.compile fixedSource).Diagnostics)
