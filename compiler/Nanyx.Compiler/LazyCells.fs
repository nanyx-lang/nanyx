namespace NyxCompiler

/// The built-in `lazycell(s)` type: a cell holding one value, which the standard library's `Lazy(a)` is declared over
/// (see "Lazy values" in the docs' work in progress). It holds `#pending(f)` until the lazy value is first read and
/// `#ready(v)` after, and is made, read and written through three intrinsics (see `Intrinsics`), none of which requires
/// a context: writing `#ready(f())` over `#pending(f)` changes nothing a program can observe, since `f` is pure. The
/// backend holds it as a record of one field, written in place, and puts it on no `memory` block's region, so that it
/// can outlive the block it was made in. It has no equality, order or hash.
module LazyCells =
    /// The type's name, as a type writes it, `lazycell(int)`.
    let typeName = "lazycell"

    /// The standard library's `Lazy(a)`, declared over the cell in the prelude.
    let lazyNominal: NominalId = { Home = StandardLibraryModule ModuleOrigin.preludeName; Name = "Lazy" }

    /// Whether `ty` is a `Lazy(a)`.
    let isLazy (ty: Ty) =
        match ty with
        | TyNominal(nominal, _, _, _) -> nominal = lazyNominal
        | _ -> false

    /// Whether `name` names the type.
    let isTypeName (name: string) = name = typeName

    /// The cell of a `held` value.
    let ofType (held: Ty) = TyApply(typeName, [ held ])

    /// The type of what a cell type holds.
    let (|LazyCellType|_|) (ty: Ty) =
        match ty with
        | TyApply(name, [ held ]) when name = typeName -> Some held
        | _ -> None
