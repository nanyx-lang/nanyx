/// Defaults and `?` written in the parameters of the lambda that is the value of a def without a signature (#3514):
/// they make those parameters named, and a direct call fills them in.
module Nanyx.Compiler.Tests.Features.Calls.LambdaDefaults

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``A def's lambda's defaults make its parameters named, filled in by a direct call`` () =
    let source =
        "def connect = { url: string, timeout?, retries = 3 -> \"{url} {retries}\" }\n"
        + "def a = connect(\"a\")\ndef b = connect(\"b\", retries = 5, timeout = 2)\ndef c = \"c\" \\connect(timeout? = #none)\n"
    let types = typeOf source
    Assert.Equal("string", types "a")
    Assert.Equal("string", types "c")

[<Fact>]
let ``A lambda's only parameter with a default is the field of its input`` () =
    let types = typeOf "def f = { by = 2 -> by * 10 }\ndef a = f()\ndef b = f(by = 3)\n"
    Assert.Equal("int", types "a")

[<Fact>]
let ``A default in the lambda of a def with a signature is an error, with a fix that moves it there`` () =
    let source = "def f: (int, by: int) -> int = { n, by = 2 -> n * by }\n"
    let diagnostic = Assert.Single((Compiler.compile source).Diagnostics)
    Assert.Equal(DiagnosticCodes.DefaultInAnnotatedLambda.Code, diagnostic.Code)
    let fixedSource, title = fixed' source
    Assert.Equal("Write it in the signature", title)
    Assert.Equal("def f: (int, by: int = 2) -> int = { n, by -> n * by }\n", fixedSource)

[<Fact>]
let ``A ? in the lambda of a def with a signature is an error, with a fix that moves it there`` () =
    let source = "def f: (int, by: int) -> int = { n, by? -> n }\n"
    let fixedSource, _ = fixed' source
    Assert.Equal("def f: (int, by?: int) -> int = { n, by -> n }\n", fixedSource)

[<Fact>]
let ``A default in a lambda that isn't a def's value is an error at it`` () =
    let code, at = singleError "def xs = [1, 2] \\list.map { n = 0 -> n * 2 }\n"
    Assert.Equal(DiagnosticCodes.DefaultInLambda.Code, code)
    Assert.Equal("0", at)

[<Fact>]
let ``A lambda's default that needs a context is an error at it`` () =
    let code, _, at = onlyDiagnostic "def f = { n, done = println(\"x\") -> n }\n"
    Assert.Equal(DiagnosticCodes.FieldDefaultNeedsContext.Code, code)
    Assert.Equal("println", at)