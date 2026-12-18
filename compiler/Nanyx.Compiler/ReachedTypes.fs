namespace NyxCompiler

/// The types an import's exported values name that the module doesn't export, as a type it imports itself, or a private
/// one of its own (#3484). The importer can't write them, but a value of one reaches it all the same, through a call of
/// the function that gives it, and a definition the compiler derives for it there, as the `ToString` that `println`
/// requires, is written with the type's name (see `StructuralInstances`). So an import carries each in under a name of
/// its own that no code can write, which the derived definition uses.
module internal ReachedTypes =
    /// Whether `info` defines the type `ty` names at its top, a nominal type or an alias.
    let private defines (ty: Ty) (info: TypeDefInfo) =
        match ty with
        | TyNominal(nominal, _, _, _) -> info.IsNominal && TypeDefInfo.nominalId info = nominal
        | TyAlias(name, _, _) -> not info.IsNominal && info.Name = name
        | _ -> false

    /// The definitions in `typeDefs`, the types the imported module sees, of the types `tys` name, and those they name in
    /// turn, that `exported` doesn't hold, each once.
    let ofTypes (typeDefs: Map<string, TypeDefInfo>) (exported: Map<string, TypeDefInfo>) (tys: Ty seq) : TypeDefInfo list =
        let found = System.Collections.Generic.List<TypeDefInfo>()
        let visited = System.Collections.Generic.HashSet<string>()
        let rec visit (ty: Ty) =
            let key =
                match ty with
                | TyNominal(nominal, _, _, _) -> Some $"nominal {nominal.Home} {nominal.Name}"
                | TyAlias(name, _, _) -> Some $"alias {name}"
                | _ -> None
            match key with
            | Some key when not (visited.Add key) -> ()
            | Some _ ->
                let known = typeDefs |> Map.tryPick (fun _ info -> if defines ty info then Some info else None)
                match known with
                | Some info when not (exported |> Map.exists (fun _ other -> defines ty other)) ->
                    found.Add info
                    visit info.Underlying
                | _ -> ()
                Ty.fold (fun () child -> visit child) () ty
            | None -> Ty.fold (fun () child -> visit child) () ty
        Seq.iter visit tys
        List.ofSeq found

    /// `typeDefs`, the types an importer sees, with each of `reached` that none of them defines already, under a name no
    /// code can write.
    let addTo (reached: TypeDefInfo list) (typeDefs: Map<string, TypeDefInfo>) : Map<string, TypeDefInfo> =
        reached
        |> List.fold
            (fun (acc: Map<string, TypeDefInfo>) info ->
                let alreadyThere =
                    acc |> Map.exists (fun _ other -> other.IsNominal = info.IsNominal && other.Name = info.Name && other.Home = info.Home)
                if alreadyThere then acc else acc |> Map.add $"__reached_{info.Name}_{acc.Count}" info)
            typeDefs
