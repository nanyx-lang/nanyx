namespace NyxCompiler

/// The built-in `Set(a)` type (see "Maps and sets" in the docs' Deep dives). What a set holds is the prelude's
/// business, which reads and builds it through two intrinsics (see `Intrinsics`), as it does a map's (see `Maps`).
module Sets =
    /// The name the compiler works with for the type, which is written `Set(int)` and printed so (see `Maps.typeName`).
    let typeName = "set"

    /// The type a set of `element`s is held as: the store of a map from each element to unit (see `Maps.storeOf`),
    /// built and read by the same algorithms in `stdlib/nanyx/prelude-maps.nyx`.
    let storeOf (element: Ty) = Maps.storeOf element (TyPrimitive "unit")

    /// The function that gives a set's elements as a list: how the compiler reads a set's elements (see `Maps.toList`).
    let toList = typeName + ".toList"

    /// The prelude's function that gives a set's store with each element converted, as `Maps.convertedStore` does a
    /// map's.
    let convertedStore = "__setStoreConverted"

    /// Whether `name` names the type.
    let isTypeName (name: string) = name = typeName

    /// The set of `element`s.
    let ofType (element: Ty) = TyApply(typeName, [ element ])

    /// The element type of a set type.
    let (|SetType|_|) (ty: Ty) =
        match ty with
        | TyApply(name, [ element ]) when name = typeName -> Some element
        | _ -> None
