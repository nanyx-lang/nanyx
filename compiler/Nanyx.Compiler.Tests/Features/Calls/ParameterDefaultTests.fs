/// Defaults and `?` on a def's named parameters (#3514), written in its signature: a direct call fills in those it
/// leaves out, and the def used as a value has its full type, with no defaults.
module Nanyx.Compiler.Tests.Features.Calls.ParameterDefaults

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private join = "def join: (list(string), sep: string = \", \") -> string = { items, sep -> string.join(items, sep) }\n"

[<Fact>]
let ``A direct call and a pipe that leave out a defaulted parameter compile`` () =
    let types = typesOf (join + "def a = join([\"a\"])\ndef b = [\"b\"] \\join\ndef c = join([\"c\"], sep = \"-\")\n") [ "a"; "b"; "c" ]
    Assert.Equal<string list>([ "string"; "string"; "string" ], types)

[<Fact>]
let ``An optional parameter is given a value, an option with ?, or nothing`` () =
    let source =
        "def greet: (string, title?: string) -> string = { name, title -> name }\n"
        + "def a = greet(\"a\", title = \"Dr\")\ndef b = greet(\"b\", title? = #none)\ndef c = greet(\"c\")\n"
    compileClean source |> ignore

[<Fact>]
let ``A def used as a value takes every parameter`` () =
    let code, _ = singleError (join + "def j = join\ndef s = j([\"a\"])\n")
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)

[<Fact>]
let ``A def passed as a value has its full type`` () =
    compileClean (join + "def apply: ((list(string), sep: string) -> string) -> string = { f -> f([\"p\"], sep = \"/\") }\ndef r = apply(join)\n")
    |> ignore

[<Fact>]
let ``A default on a positional parameter is an error at it`` () =
    let code, at = singleError "def f: (int = 1, by: int) -> int = { n, by -> n + by }\n"
    Assert.Equal(DiagnosticCodes.PositionalFieldDefault.Code, code)
    Assert.Equal("1", at)

[<Fact>]
let ``A parameter's default of the wrong type is a mismatch at it`` () =
    let code, at = singleError "def f: (int, by: int = \"x\") -> int = { n, by -> n + by }\n"
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Equal("\"x\"", at)

[<Fact>]
let ``A parameter's default that needs a context is an error at it`` () =
    let code, _, at = onlyDiagnostic "def f: (int, done: () = println(\"x\")) -> int = { n, done -> n }\n"
    Assert.Equal(DiagnosticCodes.FieldDefaultNeedsContext.Code, code)
    Assert.Equal("println", at)

[<Fact>]
let ``A default in a function type that is no def's signature is an error at it`` () =
    let code, at = singleError "def g: ((int, by: int = 1) -> int) -> int = { h -> h(1, by = 2) }\n"
    Assert.Equal(DiagnosticCodes.DefaultWithoutTypeName.Code, code)
    Assert.Equal("1", at)

[<Fact>]
let ``An option given with ? to a parameter that isn't optional is an error at it`` () =
    let code, _ = singleError "def f: (int, by: int = 2) -> int = { n, by -> n * by }\ndef r = f(1, by? = #some(2))\n"
    Assert.Equal(DiagnosticCodes.NotAnOptionalField.Code, code)