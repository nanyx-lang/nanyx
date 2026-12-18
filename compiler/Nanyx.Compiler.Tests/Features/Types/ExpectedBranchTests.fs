/// The branches of an `if` and the arms of a match are checked against the type the `if` or match is expected to give,
/// so that arms that each build a list of another tag of the union, `[#tag, ...rest]`, build the union's list (#3692).
module Nanyx.Compiler.Tests.Features.ExpectedBranches

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``The branches of an if that each spread a list after another tag build the declared result's list`` () =
    compileClean
        """type H = #c(int) | #d(int)

def inLambda: list(H), int -> list(H) = { hs, n -> if n > 0 then [#d(n), ...hs] else [#c(n), ...hs] }

def atTop: list(H) = if true then [#d(1), ...[]] else [#c(2)]
"""
    |> ignore

[<Fact>]
let ``The arms of a match that each prepend another tag to a list build the declared result's list`` () =
    compileClean
        """type F = #click(int) | #input(string -> int)
type A = #onClick(int) | #onInput(string -> int) | #other

def step: list(F), A -> list(F) = { hs, attr ->
  match attr
    | #onClick(m) -> [#click(m), ...hs]
    | #onInput(g) -> [#input(g), ...hs]
    | _ -> hs
}
"""
    |> ignore

[<Fact>]
let ``A branch that spreads a list after a tag the union doesn't have is a type mismatch`` () =
    let source =
        """type H = #c(int) | #d(int)

def s: list(H), int -> list(H) = { hs, n -> if n > 0 then [#d(n), ...hs] else [#e(n), ...hs] }
"""
    let code, _ = singleError source
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
