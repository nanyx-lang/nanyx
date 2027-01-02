namespace NyxCompiler

open Parser.Program

/// The types a module's check gave its nodes, resolved: each by the module's own substitution, once, however many
/// programs reach the module and however many builds compile them.
module internal CheckedTypes =
    /// What each type a module's check gave a node resolves to, by the type itself, for as long as the check is kept.
    let private resolved =
        System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, System.Collections.Concurrent.ConcurrentDictionary<Ty, Ty>>()

    /// What resolves a type the check `from` gave one of its nodes, by its substitution: for one who resolves many,
    /// which finds the check's table once.
    let resolver (from: CheckedModule) : Ty -> Ty =
        let ofModule = resolved.GetValue(from, fun _ -> System.Collections.Concurrent.ConcurrentDictionary<Ty, Ty>(HashIdentity.Reference))
        fun ty ->
            match ofModule.TryGetValue ty with
            | true, known -> known
            | false, _ ->
                let known = Unifier.apply from.Subst ty
                ofModule.[ty] <- known
                known

    /// `ty`, a type the check `from` gave one of its nodes, resolved by its substitution.
    let resolve (from: CheckedModule) (ty: Ty) : Ty = resolver from ty

/// The program a module is the root of, gathered from the modules it reaches (see Stages 1 and 2, in steps, in The
/// compiler's architecture): what each module says of itself, put together, in place of what each import carried of
/// the modules behind it.
module internal ProgramGathering =

    /// The modules reached through `imports`, the modules a module merged (see `CheckedModule.Imports`): each after
    /// the modules it imports, in the order it imports them, and each once. So their order is the program's alone to
    /// say, whatever was checked first: the prelude comes first, since every module imports it first. `checkedAt`
    /// gives a module by its `originKey`, and `key` is the module that asks, which is not among them.
    let modules (checkedAt: string -> CheckedModule option) (key: string) (imports: string list) : CheckedModule list =
        let visited = System.Collections.Generic.HashSet<string>([ key ])
        let reached = ResizeArray<CheckedModule>()
        let rec visit (imported: string) =
            if visited.Add imported then
                match checkedAt imported with
                | Some checkedModule ->
                    for further in checkedModule.Imports do visit further
                    reached.Add checkedModule
                | None -> ()
        for imported in imports do visit imported
        List.ofSeq reached

    /// What the backend is told of each module, kept with the module's check: asked again of a check that is kept, it
    /// is the same.
    let private keptSources = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, ProgramSource>()

    /// The check each `ProgramSource` this process made was made for, by the source itself, the object: what is read
    /// of a source's nodes is read from its check (see `ProgramSources`). A source is data, which is written to
    /// files, and a check is not.
    let private checks = System.Runtime.CompilerServices.ConditionalWeakTable<ProgramSource, CheckedModule>()

    /// The check `source` was made for; none for a source this process didn't make, as one read back from a file.
    let checkOf (source: ProgramSource) : CheckedModule option =
        match checks.TryGetValue source with
        | true, checkedModule -> Some checkedModule
        | false, _ -> None

    /// The number of the last check a `ProgramSource` was made for.
    let private lastCheck = ref 0L

    /// The modules reached through `imports`, in the order `modules` gives them, each as the backend is told of it
    /// (see `ProgramSource`).
    let sources (checkedAt: string -> CheckedModule option) (key: string) (imports: string list) : ProgramSource list =
        let visited = System.Collections.Generic.HashSet<string>([ key ])
        let reached = ResizeArray<ProgramSource>()
        let rec visit (imported: string) =
            if visited.Add imported then
                match checkedAt imported with
                | Some checkedModule ->
                    for further in checkedModule.Imports do visit further
                    reached.Add(
                        keptSources.GetValue(checkedModule, fun _ ->
                            let source =
                                { Key = imported
                                  Check = System.Threading.Interlocked.Increment(&lastCheck.contents)
                                  Imports = checkedModule.Imports
                                  Definitions = Set.ofSeq (ModuleLinking.ownProgramNames checkedModule) }
                            checks.Add(source, checkedModule)
                            source))
                | None -> ()
        for imported in imports do visit imported
        List.ofSeq reached

    /// The modules reached through `imports`, as `modules` gives them, but each before the modules it imports: the
    /// order a program's tests and its component's exports are in, the root's own first.
    let modulesFromTheRoot (checkedAt: string -> CheckedModule option) (key: string) (imports: string list) : CheckedModule list =
        let visited = System.Collections.Generic.HashSet<string>([ key ])
        let reached = ResizeArray<CheckedModule>()
        let rec visit (imported: string) =
            if visited.Add imported then
                match checkedAt imported with
                | Some checkedModule ->
                    reached.Add checkedModule
                    for further in checkedModule.Imports do visit further
                | None -> ()
        for imported in imports do visit imported
        List.ofSeq reached

    /// Whether each module holds a measured value, kept with its check (see `holdsMeasuredValue`).
    let private measured = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, obj>()

    /// Whether `checkedModule` holds a measured value (see `MeasuredText.holdMeasured`), which is found by looking
    /// through the type of each of its nodes: kept with its check, so that a program gathered again after an edit
    /// looks through the modules checked again and no other.
    let private holdsMeasuredValue (checkedModule: CheckedModule) : bool =
        unbox (measured.GetValue(checkedModule, fun checkedModule -> box (MeasuredText.holdMeasured checkedModule.Subst checkedModule.RawExprTypes.Values)))

    /// Whether a module of `reached` that holds a measured value (see `MeasuredText.holdMeasured`) has tests, its own
    /// or those of a module it reaches: a test's `assert` may write such a value with `dbg`'s printers, which a
    /// program that runs the tests then keeps.
    let holdsMeasured (checkedAt: string -> CheckedModule option) (reached: CheckedModule list) : bool =
        reached |> List.exists (fun checkedModule -> not checkedModule.OwnTests.IsEmpty)
        && reached
           |> List.exists (fun checkedModule ->
               (not checkedModule.OwnTests.IsEmpty
                || modules checkedAt "" checkedModule.Imports |> List.exists (fun further -> not further.OwnTests.IsEmpty))
               && holdsMeasuredValue checkedModule)

    /// How many programs were gathered, where `countingPrograms` asks for it.
    let private programs = System.Threading.AsyncLocal<int ref option>()

    /// Runs `action`, giving what it gives and how many programs it gathered (see `items`), on its own thread and
    /// those it starts: for the test that a module checked for an import gathers none.
    let countingPrograms (action: unit -> 'T) : 'T * int =
        let count = ref 0
        programs.Value <- Some count
        try action (), count.Value
        finally programs.Value <- None

    /// The definitions of `reached`, as a program holds them (see `ModuleLinking.ownProgramItems`), in its order. A
    /// program is its root's: only the module a compilation is of gathers one.
    let items (reached: CheckedModule list) : TopLevelItem list =
        programs.Value |> Option.iter (fun count -> System.Threading.Interlocked.Increment(&count.contents) |> ignore)
        reached |> List.collect ModuleLinking.ownProgramItems

    /// What the modules of `reached` each say of their own definitions, by `own`, by the names a program holds them
    /// under, as one table. No name is two modules', but for the standard library's that the compiler calls by their
    /// names, of which the first is kept, as its definition is (see `ModuleLinking.distinctDefinitions`).
    let byName (own: CheckedModule -> Map<string, 'value>) (reached: CheckedModule list) : Map<string, 'value> =
        reached
        |> List.fold (fun gathered checkedModule ->
            own checkedModule |> Map.fold (fun gathered name value -> if gathered |> Map.containsKey name then gathered else gathered |> Map.add name value) gathered) Map.empty

    /// What the modules of `reached` each say of their own nodes, by `own`, as one table. No node is two modules'.
    let byNode (own: CheckedModule -> Map<NodeId, 'value>) (reached: CheckedModule list) : Map<NodeId, 'value> =
        reached |> List.fold (fun gathered checkedModule -> gathered |> ImportMerging.addEntries (own checkedModule)) Map.empty

/// What the check of a program's source module found of the module's nodes, for the backend, which compiles a
/// program a definition at a time (see N5 by definition, in The compiler's architecture). It is read from the
/// check, which the process keeps while the module is as it was, and is nothing of a build: each type is resolved
/// the first time it is asked for, and is the same object however many builds ask.
///
/// A program that gives a name to a context of its own that one of the module's contexts has reads the module's
/// under another name (see `ShadowedContexts`), so a module's types are read as a program names them.
[<Sealed>]
type SourceNodes internal (checkedModule: CheckedModule, renames: Map<string, string>) =
    let resolve = CheckedTypes.resolver checkedModule
    let resolved (ty: Ty) : Ty = if renames.IsEmpty then resolve ty else ShadowedContexts.renameTy renames (resolve ty)

    /// The type the check gave `node`; none for a node it gave no type.
    member _.ExprType(node: NodeId) : Ty option =
        match checkedModule.RawExprTypes.TryGetValue node with
        | true, ty -> Some(resolved ty)
        | false, _ -> None

    /// The type of the function the call or pipe at `node` calls; none for a node that is neither.
    member _.CalleeType(node: NodeId) : Ty option =
        match checkedModule.RawCalleeTypes.TryGetValue node with
        | true, ty -> Some(resolved ty)
        | false, _ -> None

    /// What the associated types of the contexts the callee of the call at `node` requires are there, by the names
    /// the callee's signature gives them (see `TypedModule.AssociatedArguments`); none for a node that has none.
    member _.AssociatedArguments(node: NodeId) : Map<string, Ty> option = checkedModule.OwnAssociatedArguments |> Map.tryFind node

    /// Where the call or pipe at `node` finds each parameterised context its callee requires (see
    /// `TypedModule.ContextInstances`), as the program names the definitions they are made of; none for a node that
    /// finds none. An instance made of the instances of its parts names them by numbers that are no node's, which
    /// are asked for here as a node is.
    member _.Instances(node: NodeId) : ContextInstance option list option =
        ModuleLinking.ownProgramInstances checkedModule
        |> Map.tryFind node
        |> Option.map (fun found -> if renames.IsEmpty then found else found |> List.map (Option.map (ShadowedContexts.renameInstance renames)))

[<RequireQualifiedAccess>]
module ProgramSources =
    /// What the check of `source`, a source module of the program `program` is the root of, found of its nodes;
    /// none for a source whose check this process doesn't hold, as one read back from a file.
    let nodesOf (program: TypedModule) (source: ProgramSource) : SourceNodes option =
        ProgramGathering.checkOf source
        |> Option.map (fun checkedModule ->
            let home (name: string) = program.TypeDefs |> Map.tryFind name |> Option.map _.Home
            SourceNodes(checkedModule, ShadowedContexts.renamesOf home checkedModule.Typed.TypeDefs))
/// A checked module as the root of a program, which is what the backend compiles.
[<RequireQualifiedAccess>]
module RootProgram =
    let private kept = System.Runtime.CompilerServices.ConditionalWeakTable<TypedModule, TypedModule>()

    /// `typed` with its own definitions under their names, as those of the modules it reaches are (see
    /// `ModuleLinking.rootProgram`): worked out once for it, and itself where it is so already. The tools read a
    /// module as it is written, so this is asked for where code is generated and nowhere before. A definition's
    /// expressions may be nested deeper than the stack of the thread that asks.
    let ofModule (typed: TypedModule) : TypedModule =
        match typed.Root with
        | None -> typed
        | Some root when root.Renames.IsEmpty -> typed
        | Some _ -> kept.GetValue(typed, fun typed -> Nanyx.LargeStack.run (fun () -> ModuleLinking.rootProgram typed))