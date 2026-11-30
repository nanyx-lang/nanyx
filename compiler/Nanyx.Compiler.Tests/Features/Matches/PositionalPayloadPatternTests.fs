module Nanyx.Compiler.Tests.Features.PositionalPayloadPatterns

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A tag pattern that reads a payload with named fields by position is reported at the pattern, whatever the match's
// other arms hold (#3360).

/// The code, message and text of each diagnostic compiling `source` gives.
let private errorsIn (source: string) =
    let source = normalized source
    (Compiler.compile source).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, diagnostic.Message, textAt source (spanOf diagnostic))

let private nodeMessage =
    "The payload of #node has named fields, 'left' and 'value', and no fields by position, so its pattern names them: write `#node(left, value)` or `#node(left = l, value = v)`"

[<Fact>]
let ``A positional pattern on a named payload is reported at it, not at another arm's constructor`` () =
    Assert.Equal<(string * string * string) list>(
        [ DiagnosticCodes.TypeMismatch.Code, nodeMessage, "#node(l, v)" ],
        errorsIn """type T = #leaf | #node(left: int, value: int)

def f: T -> T = { t ->
  match t
    | #leaf -> #node(left = 0, value = 1)
    | #node(l, v) -> #leaf
}
""")

[<Fact>]
let ``A positional pattern on a named payload is reported at it, not at the match`` () =
    Assert.Equal<(string * string * string) list>(
        [ DiagnosticCodes.TypeMismatch.Code, nodeMessage, "#node(l, v)" ],
        errorsIn """type T = #leaf | #node(left: int, value: int)

def f: T -> int = { t ->
  match t
    | #leaf -> 0
    | #node(l, v) -> l + v
}
""")

[<Fact>]
let ``A positional pattern on a generic type's named payload is reported at it`` () =
    Assert.Equal<(string * string * string) list>(
        [ DiagnosticCodes.TypeMismatch.Code, nodeMessage, "#node(l, v)" ],
        errorsIn """type T(a) = #leaf | #node(left: T(a), value: a)

def f: T(int) -> T(int) = { t ->
  match t
    | #leaf -> #node(left = #leaf, value = 1)
    | #node(l, v) -> #leaf
}
""")

[<Fact>]
let ``A payload's names, a tuple payload's positions and a rest all still match`` () =
    normalized """type T = #leaf | #node(left: int, value: int) | #pair((int, int))

def f: T -> int = { t ->
  match t
    | #leaf -> 0
    | #node(left, value) -> left + value
    | #pair(a, b) -> a + b
}

def g: T -> int = { t ->
  match t
    | #node(value, ...) -> value
    | _ -> 0
}
"""
    |> compileClean
    |> ignore
