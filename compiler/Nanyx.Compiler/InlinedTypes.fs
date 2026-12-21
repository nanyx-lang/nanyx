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

    /// What a compile takes from the modules its compilation has, for the definitions the module inlines.
    type Inlined =
        { ExprTypes: Map<NodeId, Ty>
          CalleeTypes: Map<NodeId, Ty>
          /// The modules the inlined definitions are from, those a node of theirs was found in, in the compilation's
          /// order: the same whatever else the process has read.
          From: CheckedModule list }
    /// The types of the nodes of `definitions`, each the nodes of one definition a module inlines, in the two tables a
    /// module keeps them in, each resolved by the module it is from, with each such module added to `from`. A
    /// definition is one module's, so its module is found once, as the first of `imported`, the modules the
    /// compilation has by key, with a type for a node of it, and every node after is looked up there alone: the
    /// module of the definition before is tried first, since definitions come a module at a time. Most nodes have no
    /// callee's type, and some no type at all: looked for one by one, each of those went through every module the
    /// compilation has, which for a package's test build was three quarters of a second of every build. A module not
    /// read yet is read only if the node could be its (see `CheckedLibrary.mayHold`), or a node with no type would
    /// have every module of the standard library read.
    let private ofDefinitions
        (imported: (string * Lazy<Result<CheckedModule, 'error>>) list)
        (from: System.Collections.Generic.HashSet<CheckedModule>)
        (definitions: NodeId seq seq)
        : Map<NodeId, Ty> * Map<NodeId, Ty> =
        let exprTypes = ResizeArray<NodeId * Ty>()
        let calleeTypes = ResizeArray<NodeId * Ty>()
        let last = ref None
        let homeOf (id: NodeId) =
            let has (home: CheckedModule) = home.RawExprTypes.ContainsKey id
            match last.Value with
            | Some home when has home -> Some home
            | _ ->
                imported
                |> List.tryPick (fun (key, read) ->
                    if not read.IsValueCreated && not (CheckedLibrary.mayHold key id) then None
                    else
                        match read.Value with
                        | Ok home when has home -> Some home
                        | _ -> None)
        for nodes in definitions do
            let mutable home = None
            for id in nodes do
                if home.IsNone then
                    home <- homeOf id
                    home |> Option.iter (fun found ->
                        last.Value <- Some found
                        from.Add found |> ignore)
                match home with
                | Some found ->
                    found.RawExprTypes |> Map.tryFind id |> Option.iter (fun ty -> exprTypes.Add((id, resolve found ty)))
                    found.RawCalleeTypes |> Map.tryFind id |> Option.iter (fun ty -> calleeTypes.Add((id, resolve found ty)))
                | None -> ()
        Map.ofSeq exprTypes, Map.ofSeq calleeTypes

    /// What a compile of a module that inlines `definitions`, each the nodes of one definition, takes from `imported`,
    /// the modules its compilation has by key (see `Inlined`).
    let ofModules (imported: (string * Lazy<Result<CheckedModule, 'error>>) list) (definitions: NodeId seq seq) : Inlined =
        let from = System.Collections.Generic.HashSet<CheckedModule>(HashIdentity.Reference)
        let exprTypes, calleeTypes = ofDefinitions imported from definitions
        { ExprTypes = exprTypes
          CalleeTypes = calleeTypes
          From =
            imported
            |> List.choose (fun (_, read) ->
                if not read.IsValueCreated then None
                else
                    match read.Value with
                    | Ok home when from.Contains home -> Some home
                    | _ -> None) }

    /// The modules of `imported` that may have a context the program gives another's name to (see `ShadowedContexts`):
    /// each one read already, and of those not read yet, which are read for it, only the ones the checked library says
    /// could have one (see `CheckedLibrary.mayRename`). `program` gives the home of the module's own type of a name.
    let renaming (imported: (string * Lazy<Result<CheckedModule, 'error>>) list) (program: string -> ModuleOrigin option) : CheckedModule list =
        imported
        |> List.choose (fun (key, read) ->
            if read.IsValueCreated || CheckedLibrary.mayRename key program then
                match read.Value with
                | Ok home -> Some home
                | Error _ -> None
            else None)
