module Nanyx.Compiler.Tests.Features.Tooling.SyntaxTree

open Xunit
open NyxCompiler
open Parser.Program
open Nanyx.Compiler.Tests.TestSupport

let private valueOf (source: string) =
    match Compiler.parse source with
    | Ok [ Kind (Def (ValueDef(_, _, _, value))) ] -> value
    | other -> failwith $"Expected one def, got %A{other}"

[<Fact>]
let ``Every expression within one is listed, each before those within it and before its next sibling`` () =
    let source = normalized "def x = { a -> f(a, [1, a + 2]) }\n"
    let listed = SyntaxTree.expressionsWithin (valueOf source) |> List.map (fun expr -> textAt source expr.Span)
    // A call's arguments are parsed as one tuple.
    Assert.Equal<string list>(
        [ "{ a -> f(a, [1, a + 2]) }"; "f(a, [1, a + 2])"; "a, [1, a + 2]"; "a"; "[1, a + 2]"; "1"; "a + 2"; "a"; "2" ],
        listed)

/// A module with a type of its own, and a def whose block declares another.
let private withLocalType =
    normalized """type Top = (n: int)

def total = { n: int ->
  type Pair = (int, int)
  def p: Pair = (n, n + 1)
  def (a, b) = p
  a + b
}

def other = { n: int -> n + 1 }
"""

let private typeNames (module': Module) =
    SyntaxTree.typeDefinitions module'
    |> List.choose (function
        | TypeDef(name, _, _, _) -> Some name
        | _ -> None)

[<Fact>]
let ``A module's type definitions are its own, then those the blocks of its definitions declare`` () =
    match Compiler.parse withLocalType with
    | Ok module' -> Assert.Equal<string list>([ "Top"; "Pair" ], typeNames module')
    | Error errors -> failwith $"%A{errors}"

[<Fact>]
let ``The type definitions a definition declares are found once for it, and again for a definition that is another`` () =
    // They are kept with the definition's value (see `SyntaxTree.typeDefinitions`): a build that has the definitions the
    // build before had, the same objects, walks none of them, and is given what the walk found.
    let declared (module': Module) = SyntaxTree.typeDefinitions module' |> List.last
    match Compiler.parse withLocalType, Compiler.parse withLocalType with
    | Ok module', Ok again ->
        Assert.Same(declared module', declared module')
        // The same text parsed again is other definitions.
        Assert.NotSame(declared module', declared again)
        Assert.Equal<string list>([ "Top"; "Pair" ], typeNames again)
    | other -> failwith $"%A{other}"

[<Fact>]
let ``An expression nested a hundred thousand deep is listed without running out of stack`` () =
    // Each level is the left operand of the next, as a chain of operators parses (#1460).
    let one () = Expression.synthetic (LiteralExpr (IntLit 1I))
    let chain = Seq.init 100_000 id |> Seq.fold (fun left _ -> Expression.synthetic (BinaryOp("+", None, left, one ()))) (one ())
    Assert.Equal(200_001, (SyntaxTree.expressionsWithin chain).Length)
