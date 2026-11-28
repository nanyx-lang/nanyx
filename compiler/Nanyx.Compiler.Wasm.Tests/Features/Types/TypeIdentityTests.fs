/// The backend's memos of types compare them as F#'s structural equality does, stopping at a part two types share, and
/// hash only their outer levels (`TypeIdentity`): comparing and hashing every node of a syntax tree's types at each
/// lookup took a third of `nanyx.lint`'s lint build's compile (#3276).
module TranspilerWasmTests.Features.Types.TypeIdentities

open Xunit
open NyxCompiler
open Transpiler.Wasm

/// The types of a module's expressions: records, unions, lists, functions and recursive types.
let private moduleTypes =
    let source =
        """type Tree = #leaf(int) | #node(Tree, Tree)

type Shape = (name: string, sides: list(int), area: float)

def size: Tree -> int = { t ->
  match t
    | #leaf(n) -> n
    | #node(a, b) -> size(a) + size(b)
}

def describe: Shape -> string = { s -> "{s.name} {list.sum(s.sides)} {s.area}" }

def pairs = list.map([1, 2, 3], { n -> (n, "{n}", #some(n * 2.0)) })

println(size(#node(#leaf(1), #leaf(2))))
println(describe((name = "square", sides = [1, 1, 1, 1], area = 1.0)))
println(list.length(pairs))
"""
    (Compiler.compile source).Typed.Value.ExprTypes |> Map.toList |> List.map snd |> List.distinct

[<Fact>]
let ``Types are equal as structural equality has them, and equal types hash the same`` () =
    let types = moduleTypes
    Assert.True(types.Length > 15, $"only {types.Length} types")
    for a in types do
        for b in types do
            Assert.Equal((a = b), TypeIdentity.equal a b)
            if TypeIdentity.equal a b then Assert.Equal(TypeIdentity.hash a, TypeIdentity.hash b)

/// A record `depth` levels deep, each level a record of a list of strings and the level inside it.
let rec private nested (depth: int) =
    if depth = 0 then TyPrimitive "int"
    else TyRecord(Map.ofList [ "items", TyApply("list", [ TyPrimitive "string" ]); "next", nested (depth - 1) ], FieldOrder.none)

/// How many pairs of parts comparing `a` and `b` looks into.
let private comparing (a: Ty) (b: Ty) =
    let before = TypeIdentity.comparedCount ()
    let equal = TypeIdentity.equal a b
    equal, TypeIdentity.comparedCount () - before

[<Fact>]
let ``Comparing two types stops at the parts they share`` () =
    let shared = nested 50
    let wrap (inner: Ty) = TyApply("list", [ inner ])
    // Two copies are compared part by part, all the way down.
    let equal, copies = comparing (wrap (nested 50)) (wrap (nested 50))
    Assert.True(equal)
    Assert.Equal(1L + 50L * 3L + 1L, copies)
    // Two types around one instance are compared down to it.
    let equal, around = comparing (wrap shared) (wrap shared)
    Assert.True(equal)
    Assert.Equal(1L, around)
