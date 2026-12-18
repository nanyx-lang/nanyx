namespace NyxCompiler

/// The rests made up for joins: a closed tag union given where a variable is expected is bound to the variable open to
/// more, through a rest of the kind `JoinRest`, so that a union given for the variable later widens it to the join of
/// the two, rather than whichever of the two constraints is solved first fixing it (#4038).
module JoinRests =
    /// `ty`, given where a plain variable is expected, with each closed tag union in it, in its records' fields and in its
    /// tags' payloads, open to more through a rest `fresh` makes.
    let rec opened (fresh: unit -> Ty) (ty: Ty) : Ty =
        let openedTag item =
            match item with
            | TyTag(name, Some payload) -> TyTag(name, Some (opened fresh payload))
            | _ -> item
        match ty with
        | TyRecord(fields, order) -> TyRecord(fields |> Map.map (fun _ field -> opened fresh field), order)
        | TyTag _ -> TyUnion [ openedTag ty; fresh () ]
        | TyUnion (_ :: _ as items) when items |> List.forall (function TyTag _ -> true | _ -> false) ->
            TyUnion((items |> List.map openedTag) @ [ fresh () ])
        | _ -> ty

    /// The rests made up for joins in `ty`, each once.
    let inType (ty: Ty) : TyVar list =
        let rec collect (acc: TyVar list) ty =
            match ty with
            | TyVar ({ Kind = JoinRest } as v) -> if acc |> List.exists (fun seen -> seen.Id = v.Id) then acc else v :: acc
            | _ -> Ty.fold collect acc ty
        collect [] ty |> List.rev
