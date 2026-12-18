module Nanyx.Compiler.Tests.Features.FailedDefContexts

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A def with a type error requires no context of a variable the error may have left unsolved, so its callers aren't
// told they lack one: the error is reported once, at the def (#3361).

/// The code and text of each diagnostic compiling `source` gives.
let private errorsIn (source: string) =
    let source = normalized source
    (Compiler.compile source).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, textAt source (spanOf diagnostic))

[<Fact>]
let ``A named payload read by position is the only error, not the Add its arm would need`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.TypeMismatch.Code, "#pair(a, b)" ],
        errorsIn """type Pair = #pair(left: int, right: int)

def sum = { p: Pair ->
  match p
    | #pair(a, b) -> a + b
}

@entry
def main = {
  println("{sum(#pair(left = 1, right = 2))}")
}
""")

[<Theory>]
[<InlineData("a + b")>]
[<InlineData("a < b")>]
[<InlineData("list.sum([a, b])")>]
let ``A def whose pattern doesn't fit its parameter requires no context of what the pattern binds`` (body: string) =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.TypeMismatch.Code, "(a, b, c)" ],
        errorsIn $"""def f = {{ p: (left: int, right: int) ->
  match p
    | (a, b, c) -> {body}
}}

@entry
def main = {{
  println("{{f((left = 1, right = 2))}}")
}}
""")
