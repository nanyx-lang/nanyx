/// A lambda given for a function that requires no contexts can't use any, whatever the def around it declares: one that
/// does is NYX0227 at the lambda, in a def whose type is written as in one whose type is inferred, not NYX0211 asking for
/// the context on the def (#3918).
module Nanyx.Compiler.Tests.Features.PureArguments

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The code and the text of each diagnostic compiling `source` gives.
let private errorsIn (source: string) =
    let source = normalized source
    (Compiler.compile source).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, textAt source (spanOf diagnostic))

[<Fact>]
let ``An impure block given to lazy in an annotated def is NYX0227 at the block`` () =
    let source = "def greeting: string -> Lazy(int) = { name ->\n  lazy {\n    println(name)\n    1\n  }\n}\n"
    let errors = errorsIn source
    let code, text = Assert.Single errors
    Assert.Equal(DiagnosticCodes.ContextsNotAllowed.Code, code)
    Assert.StartsWith("{", text)

[<Fact>]
let ``An impure lambda given for a pure parameter in an annotated def is NYX0227, declared or not`` () =
    let run = "def run: (() -> int) -> int = { f -> f() }\n"
    for declared in [ ""; "[Console] " ] do
        let source = run + $"def greet: {declared}string -> int = {{ name ->\n  run({{ ->\n    println(name)\n    1\n  }})\n}}\n"
        let code, text = Assert.Single (errorsIn source)
        Assert.Equal(DiagnosticCodes.ContextsNotAllowed.Code, code)
        Assert.StartsWith("{ ->", text)

[<Fact>]
let ``A lambda given for a parameter that allows contexts may use the def's`` () =
    compileClean "def each: [c] list(int), ([c] int -> ()) -> () = { xs, f -> for xs | x -> f(x) }\ndef show: [Console] list(int) -> () = { xs -> each(xs, { x -> println(x) }) }\n"
    |> ignore
