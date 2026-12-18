/// Lowering substitutes the type of every expression it lowers (`CoreIrLowerTypes.substitute`), and a part with no type
/// variable to replace is kept as it is, the same instance: a closed type is never copied, and a type with one variable
/// is built anew only along the path to it (#3276).
module TranspilerWasmTests.Features.Types.Substitutions

open Xunit
open NyxCompiler
open Transpiler.Wasm

let private int = TyPrimitive "int"

let private a = TyVar.ordinary 1 (Some "a")

/// A record of `depth` levels, each a record of a list of ints, a function and the level inside it, with `leaf` at the
/// bottom.
let rec private nested (depth: int) (leaf: Ty) =
    if depth = 0 then leaf
    else
        TyRecord(
            Map.ofList [ "items", TyApply("list", [ int ]); "f", TyFunc(int, int, []); "next", nested (depth - 1) leaf ],
            FieldOrder.none
        )

/// What `substitute` gives for `ty` with `a` bound to `string`, and how many types it built.
let private substituted (ty: Ty) =
    let before = CoreIrLowerTypes.substitutedCount ()
    let result = CoreIrLowerTypes.substitute (Map.ofList [ a.Id, TyPrimitive "string" ]) ty
    result, CoreIrLowerTypes.substitutedCount () - before

[<Fact>]
let ``A closed type is kept as it is, and nothing is built`` () =
    let closed = nested 20 int
    let result, built = substituted closed
    Assert.True(obj.ReferenceEquals(closed, result))
    Assert.Equal(0L, built)

[<Fact>]
let ``A type with a variable is built anew along the path to it, and its other parts kept`` () =
    let open' = nested 20 (TyVar a)
    let result, built = substituted open'
    Assert.Equal(nested 20 (TyPrimitive "string"), result)
    // One record for each level: the lists and functions beside the path are the same instances.
    Assert.Equal(20L, built)
    match open', result with
    | TyRecord(fields, _), TyRecord(fields', _) -> Assert.True(obj.ReferenceEquals(fields.["items"], fields'.["items"]))
    | _ -> failwith "not a record"
