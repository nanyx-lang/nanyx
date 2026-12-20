namespace NyxCompiler

open Parser.Program

/// The types of a module's nodes as the compiles of the modules that inline its definitions read them (see
/// `Compiler.compileChecked`): each resolved by the module's own substitution, once, however many modules import it and
/// however many builds compile them. A build after an edit compiles again each file the edit reached, and each of those
/// inlines the definitions of every module it imports, most of which the edit didn't reach.
module internal InlinedTypes =
    /// What each type a module's check gave a node resolves to, by the type itself, for as long as the check is kept.
    let private resolved =
        System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, System.Collections.Concurrent.ConcurrentDictionary<Ty, Ty>>()

    /// `ty`, a type the check `from` gave one of its nodes, resolved by its substitution.
    let resolve (from: CheckedModule) (ty: Ty) : Ty =
        let ofModule = resolved.GetValue(from, fun _ -> System.Collections.Concurrent.ConcurrentDictionary<Ty, Ty>(HashIdentity.Reference))
        match ofModule.TryGetValue ty with
        | true, known -> known
        | false, _ ->
            let known = Unifier.apply from.Subst ty
            ofModule.[ty] <- known
            known

    /// The types of `nodes`, those of the definitions a module inlines, each resolved by the first of `imported` whose
    /// table `raw` has it. A node is one module's alone, and the nodes come a definition at a time, so one is nearly
    /// always in the module the node before it was in: that is looked in first, before each module in turn, which is
    /// read only if the node is in none before it.
    let ofNodes (imported: Lazy<Result<CheckedModule, 'error>> list) (raw: CheckedModule -> Map<NodeId, Ty>) (nodes: NodeId seq) : Map<NodeId, Ty> =
        let inModule (from: CheckedModule) id = raw from |> Map.tryFind id |> Option.map (fun ty -> id, resolve from ty)
        let last = ref None
        nodes
        |> Seq.choose (fun id ->
            match last.Value |> Option.bind (fun from -> inModule from id) with
            | Some _ as found -> found
            | None ->
                imported
                |> List.tryPick (fun read ->
                    match read.Value with
                    | Ok from ->
                        let found = inModule from id
                        if found.IsSome then last.Value <- Some from
                        found
                    | Error _ -> None))
        |> Map.ofSeq
