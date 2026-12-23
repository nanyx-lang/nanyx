/// The intrinsics that change a list's cells in place, for a list the standard library is still building, which nothing
/// else can see (see `Intrinsics.listSetHead`, `listHole` and `listFillHole`).
///
/// The cells of such a list aren't on a region, so a value put in one that can hold a mutable object is promoted first (see
/// `CoreIrPromotion`): onto the region the list is built in, when the intrinsic is given it, or else onto the outermost.
module internal Transpiler.Wasm.CoreIrLowerLists

open NyxCompiler
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.WasmRuntime

/// Whether `name` is one of these.
let isIntrinsic (name: string) = name = Intrinsics.listSetHead || name = Intrinsics.listHole || name = Intrinsics.listFillHole

/// The intrinsic `name` on `atoms`, of type `ty`, passed to `k`, with any locals it needs made by `newLocal`. A hole is a
/// tail's address, which is filled as `CoreIrTailCons` fills one.
let lower (newLocal: IrType -> Var) (name: string) (atoms: Atom list) (ty: IrType) (k: Expr -> Expr) : Expr =
    match atoms with
    | [ list ] when name = Intrinsics.listHole ->
        match atomType list with
        | IrList element -> k (Expr.make (CallRuntime(Helpers.holeAddress, [ list; AInt(int64 (CoreIrLayout.tailOffset element)) ], true)) ty)
        | other -> internalError $"'{name}' on '{IrType.show other}', which is not a list"
    | [ _; _; list ] when name = Intrinsics.listFillHole ->
        if CoreIrRegions.canHoldMutable (atomType list) then
            CoreIrRegions.withBarrier newLocal WasmRegions.Names.regionStoreOn atoms (fun atoms -> k (Expr.make (CallRuntime(Helpers.holeFill, atoms.Tail, false)) ty))
        else
            // Nothing is promoted, so the region isn't needed: it may be a temporary, which has to be read, so it is in a local.
            CoreIrRegions.settled newLocal atoms (fun atoms -> k (Expr.make (CallRuntime(Helpers.holeFill, atoms.Tail, false)) ty))
    | _ -> CoreIrRegions.withBarrier newLocal WasmRegions.Names.regionStoreOutermost atoms (fun atoms -> k (Expr.make (CallRuntime(name, atoms, false)) ty))
