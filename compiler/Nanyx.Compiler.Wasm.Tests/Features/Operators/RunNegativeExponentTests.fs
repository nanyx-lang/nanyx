/// `x ** n` with a negative `n`: `1 / x ** -n` on a float, and a crash on an integer type, which can't hold the result
/// (#1875). `__pow` asks `Num`'s `isInteger` which it is.
module TranspilerWasmTests.Features.Operators.RunNegativeExponent

open Xunit
open TranspilerWasmTestHelpers

let private message = "crash: -1 is a negative exponent, and an integer raised to one isn't an integer: for the fraction, write 1 / x ** 1\n"

[<Fact>]
let ``Run - a float raised to a negative power is one over its positive power`` () =
    let source =
        normalized """import nanyx/math as math

def inverse: [Num(a)] a -> a = { x -> x ** -1 }

println("{2.0 ** -1} {Float32.fromInt(4) ** -2} {math.pow(10.0, -2)} {inverse(0.5)}")
"""
    runSource source |> assertRan "0.5 0.0625 0.01 2.0\n"

/// Each program raises to a negative power only through a function generic over `Num`, with nothing else that
/// specialises `__pow` at the same type (#3461).
[<Theory>]
[<InlineData("", "g(2.0, -2)")>]
[<InlineData("", "g(Float32.fromInt(2), -2)")>]
[<InlineData("import nanyx/math\n", "g(2.0, -2)")>]
[<InlineData("import nanyx/math\n", "g(Float32.fromInt(2), -2)")>]
[<InlineData("", "pow(2.0, -2)")>]
[<InlineData("import nanyx/math\n", "pow(2.0, -2)")>]
[<InlineData("import nanyx/math as math\n", "math.pow(2.0, -2)")>]
let ``Run - a negative power in a function generic over Num is one over the positive power`` (imports: string, expression: string) =
    let source = $"""{imports}
def g: [Num(a)] a, int -> a = {{ b, e -> b ** e }}

println({expression})
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "0.25\n"

[<Fact>]
let ``Run - a negative int power in a function generic over Num stops the program`` () =
    let source =
        normalized """def g: [Num(a)] a, int -> a = { b, e -> b ** e }

println(g(2, -1))
"""
    let outcome = runSource source
    Assert.Equal(message, withoutStack outcome.StandardError)
    Assert.Equal(1, outcome.ExitCode)

[<Fact>]
let ``Run - an int raised to a negative power stops the program with a message`` () =
    let source =
        normalized """println("before")
println(2 ** -1)
"""
    let outcome = runSource source
    Assert.Equal("before\n", outcome.StandardOutput.ReplaceLineEndings "\n")
    Assert.Equal(message, withoutStack outcome.StandardError)
    Assert.Equal(1, outcome.ExitCode)

[<Theory>]
[<InlineData("Int8.fromInt(2) ** -1")>]
[<InlineData("Int16.fromInt(2) ** -1")>]
[<InlineData("Int32.fromInt(2) ** -1")>]
[<InlineData("UInt8.fromInt(2) ** -1")>]
[<InlineData("UInt16.fromInt(2) ** -1")>]
[<InlineData("UInt32.fromInt(2) ** -1")>]
[<InlineData("UInt64.fromInt(2) ** -1")>]
[<InlineData("math.pow(1, -1)")>]
let ``Run - every integer type raised to a negative power stops the program`` (expression: string) =
    let source = $"""import nanyx/math as math

println({expression})
"""
    let outcome = runSource (source.ReplaceLineEndings "\n")
    Assert.Equal(message, withoutStack outcome.StandardError)
    Assert.Equal(1, outcome.ExitCode)
