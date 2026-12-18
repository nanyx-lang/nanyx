/// `ok`, the reserved word for `#some()`, which a function run for what it does gives: `try` and the option helpers
/// work on it as on any `#some`, and the type printer writes `#some()` as `ok`.
module Nanyx.Compiler.Tests.Features.OkResults

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private setter = "def set: int -> ok | #outOfRange = { i -> if i < 0 then #outOfRange else ok }\n"

[<Fact>]
let ``try goes on past a function that gives ok`` () =
    let source =
        setter
        + withFinalNewline """def both: int -> ok | #outOfRange = { i ->
  proc {
    try set(i)
    try set(i - 1)
  }
}"""
    let result = Compiler.compile source
    Assert.Empty(result.Diagnostics)
    Assert.Equal("int -> ok | #outOfRange", Unifier.tyToString result.Typed.Value.Types.["both"])

[<Fact>]
let ``ok is matched as ok, and the match is exhaustive with the other tags`` () =
    let source =
        setter
        + withFinalNewline """def describe: int -> string = { i ->
  match set(i)
    | ok -> "set"
    | #outOfRange -> "out of range"
}"""
    Assert.Empty((Compiler.compile source).Diagnostics)

[<Fact>]
let ``ok is #some(), so the option helpers take it`` () =
    let source = setter + "def wasSet = set(1) \\isSome\ndef value: () = set(2) \\orCrash(\"never\")\n"
    Assert.Empty((Compiler.compile source).Diagnostics)

[<Fact>]
let ``A type error writes #some() as ok`` () =
    let diagnostic = Assert.Single((Compiler.compile "def x: ok | #failed = 5\n").Diagnostics)
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, diagnostic.Code)
    Assert.Contains("'ok | #failed'", diagnostic.Message)
