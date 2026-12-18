/// A lambda whose body is `crash(...)`, whose result is `undefined`, passed where a function that gives a value is
/// expected (#3482).
module TranspilerWasmTests.Features.Errors.RunCrashingLambda

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - x ?? crash(message) stops the program with the message when x is not #some`` () =
    let source =
        normalized """def k = "x" \int.fromString ?? crash("not a number: x")

println(k)
"""
    let outcome = runSource source
    Assert.Equal(1, outcome.ExitCode)
    Assert.Equal("", outcome.StandardOutput)
    Assert.Equal("crash: not a number: x\n", withoutStack outcome.StandardError)

[<Fact>]
let ``Run - x ?? crash(message) gives the value in a #some`` () =
    let source =
        normalized """def k = "5" \int.fromString ?? crash("not a number: 5")

println(k + 1)
"""
    runSource source |> assertRan "6\n"

[<Theory>]
[<InlineData("int", "1")>]
[<InlineData("string", "\"a\"")>]
[<InlineData("(n: int)", "(n = 1)")>]
let ``Run - a lambda that crashes is called where a function giving a value is expected`` (ty: string, value: string) =
    let source =
        normalized $"""def either: (() -> {ty}), bool -> {ty} = {{ f, go -> if go then f() else crash("not called") }}

either({{ {value} }}, true) \ignore
println("given")
either({{ crash("the lambda crashed") }}, true) \ignore
println("never")
"""
    let outcome = runSource source
    Assert.Equal(1, outcome.ExitCode)
    Assert.Equal("given\n", outcome.StandardOutput)
    Assert.Equal("crash: the lambda crashed\n", withoutStack outcome.StandardError)
