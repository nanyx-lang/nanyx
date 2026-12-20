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

    /// The types of `nodes`, those of the definitions a module inlines, each resolved by the first of `imported`, the
    /// modules the compilation has by key, whose table `raw` has it; each module a node is found in is added to
    /// `from`. A node is one module's alone, and the nodes come a definition at a time, so one is nearly always in the
    /// module the node before it was in: that is looked in first, before each module in turn. A module not read yet
    /// is read only if the node is in none before it and could be its (see `CheckedLibrary.mayHold`): a node with no
    /// type, which is in no module, would otherwise have every module of the standard library read.
    let ofNodes
        (imported: (string * Lazy<Result<CheckedModule, 'error>>) list)
        (from: System.Collections.Generic.HashSet<CheckedModule>)
        (raw: CheckedModule -> Map<NodeId, Ty>)
        (nodes: NodeId seq)
        : Map<NodeId, Ty> =
        let inModule (home: CheckedModule) id = raw home |> Map.tryFind id |> Option.map (fun ty -> id, resolve home ty)
        let last = ref None
        nodes
        |> Seq.choose (fun id ->
            match last.Value |> Option.bind (fun home -> inModule home id) with
            | Some _ as found -> found
            | None ->
                imported
                |> List.tryPick (fun (key, read) ->
                    if not read.IsValueCreated && not (CheckedLibrary.mayHold key id) then None
                    else
                        match read.Value with
                        | Ok home ->
                            let found = inModule home id
                            if found.IsSome then
                                last.Value <- Some home
                                from.Add home |> ignore
                            found
                        | Error _ -> None))
        |> Map.ofSeq

    /// What a compile takes from the modules its compilation has, for the definitions the module inlines.
    type Inlined =
        { ExprTypes: Map<NodeId, Ty>
          CalleeTypes: Map<NodeId, Ty>
          /// The modules the inlined definitions are from, those a node of theirs was found in, in the compilation's
          /// order: the same whatever else the process has read.
          From: CheckedModule list
          /// The modules that may have a context the program gives another's name to (see `ShadowedContexts`): each one
          /// read already, and of those not read yet, which are read for it, only the ones the checked library says
          /// could have one (see `CheckedLibrary.mayRename`).
          Renaming: CheckedModule list }

    /// What a compile of a module that inlines the definitions `nodes` are of takes from `imported`, the modules its
    /// compilation has by key (see `Inlined`); `program` gives the home of the module's own type of a name.
    let ofModules (imported: (string * Lazy<Result<CheckedModule, 'error>>) list) (program: string -> ModuleOrigin option) (nodes: NodeId seq) : Inlined =
        let from = System.Collections.Generic.HashSet<CheckedModule>(HashIdentity.Reference)
        let exprTypes = ofNodes imported from _.RawExprTypes nodes
        let calleeTypes = ofNodes imported from _.RawCalleeTypes nodes
        let checkedOf (read: Lazy<Result<CheckedModule, 'error>>) = match read.Value with Ok home -> Some home | Error _ -> None
        { ExprTypes = exprTypes
          CalleeTypes = calleeTypes
          From = imported |> List.choose (fun (_, read) -> if read.IsValueCreated then checkedOf read |> Option.filter from.Contains else None)
          Renaming = imported |> List.choose (fun (key, read) -> if read.IsValueCreated || CheckedLibrary.mayRename key program then checkedOf read else None) }
