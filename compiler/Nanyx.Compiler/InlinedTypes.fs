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
    /// `found` is told the module each definition's nodes were found in, if they were in one.
    let private ofDefinitions
        (imported: (string * Lazy<Result<CheckedModule, 'error>>) list)
        (found: 'definition -> CheckedModule -> unit)
        (definitions: ('definition * NodeId seq) seq)
        : (NodeId * Ty) seq * (NodeId * Ty) seq =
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
        for definition, nodes in definitions do
            let mutable home = None
            for id in nodes do
                if home.IsNone then
                    home <- homeOf id
                    home |> Option.iter (fun home ->
                        last.Value <- Some home
                        found definition home)
                match home with
                | Some home ->
                    home.RawExprTypes |> Map.tryFind id |> Option.iter (fun ty -> exprTypes.Add((id, resolve home ty)))
                    home.RawCalleeTypes |> Map.tryFind id |> Option.iter (fun ty -> calleeTypes.Add((id, resolve home ty)))
                | None -> ()
        exprTypes, calleeTypes

    /// The definitions a program inlined when it was last compiled, with the types of their nodes in the two tables
    /// a compile takes, how many nodes the tables had when they were last gathered afresh, and how many have been
    /// added since.
    type private Gathered =
        { Definitions: System.Collections.Generic.HashSet<TopLevelItem>
          ExprTypes: Map<NodeId, Ty>
          CalleeTypes: Map<NodeId, Ty>
          Afresh: int
          Added: int }

    /// What was gathered for each program this process compiled last, by its root: a build after an edit gathers
    /// only the definitions it has that the build before didn't (see Step 4.3.2, in The compiler's architecture).
    let private gathered = System.Collections.Concurrent.ConcurrentDictionary<string, Gathered>()

    /// How many programs' tables are kept before all are let go.
    let private keptPrograms = 16

    /// The module each inlined definition's nodes were found in, kept with the definition, which is its module's for
    /// as long as the module's check is kept.
    let private homes = System.Runtime.CompilerServices.ConditionalWeakTable<TopLevelItem, CheckedModule>()

    /// What a compile of the program whose root is `root` takes from `imported`, the modules its compilation has by
    /// key, for `definitions`, the definitions it inlines (see `Inlined`); `nodesOf` gives the nodes of one. A module
    /// whose check is kept gives the program the same definitions, the same objects, at each build, so the tables are
    /// those of the build before with the types of the nodes of the definitions that are new, or whose module was
    /// checked again. The nodes of the definitions those replace stay in the tables, where nothing looks for them, a
    /// node's id being no other's, until they could outnumber the rest, and the tables are gathered afresh.
    let ofProgram
        (root: string)
        (imported: (string * Lazy<Result<CheckedModule, 'error>>) list)
        (definitions: TopLevelItem list)
        (nodesOf: System.Collections.Generic.HashSet<NodeId> -> TopLevelItem -> NodeId seq)
        : Inlined =
        let now = System.Collections.Generic.HashSet<TopLevelItem>(definitions, HashIdentity.Reference)
        let gather (definitions: TopLevelItem list) =
            // Each node once, whichever definition it is met in first.
            let met = System.Collections.Generic.HashSet<NodeId>()
            let found (definition: TopLevelItem) (home: CheckedModule) = homes.AddOrUpdate(definition, home)
            ofDefinitions imported found (definitions |> Seq.map (fun definition -> definition, nodesOf met definition))
        let adding (table: Map<NodeId, Ty>) (entries: (NodeId * Ty) seq) = entries |> Seq.fold (fun acc (id, ty) -> Map.add id ty acc) table
        let afresh () =
            let exprTypes, calleeTypes = gather definitions
            { Definitions = now; ExprTypes = Map.ofSeq exprTypes; CalleeTypes = Map.ofSeq calleeTypes; Afresh = Seq.length exprTypes; Added = 0 }
        let result =
            match gathered.TryGetValue root with
            | true, last ->
                // A definition is gathered again unless the module it was found in is one the compilation has, the
                // same check: a module checked again may give a definition it kept, the same object, other types.
                let has = System.Collections.Generic.HashSet<CheckedModule>(HashIdentity.Reference)
                for _, read in imported do
                    if read.IsValueCreated then
                        match read.Value with
                        | Ok home -> has.Add home |> ignore
                        | Error _ -> ()
                let stands (definition: TopLevelItem) =
                    last.Definitions.Contains definition
                    && match homes.TryGetValue definition with
                       | true, home -> has.Contains home
                       | false, _ -> false
                let come = definitions |> List.filter (stands >> not)
                if come.IsEmpty && last.Definitions.Count = now.Count then last
                else
                    let exprTypes, calleeTypes = gather come
                    let added = last.Added + Seq.length exprTypes
                    // What was added stands for as much again that is in the tables for definitions the program no
                    // longer has: once that could be more than the tables held afresh, they are gathered afresh.
                    if come.Length * 2 > definitions.Length || added > last.Afresh + 10000 then afresh ()
                    else { last with Definitions = now; ExprTypes = adding last.ExprTypes exprTypes; CalleeTypes = adding last.CalleeTypes calleeTypes; Added = added }
            | false, _ -> afresh ()
        if gathered.Count >= keptPrograms && not (gathered.ContainsKey root) then gathered.Clear()
        gathered.[root] <- result
        let from = System.Collections.Generic.HashSet<CheckedModule>(HashIdentity.Reference)
        for definition in definitions do
            match homes.TryGetValue definition with
            | true, home -> from.Add home |> ignore
            | false, _ -> ()
        { ExprTypes = result.ExprTypes
          CalleeTypes = result.CalleeTypes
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
