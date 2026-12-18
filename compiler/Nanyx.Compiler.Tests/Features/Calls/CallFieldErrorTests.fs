/// A call that gives an argument by a name its callee doesn't have, or leaves out one it needs, names the type it builds
/// or the def it calls, and a def's are its parameters (#3564).
module Nanyx.Compiler.Tests.Features.Calls.CallFieldErrors

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private opt = "type Opt = (url: string, timeout: int = 3)\n\n"

let private greet = "def greet: (string, title: string = \"Mr\") -> string = { n, title -> \"{title} {n}\" }\n\n"

/// The one diagnostic `source` compiles to: its code, the text it is reported at and its message.
let private errorOf (source: string) =
    let source = source.ReplaceLineEndings "\n"
    let diagnostic = single (Compiler.compile source)
    diagnostic.Code, textAt source (spanOf diagnostic), diagnostic.Message

let private mismatch = DiagnosticCodes.TypeMismatch.Code

[<Fact>]
let ``A misspelt field given to a constructor names the type`` () =
    Assert.Equal(
        (mismatch, "timout", "'timout' is not a field of Opt: did you mean 'timeout'?"),
        errorOf (opt + "def a = Opt(url = \"a\", timout = 5)\n"))

[<Fact>]
let ``A field a constructor needs, left out, names the type and the field`` () =
    Assert.Equal(
        (mismatch, "Opt(timeout = 5)", "Opt(...) leaves out 'url', which has no default"),
        errorOf (opt + "def b = Opt(timeout = 5)\n"))

[<Fact>]
let ``A misspelt field in a literal written with the type names the type`` () =
    Assert.Equal(
        (mismatch, "timout", "'timout' is not a field of Opt: did you mean 'timeout'?"),
        errorOf (opt + "def c: Opt = (url = \"a\", timout = 5)\n"))

[<Fact>]
let ``A misspelt named argument names the def's parameter`` () =
    Assert.Equal(
        (mismatch, "titel", "'titel' is not a parameter of greet: did you mean 'title'?"),
        errorOf (greet + "def s = greet(\"Ann\", titel = \"Dr\")\n"))

[<Fact>]
let ``A named argument the def has no parameter for names the def`` () =
    Assert.Equal(
        (mismatch, "colour", "greet has no parameter 'colour'"),
        errorOf (greet + "def s = greet(\"Ann\", colour = \"red\")\n"))
