namespace NyxCompiler

/// A union's members once a substitution is applied to them (see `Unifier.applyResolving`), with what splicing them reads
/// of a type: what an alias stands for, and whether a type failed to check, which the unifier gives under its own names.
module UnionSplicing =
    /// The type an alias stands for, looking through any number of aliases; any other type as it is. Only the
    /// outermost type is unwrapped, so aliases inside it keep their names. A recursive alias is unfolded one level
    /// (see `RecursiveAliases`).
    let rec unalias (ty: Ty) : Ty =
        match ty with
        | TyAlias _ -> unalias (RecursiveAliases.underlying ty)
        | _ -> ty

    /// The type of an expression that failed to check. It agrees with every type, so nothing that uses the
    /// expression is an error too: a variable unified with it becomes it, and from then on agrees with everything as
    /// well. It is a primitive no source can name, so every pass that handles types handles it without a case of its
    /// own; only a module with errors has it.
    let errorType = TyPrimitive "?error"

    /// Whether `ty` is `errorType`.
    let isError (ty: Ty) = unalias ty = errorType

    /// Whether splicing `items` (see `splice`) gives them back as they are: none is a union, or an alias of a tag or a
    /// union, none is a tag of no values, none failed to check, and none is there twice.
    let private asTheyAre (items: Ty list) =
        items
        |> List.forall (fun item ->
            not (isError item)
            && match item with
               | TyAlias _ -> (match unalias item with TyUnion _ | TyTag _ -> false | _ -> true)
               | TyUnion _
               | TyTag(_, Some (TyUnion [])) -> false
               | _ -> true)
        && (Ty.distinct items).Length = items.Length

    /// The union `union`, whose members are `items`, once a substitution has made them `applied`, each spliced in. A
    /// rest variable solved to a union (`r` := `#notFound`) is spliced into the union it is the rest of. One solved to
    /// the empty union leaves the others; when that is just one, the union is that one. A member that is an alias of a
    /// tag or union is spliced in as what it stands for, as a union's members are tags. A tag whose payload is the
    /// empty union has no values, so it is left out (`#error(#notFound)` taken from `#error(#notFound)` leaves `#error`
    /// of nothing), and a tag the rest adds again is there once. A union whose members are all as they were, `applied`
    /// being `items` itself, and need no splicing, is `union` itself.
    let splice (union: Ty) (items: Ty list) (applied: Ty list) : Ty =
        if obj.ReferenceEquals(applied, items) && asTheyAre items then union
        else
            let spliced =
                applied
                |> List.collect (fun member' ->
                    match unalias member' with
                    | TyUnion inner -> inner
                    | TyTag _ as tag -> [ tag ]
                    | _ -> [ member' ])
                |> List.filter (function TyTag(_, Some (TyUnion [])) -> false | _ -> true)
                |> Ty.distinct
            match spliced with
            // A union with a member that failed to check is an error too, and so agrees with everything.
            | _ when spliced |> List.exists isError -> errorType
            | [ single ] when items.Length > 1 -> single
            | _ -> TyUnion spliced
