/// A lazy value's cell in the core IR (see `NyxCompiler.LazyCells` and "Lazy values" in the docs' work in progress): a
/// record of one field, which the standard library's `Lazy.value` writes in place the first time it reads it. Unlike a
/// box, it is on no `memory` block's region (see `CoreIrRegions`), so it can outlive the block it was made in: what it
/// holds is pure, so writing it needs no barrier, and nothing it holds can refer back to it.
module internal Transpiler.Wasm.CoreIrLowerLazy

open NyxCompiler
open Transpiler.Wasm.CoreIr

/// Whether `name` is one of the cell's intrinsics.
let isIntrinsic (name: string) = name = Intrinsics.lazyNew || name = Intrinsics.lazyGet || name = Intrinsics.lazySet

/// The type of what a cell of type `cellTy` holds.
let private heldType (cellTy: IrType) =
    match cellTy with
    | IrRecord [ _, held ] -> held
    | other -> internalError $"a lazy value's cell of type '{IrType.show other}'"

/// `k` of `value` held in a local, made by `newLocal`, at the type of what a cell of type `cellTy` holds: a union of
/// both its tags, where the value written is one of them. Writing over a value drops it as the type of what is written,
/// so a `#ready(v)` written at its own type would drop the `#pending(f)` it replaces without dropping `f`.
let private atHeldType (newLocal: string -> IrType -> Var) (cellTy: IrType) (value: Atom) (k: Atom -> Expr) : Expr =
    let held = heldType cellTy
    if atomType value = held then k value
    else
        let local = newLocal "__lazy_held" held
        let body = k (AVar local)
        Expr.make (Let(local, Expr.make (Atom value) held, body)) body.Type

/// The intrinsic `name` of a cell, on `atoms`, of type `resultTy`, passed to `k`: a new cell holding a value, the value
/// a cell holds, with a reference of its own, or a cell written to hold another value, which drops the one it held.
let intrinsic (newLocal: string -> IrType -> Var) (name: string) (atoms: Atom list) (resultTy: IrType) (k: Expr -> Expr) : Expr =
    match atoms with
    | [ value ] when name = Intrinsics.lazyNew ->
        atHeldType newLocal resultTy value (fun held -> k (Expr.make (MakeRecord [ CoreIrRegions.boxValueField, held ]) resultTy))
    | [ cell ] when name = Intrinsics.lazyGet ->
        let copy = newLocal "__lazy_value" resultTy
        let body = k (Expr.make (Atom(AVar copy)) resultTy)
        Expr.make (Let(copy, Expr.make (Field(cell, 0)) resultTy, body)) body.Type
    | [ AVar cell; value ] when name = Intrinsics.lazySet ->
        atHeldType newLocal cell.Type value (fun held -> k (Expr.make (SetField(cell, 0, held)) IrUnit))
    | _ -> internalError $"the intrinsic '{name}' given {atoms.Length} operands"
