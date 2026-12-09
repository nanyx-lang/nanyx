module Nanyx.Compiler.Tests.Features.Difference

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// `-` gives its operands' `delta`, `Sub`'s associated type: a number's or a measured value's own type, and an
// `Instant`'s a `Time`. `Offset` moves a value by a `delta`, and scales a `delta` (see the Intervals and ranges page).

[<Fact>]
let ``- gives a number's own type, a measured value's own, and a Time for two Instants`` () =
    let source =
        normalized """def i = 7 - 2
def f = { x: float, y: float -> x - y }
def s = { x: Int8, y: Int8 -> x - y }
def t = 5ms - 2ms
def d = { a: Instant, b: Instant -> a - b }
"""
    Assert.Equal<string list>(
        [ "int"; "float, float -> float"; "Int8, Int8 -> Int8"; "Time(int)"; "Instant, Instant -> Time(int)" ],
        typesOf source [ "i"; "f"; "s"; "t"; "d" ])

[<Fact>]
let ``A function that does not write its type subtracts values of a type variable to their delta`` () =
    let source =
        normalized """def sub = { x, y -> x - y }
def chain = { x, y, z -> x - y - z }
def lerp = { a, b, t -> a + (b - a) * t }
def counted = { x, y -> int.toString(x - y) }
"""
    let typed = compileClean source
    Assert.Equal<string list>(
        [ "a, a -> b"; "a, a, b -> c"; "a, a, a -> a"; "a, a -> string" ],
        [ "sub"; "chain"; "lerp"; "counted" ] |> List.map (fun name -> Unifier.tyToDisplayString Ascii typed.Types.[name]))
    let required =
        (compileClean "def sub = { x, y -> x - y }\n").InferredContextTypes
        |> Map.values
        |> Seq.concat
        |> Seq.map (Unifier.tyToDisplayString Ascii)
        |> List.ofSeq
    Assert.Equal<string list>([ "Sub(a, b)" ], required)

[<Fact>]
let ``A function that requires Sub gives the delta of each type it is called at`` () =
    let source =
        normalized """def between: [Sub(a)] a, a -> delta = { x, y -> x - y }
def ints = between(7, 2)
def floats = between(7.5, 2.0)
def times = between(5ms, 2ms)
def instants = { a: Instant, b: Instant -> between(a, b) }
"""
    Assert.Equal<string list>(
        [ "int"; "float"; "Time(int)"; "Instant, Instant -> Time(int)" ],
        typesOf source [ "ints"; "floats"; "times"; "instants" ])

[<Fact>]
let ``A function whose type says its own type is what - gives must say delta is that type`` () =
    let code, message, text = onlyDiagnostic (normalized "def less: [Sub(a)] a, a -> a = { x, y -> x - y }\n")
    Assert.Equal(DiagnosticCodes.AnnotationTooGeneral.Code, code)
    Assert.EndsWith("where 'delta' would have to be 'a'", message)
    Assert.Equal("less", text)
    Assert.Empty((Compiler.compile (normalized "def less: [Sub(a, delta = a)] a, a -> a = { x, y -> x - y }\n")).Diagnostics)

[<Fact>]
let ``Offset moves numbers, measured values and Instants by a scaled delta`` () =
    let source =
        normalized """def nth: [Offset(a)] a, delta, int -> a = { start, step, n -> offset(start, scale(step, n)) }
def ints = nth(10, 3, 4)
def floats = nth(0.0, 0.1, 10)
def times = nth(1s, 250ms, 2)
def instants = nth(Instant.epoch, 15min, 4)
"""
    Assert.Equal<string list>([ "int"; "float"; "Time(int)"; "Instant" ], typesOf source [ "ints"; "floats"; "times"; "instants" ])
