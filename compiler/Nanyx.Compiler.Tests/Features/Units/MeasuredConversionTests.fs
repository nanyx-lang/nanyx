/// Conversions marked `@keepsDimension` (#3674): a conversion of a number to another number type keeps a measured value's
/// dimension, by a direct call and by a pipe, and the attribute marks only such a conversion.
module Nanyx.Compiler.Tests.Features.MeasuredConversion

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport
open Nanyx.Compiler.Tests.Features.UnitsFixture

[<Fact>]
let ``The prelude's conversions keep a measured value's dimension, called or piped`` () =
    let source =
        """def took: Time(int) = 1500ms
def half: Time(float) = 2.5ns
def a = int.toFloat(took)
def b = took \toFloat
def c = float.toInt(half, #round)
def d = half \toInt(#floor)
def e = took \toFloat \toInt(#round)
def f = int.toFloat(3)"""
    Assert.Equal<string list>(
        [ "Time(float)"; "Time(float)"; "Time(int)"; "Time(int)"; "Time(int)"; "float" ],
        typesAfter time source [ "a"; "b"; "c"; "d"; "e"; "f" ])

[<Fact>]
let ``A program's own conversion marked @keepsDimension keeps the dimension too`` () =
    let source =
        """@keepsDimension
def int.twiceAsFloat: int -> float = { n ->
  int.toFloat(n) * 2.0
}

def t = int.twiceAsFloat(1500ms)
def u = 1500ms \twiceAsFloat"""
    Assert.Equal<string list>([ "Time(float)"; "Time(float)" ], typesAfter time source [ "t"; "u" ])

[<Fact>]
let ``A measured value of another storage than the conversion takes is a mismatch`` () =
    let code, _, _ = onlyDiagnostic (withFinalNewline (time + "def half: Time(float) = 2.5ns\ndef x = int.toFloat(half)"))
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)

[<Fact>]
let ``@keepsDimension marks only a conversion of a number to a number type`` () =
    let code, message, _ =
        onlyDiagnostic (withFinalNewline "@keepsDimension\ndef int.describe: int -> string = { n ->\n  \"{n}\"\n}")
    Assert.Equal(DiagnosticCodes.MisplacedAttribute.Code, code)
    Assert.Contains("conversion of a number to another number type", message)

[<Fact>]
let ``@keepsDimension takes no argument`` () =
    let code, _, _ = onlyDiagnostic (withFinalNewline "@keepsDimension(#yes)\ndef int.half: int -> float = { n ->\n  int.toFloat(n) / 2.0\n}")
    Assert.Equal(DiagnosticCodes.UnexpectedAttributeArgument.Code, code)
