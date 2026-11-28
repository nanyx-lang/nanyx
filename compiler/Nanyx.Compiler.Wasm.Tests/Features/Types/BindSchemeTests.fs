/// Binding a generic definition's type variables to the types of a call (`CoreIrLowerTypes.bindScheme`) checks that a
/// variable met twice stands for one type, comparing the two without their functions' contexts: the comparison stops at
/// the parts the two share, and a part that requires no contexts is kept as it is to compare (#3276).
module TranspilerWasmTests.Features.Types.BindSchemes

open Xunit
open NyxCompiler
open Transpiler.Wasm

let private a = TyVar.ordinary 1 (Some "a")

/// A record `depth` levels deep, each level a record of a list of strings and the level inside it.
let rec private nested (depth: int) =
    if depth = 0 then TyPrimitive "int"
    else TyRecord(Map.ofList [ "items", TyApply("list", [ TyPrimitive "string" ]); "next", nested (depth - 1) ], FieldOrder.none)

/// A pair of `first` and `second`, as a call of a function of two parameters of one type gives them.
let private pair (first: Ty) (second: Ty) = TyRecord(Map.ofList [ "0", first; "1", second ], FieldOrder.none)

/// What binding `scheme` to `instance` binds, and how many pairs of parts it compared.
let private binding (scheme: Ty) (instance: Ty) =
    let before = TypeIdentity.comparedCount ()
    let bound = CoreIrLowerTypes.bindScheme Map.empty scheme instance
    bound, TypeIdentity.comparedCount () - before

[<Fact>]
let ``A variable met twice at one type compares nothing it shares`` () =
    let shared = nested 50
    let bound, compared = binding (pair (TyVar a) (TyVar a)) (pair shared shared)
    Assert.True(obj.ReferenceEquals(shared, bound.[a.Id]))
    Assert.Equal(0L, compared)

[<Fact>]
let ``A variable met twice at functions that differ only in their contexts stands for one type`` () =
    let console = TyApply("Console", [])
    let withConsole = TyFunc(nested 10, TyPrimitive "int", [ console ])
    let pure' = TyFunc(nested 10, TyPrimitive "int", [])
    let bound, _ = binding (pair (TyVar a) (TyVar a)) (pair withConsole pure')
    // The binding met last is kept.
    Assert.Equal(pure', bound.[a.Id])
