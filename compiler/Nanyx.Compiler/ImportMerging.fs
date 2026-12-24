namespace NyxCompiler

open System
open System.IO
open Parser.Program
open NyxCompiler.ExpressionRewrites
open NyxCompiler.ModuleOrigins

/// Merging the modules a module imports into it, one import at a time: what `Compiler.typecheckModule` checks the
/// module's own definitions against.
module internal ImportMerging =
    /// What a module's imports have brought in so far, as `typecheckModule` merges them one by one.
    type MergedImports =
        { Env: TypeEnv
          State: NyxCompiler.Infer.InferState
          Errors: Diagnostic list
          /// The errors of the modules imported that are each compiled to a trap where it was found (see
          /// `CheckedModule.ImportedErrors`), through the import that brings them in: such a module is imported, and
          /// a debug build runs up to the trap (#2967).
          DeferredImportErrors: Diagnostic list
          Inlined: TopLevelItem list
          /// Kept apart and inlined last, so that where an explicit import defines the same name, its definition is kept.
          PreludeInlined: TopLevelItem list
          PreludeTypeNames: Set<string>
          /// The types of the definitions in `Inlined`, by name: the first import's where two give one, as
          /// `ModuleLinking.distinctDefinitions` keeps its definition. An import's types include those it inlined from
          /// the prelude, which must not take the place of an earlier import's (#3461).
          InlinedTypes: Map<string, Ty>
          /// The types of the definitions in `PreludeInlined`, which those of `InlinedTypes` replace.
          PreludeInlinedTypes: Map<string, Ty>
          /// Where the calls in the imported modules' definitions, which are inlined, find their instances.
          InlinedInstances: Map<NodeId, ContextInstance option list>
          InlinedAssociatedArguments: Map<NodeId, Map<string, Ty>>
          /// The instances the `use`s in the imported modules' definitions load.
          InlinedUseContexts: Map<NodeId, TypeExpr>
          /// The types of the defs the imports bring in, with the contexts they require (see `ImportedContextTypes`).
          ImportedContextTypes: Map<SymbolId, Ty * Ty list>
          /// The contexts of the inlined definitions, by the names they are inlined under (see `TypedModule.DeclaredContexts`).
          InlinedContexts: Map<string, Ty list>
          /// The types of the module each def the imports bring in is from, by the def's symbol: the contexts its type
          /// names are that module's, which another of the name may take the place of (see `ShadowedContexts`).
          ContextHomes: Map<SymbolId, Map<string, TypeDefInfo>>
          /// Whether a module declares contexts the module's host provides, which importing it makes ambient (see
          /// `providesContexts`).
          ProvidesContexts: ModuleOrigin -> bool
          /// The module's host's root module as an import names it (`nanyx.cli.host/cli.host`), if it has a host.
          HostImport: string option
          /// The members of the ambient contexts carried in with imported functions, with the definitions that stand in for them.
          CarriedAmbientMembers: AmbientMember list
          /// The definitions the modules imported export from a component, by the names they are inlined under.
          ComponentExports: ComponentExport list
          /// The tests of the modules imported, by the names they are inlined under.
          Tests: Test list
          /// The modules that bring each name in unqualified, by the module's key, with the name of the module.
          /// The prelude is not one of them: a name it shares with an import is the import's, not ambiguous.
          UnqualifiedSources: Map<string, (string * string) list>
          ImportedFiles: Map<SymbolId, ImportedFile>
          /// The module's re-exports as each is merged, with the module it re-exports from.
          ReExports: ReExported list
          /// The modules merged, by `originKey`.
          Merged: Set<string>
          /// Whether a module whose tests the importer runs, as a test build's root runs the program's, holds a measured value
          /// (see `MeasuredText.holdMeasured`): a test's `assert` may write one with `dbg`'s printers there.
          HoldsMeasured: bool
          /// The names the definitions inlined are written by, by the names they are inlined under (see
          /// `TypedModule.WrittenNames`).
          WrittenNames: Map<string, string> }

    /// The modules each host's prelude re-exports from, by the prelude's file, as `originKey`s.
    let private preludeSources = System.Collections.Concurrent.ConcurrentDictionary<string, Set<string>>()

    /// Whether a module, by its origin, declares contexts that `host` provides: those its prelude re-exports from, as
    /// the console host's re-exports `nanyx.cli/console`'s `Console`. Importing one binds the names of its contexts' members,
    /// so that the contexts are ambient. A module with no host, a library's, sees no context as a host's.
    let providesContexts (host: Host option) (hostModules: PackageModules option) : ModuleOrigin -> bool =
        let sources =
            match host, hostModules with
            | Some host, Some modules ->
                match host.Prelude |> Option.bind (fun prelude -> modules.Modules |> Map.tryFind prelude) with
                | Some (file :: _) ->
                    preludeSources.GetOrAdd(file, fun file ->
                        match parseModuleFile file (SharedFiles.readText file) with
                        | Result.Ok items ->
                            ModuleLinking.reExportsOf items
                            |> List.choose (fun item ->
                                match StandardLibrary.tryModuleName item, item.Source with
                                | Some name, _ -> Some (originKey (StandardLibraryModule name))
                                | None, ModuleImport name ->
                                    PackageModules.resolveWithin modules item name |> Result.toOption |> Option.map (SourceFile >> originKey)
                                | None, PathImport _ -> None)
                            |> Set.ofList
                        | Result.Error _ -> Set.empty)
                | _ -> Set.empty
            | _ -> Set.empty
        fun origin -> sources.Contains (originKey origin)

    /// The members of the module's ambient contexts, each with the imported definition that stands in for it, as the
    /// type checker found them (see `InferState.AmbientMembers`), then those of the contexts carried in (`carried`).
    let ambientMembers (state: NyxCompiler.Infer.InferState) (carried: AmbientMember list) : AmbientMember list =
        let own =
            state.AmbientMembers
            |> Map.values
            |> Seq.map snd
            |> Seq.distinct
            |> Seq.sort
            |> Seq.collect (fun context ->
                state.TypeDefs.[context].Members
                |> Map.keys
                |> Seq.map (fun memberName -> { Context = context; Member = memberName; Definition = AmbientMember.definitionName context memberName }))
            |> List.ofSeq
        own @ carried |> List.distinct

    /// What an import of a module brings in that doesn't depend on what the importer has merged before it: worked out
    /// once for each checked module and each way of importing it (see `contributionOf`), and merged into each importer
    /// as it is (see `mergeImport`).
    type private ImportContribution =
        { ExportedValues: Set<string>
          /// The exported values the import brings in, as it selects them.
          SelectedValues: Set<string>
          /// The exported types and contexts the import brings in, as it selects them.
          SelectedTypes: Set<string>
          ExportedTypeDefs: Map<string, TypeDefInfo>
          /// The types the exported values' types name that the module doesn't export (see `ReachedTypes`).
          ReachedTypeDefs: TypeDefInfo list
          Exports: Map<string, Symbol>
          ExportedSymbols: Map<SymbolId, Symbol>
          ExportedTypeSymbols: Map<SymbolId, Symbol>
          /// The values the import brings into the importer's scope: each by the name it is imported as, with its symbol
          /// and its type quantified (see `ModuleLinking.quantifyImported`).
          Declared: (string * SymbolId option * TypeScheme) list
          /// The names of the values it brings in, as imported, which take the place of those brought in before.
          Replaced: Set<string>
          ContextRequirements: (string * TypeExpr list) list
          ContextSignatures: (string * TypeExpr) list
          Units: (string * UnitInfo) list
          /// The names of the contexts the imported definitions require.
          RequiredContextNames: string list
          /// The types those contexts are of, and those of the types of the definitions that require them, by the names the
          /// imported module knows them by: `Msg` and `Model`, for a `[Later(Msg)] Model -> Model`. For the root of a
          /// program made of parts (see `EntryRoots`), which describes the program's types for its host in place of the
          /// part's module, all the types that module sees.
          CarriedTypeDefs: (string * TypeDefInfo) list
          /// The names of the contexts it brings in that its host provides, as imported.
          HostContexts: string list
          /// The names of types it brings in that the module gives from its blocks (see
          /// `InferState.ImportedBlockNames`).
          BlockNames: (string * (SymbolId * string)) list
          /// Each value it brings in whose definition is inlined under another name than the importer writes it by:
          /// the name it is written by, its symbol, and that name (see `InferState.ImportedNames`).
          InlinedNames: (string * SymbolId * string) list
          KeepsDimension: Set<SymbolId>
          CheckedRests: (SymbolId * Map<Identifier, int list>) list
          ParameterDefaults: (SymbolId * NamedDefaults) list
          ParameterTypes: (SymbolId * SourceSpan option list) list
          InlinedItems: TopLevelItem list
          InlinedValueNames: Set<string>
          InlinedTypes: Map<string, Ty>
          InlinedInstances: Map<NodeId, ContextInstance option list>
          ImportedContextTypes: Map<SymbolId, Ty * Ty list>
          /// The contexts of the inlined definitions, by the names they are inlined under (see `TypedModule.DeclaredContexts`).
          InlinedContexts: Map<string, Ty list>
          AmbientMembers: Set<string> -> AmbientMember list
          ComponentExports: ComponentExport list
          Tests: Test list
          HoldsMeasured: bool
          WrittenNames: Map<string, string>
          /// The definitions the module keeps private, by the names the import would bring them in under: none for
          /// an import that selects names, whose selection of one is an error of its own (see `unexportedSelections`).
          Unexported: (string * InferState.UnexportedName) list }

    /// What an import is told apart by for `contributionOf`: whether its definitions are inlined qualified, what it
    /// imports, under which alias, the names it selects, and whether the importer's host provides its contexts.
    type private ContributionKey = bool * ImportSource * string option * string list option * bool

    /// The contributions worked out so far, for each checked module and each way of importing it.
    let private contributions =
        System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, System.Collections.Concurrent.ConcurrentDictionary<ContributionKey, ImportContribution>>()

    /// The definitions and types `imported` keeps private, as the import `item` would bring each in were it exported
    /// (see `ImportContribution.Unexported`), given the names of the values and types it exports.
    let private unexportedOf (item: ImportItem) (imported: CheckedModule) (exportedValues: Set<string>) (exportedTypes: Set<string>) =
        if item.Selection.IsSome then []
        else
            let qualifier = ModuleLinking.importQualifier item
            let shown =
                match item.Source with
                | ModuleImport name -> name
                | PathImport path -> path
            let declarations =
                imported.Typed.Symbols.Values
                |> Seq.filter (fun symbol -> symbol.Kind = TopLevelValue || symbol.Kind = TypeDefinition)
                |> Seq.map (fun symbol -> symbol.Name, symbol.Declaration)
                |> Map.ofSeq
            imported.Own
            |> List.choose (fun own ->
                match own.Kind with
                // A definition attached to a type, `Point.show`, is reached through the type, not by its name.
                | Def (ValueDef(_, name, _, _)) when not (exportedValues.Contains name) && not (name.Contains '.') -> Some name
                | Def (TypeDef(name, _, _, _)) when not (exportedTypes.Contains name) -> Some name
                | _ -> None)
            |> List.map (fun name ->
                let declaration = declarations |> Map.tryFind name |> Option.defaultValue SourceSpan.none
                let unexported: InferState.UnexportedName = { Name = name; Module = shown; Declaration = declaration }
                ModuleLinking.importedName qualifier name, unexported)

    /// What the import `item` of `imported` brings in, worked out from the module alone (see `ImportContribution`).
    /// `qualifies` says whether its definitions are inlined under qualified names, and `providesContexts` whether the
    /// importer's host provides the contexts it declares.
    let private contributionOf (qualifies: bool) (providesContexts: bool) (item: ImportItem) (imported: CheckedModule) : ImportContribution =
        let qualifier = ModuleLinking.importQualifier item
        // The members of each context a host provides, `Console`, are brought in as the module's
        // exports would be, each a name of its own, so that the context is an ambient one (see `InferModule`): code at a
        // script's top level, or in a def that infers the context, calls `readLine()`. The host supplies the instance.
        let hostMembers =
            if providesContexts then
                imported.Typed.TypeDefs
                |> Map.filter (fun name info -> info.IsContext && info.Parameters.IsEmpty && (ModuleLinking.exportedTypeNames imported.Own).Contains name)
                |> Map.toSeq
                |> Seq.collect (fun (contextName, info) ->
                    match Unifier.unalias info.Underlying with
                    | TyRecord(members, _) ->
                        members
                        |> Map.toSeq
                        |> Seq.choose (fun (memberName, ty) ->
                            info.Members
                            |> Map.tryFind memberName
                            |> Option.bind (fun memberSymbol -> imported.Typed.Symbols |> Map.tryFind memberSymbol)
                            |> Option.map (fun declared ->
                                contextName, (memberName, ty, { Id = SymbolId.next (); Name = memberName; Kind = TopLevelValue; Declaration = declared.Declaration; IsExported = true })))
                    | _ -> Seq.empty)
                |> List.ofSeq
            else []
        // An import that selects such a context selects its members too.
        let contextOfMember = hostMembers |> List.map (fun (context, (name, _, _)) -> name, context) |> Map.ofList
        let hostMembers = hostMembers |> List.map snd
        let exportedValues = hostMembers |> List.fold (fun acc (name, _, _) -> acc |> Set.add name) (ModuleLinking.exportedValues imported)
        // An import brings in every export, or only those it selects.
        let selected = item.Selection |> Option.map (ModuleLinking.selectedExports imported)
        let isSelected (name: string) =
            selected |> Option.forall (fun selected -> selected.Contains name || contextOfMember |> Map.tryFind name |> Option.exists selected.Contains)
        let exportedTypes = ModuleLinking.exportedTypes imported
        let exportedValueTypes =
            hostMembers
            |> List.fold (fun acc (name, ty, _) -> acc |> Map.add name ty) (ModuleLinking.withBlockReExports imported (ModuleLinking.ownTypes imported) |> Map.filter (fun name _ -> exportedValues.Contains name))
        let renames = ModuleLinking.inlinedNames qualifies item imported
        let own = imported.Own |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) -> Some name | _ -> None) |> Set.ofList
        // A default of a type's field is given by a private function of the type's module, which the importer calls by
        // the name the function is inlined under (see `FieldDefaults`).
        let withDefaultsInlined (info: TypeDefInfo) =
            if info.FieldDefaults.IsEmpty then info
            else { info with FieldDefaults = info.FieldDefaults |> Map.map (fun _ defName -> if own.Contains defName then renames defName else defName) }
        let exportedTypeDefs =
            ModuleLinking.withBlockReExports imported imported.Typed.TypeDefs
            |> Map.filter (fun name _ -> exportedTypes.Contains name)
            |> Map.map (fun _ info -> withDefaultsInlined info)
        // Whether the importer is the root of a program made of parts, which names only the parts.
        let byRoot = selected |> Option.exists (Set.exists Attributes.isPartName)
        let exports = hostMembers |> List.fold (fun acc (name, _, symbol) -> acc |> Map.add name symbol) (ModuleLinking.withBlockReExports imported imported.Exports)
        // The exported definitions, declared in the imported module's file.
        let exportedSymbols =
            exports |> Map.fold (fun acc name symbol -> if exportedValues.Contains name then acc |> Map.add symbol.Id symbol else acc) Map.empty
        // The exported types and their contexts' members, and the exported units, declared in the imported module's file
        // too.
        let exportedTypeSymbols =
            let add acc id =
                match imported.Typed.Symbols |> Map.tryFind id with
                | Some symbol -> acc |> Map.add symbol.Id symbol
                | None -> acc
            let ofUnits =
                ModuleLinking.exportedUnits imported
                |> Map.fold (fun acc name info -> if isSelected name then info.Symbol |> Option.fold add acc else acc) Map.empty
            exportedTypeDefs
            |> Map.fold (fun acc _ info -> info.Members |> Map.fold (fun acc _ id -> add acc id) (info.Symbol |> Option.fold add acc)) ofUnits
        let selectedValueTypes = exportedValueTypes |> Map.filter (fun name _ -> isSelected name)
        let declared =
            selectedValueTypes
            |> Map.toList
            |> List.map (fun (name, ty) -> ModuleLinking.importedName qualifier name, exports |> Map.tryFind name |> Option.map _.Id, ModuleLinking.quantifyImported ty)
        let selectedBy (byName: Map<string, 'a>) =
            ModuleLinking.withBlockReExports imported byName
            |> Map.toList
            |> List.choose (fun (name, found) -> if isSelected name then Some (ModuleLinking.importedName qualifier name, found) else None)
        let rec contextNames (ctx: TypeExpr) =
            match ctx.Kind with
            | TypeContext contexts -> contexts |> List.collect contextNames
            | TypeName name
            | TypeApply(name, _) -> [ name ]
            | _ -> []
        // As written, so that the importer can read the contexts it is told a definition requires, and the type it finds
        // what they are of by (see `ContextSignatures`).
        let carriedTypeDefs =
            let rec typeNames (ty: TypeExpr) =
                match ty.Kind with
                | TypeName name -> [ name ]
                | TypeApply(name, args) -> name :: List.collect typeNames args
                | _ -> TypeExpr.children ty |> List.collect typeNames
            let argumentNames (ctx: TypeExpr) = match ctx.Kind with TypeApply(_, args) -> args |> List.collect typeNames | _ -> []
            let signatures = Map.ofList (selectedBy imported.ContextSignatures)
            let required =
                selectedBy imported.ContextRequirements
                |> List.collect (fun (name, contexts) ->
                    match contexts |> List.collect argumentNames with
                    | [] -> []
                    | names -> names @ (signatures |> Map.tryFind name |> Option.map typeNames |> Option.defaultValue []))
                |> Set.ofList
            imported.Typed.TypeDefs
            |> Map.filter (fun name info -> required.Contains name || byRoot && not info.IsContext)
            |> Map.toList
            |> List.map (fun (name, info) -> name, withDefaultsInlined info)
        let selectedValues = exportedValues |> Set.filter isSelected
        let inlinedItems = ModuleLinking.inlinedItemsForImport qualifies item imported
        let tests = ModuleLinking.testsForImport qualifies item imported
        { ExportedValues = exportedValues
          SelectedValues = selectedValues
          SelectedTypes = exportedTypeDefs |> Map.fold (fun acc name _ -> if isSelected name then acc |> Set.add name else acc) Set.empty
          ExportedTypeDefs = exportedTypeDefs
          ReachedTypeDefs = ReachedTypes.ofTypes imported.Typed.TypeDefs exportedTypeDefs selectedValueTypes.Values
          Exports = exports
          ExportedSymbols = exportedSymbols
          ExportedTypeSymbols = exportedTypeSymbols
          Declared = declared
          Replaced = selectedValueTypes |> Map.fold (fun acc name _ -> acc |> Set.add (ModuleLinking.importedName qualifier name)) Set.empty
          ContextRequirements = selectedBy imported.ContextRequirements
          ContextSignatures = selectedBy imported.ContextSignatures
          Units =
            ModuleLinking.exportedUnits imported
            |> Map.toList
            // A module re-exports no unit it imports.
            |> List.choose (fun (name, info) -> if isSelected name then Some (name, { info with IsExport = false }) else None)
            // The root of a program writes its values in every unit their modules see, but names none: two of one name
            // aren't ambiguous there.
            |> List.append (if byRoot then imported.Typed.Units |> Map.toList |> List.map (fun (name, info) -> $"{name} of {ModuleOrigins.originKey info.Home}", { info with IsExport = false }) else [])
          RequiredContextNames = imported.ContextRequirements |> Map.values |> Seq.collect (List.collect contextNames) |> Seq.distinct |> List.ofSeq
          CarriedTypeDefs = carriedTypeDefs
          HostContexts =
            if providesContexts then
                exportedTypeDefs |> Map.toList |> List.choose (fun (name, info) -> if info.IsContext && isSelected name then Some (ModuleLinking.importedName qualifier name) else None)
            else []
          BlockNames =
            imported.BlockReExports
            |> List.filter (fun (name, _) -> isSelected name)
            |> List.choose (fun (name, target) ->
                let written = ModuleLinking.importedName qualifier name
                match imported.Exports |> Map.tryFind target |> Option.orElse (imported.Exports |> Map.tryFind name), imported.Typed.TypeDefs |> Map.tryFind target |> Option.bind _.Symbol with
                // A value is written by its symbol (see `InlinedNames`).
                | Some _, _ -> None
                // A type is inlined under its own name.
                | None, Some symbol -> Some (written, (symbol, target))
                | None, None -> None)
          // A name an import brings in, under its alias or unqualified, is written as the name its definition is
          // inlined under, where that is another: its one name.
          InlinedNames =
            // What a module gives from one of its blocks is that block's definition, under another name.
            let blockTargets = Map.ofList imported.BlockReExports
            selectedValues
            |> Set.toList
            |> List.choose (fun name ->
                match exports |> Map.tryFind name with
                | Some symbol ->
                    let inlined = renames (blockTargets |> Map.tryFind name |> Option.defaultValue name)
                    let written = ModuleLinking.importedName qualifier name
                    if inlined = written then None else Some (written, symbol.Id, inlined)
                | None -> None)
          KeepsDimension = imported.KeepsDimension |> Set.filter exportedSymbols.ContainsKey
          CheckedRests = imported.CheckedRests |> Map.toList |> List.filter (fun (symbol, _) -> exportedSymbols.ContainsKey symbol)
          // A direct call of an imported function fills in its parameters' defaults, each given by a private function of
          // its module, called by the name it is inlined under (see `FieldDefaults`).
          ParameterDefaults =
            imported.ParameterDefaults
            |> Map.toList
            |> List.filter (fun (symbol, _) -> exportedSymbols.ContainsKey symbol || exportedTypeSymbols.ContainsKey symbol)
            |> List.map (fun (symbol, defaults) ->
                symbol, { defaults with Defaults = defaults.Defaults |> Map.map (fun _ defName -> if own.Contains defName then renames defName else defName) })
          ParameterTypes = imported.ParameterTypes |> Map.toList |> List.filter (fun (symbol, _) -> exportedSymbols.ContainsKey symbol)
          InlinedItems = inlinedItems
          InlinedValueNames = inlinedItems |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) -> Some name | _ -> None) |> Set.ofList
          InlinedTypes = ModuleLinking.inlinedTypesForImport qualifies item imported
          InlinedInstances = ModuleLinking.inlinedInstancesForImport qualifies item imported
          ImportedContextTypes = RequiredContexts.ofImport imported.Subst imported.Typed.ContextTypes imported.RawSymbolTypes exportedSymbols.Keys
          InlinedContexts = ModuleLinking.byInlinedName qualifies item imported imported.Typed.DeclaredContexts
          AmbientMembers = ModuleLinking.ambientMembersForImport qualifies item imported
          ComponentExports = ModuleLinking.componentExportsForImport qualifies item imported
          Tests = tests
          HoldsMeasured = not tests.IsEmpty && MeasuredText.holdMeasured imported.Subst imported.RawExprTypes.Values
          WrittenNames = ModuleLinking.writtenNamesForImport qualifies item imported
          Unexported = unexportedOf item imported exportedValues exportedTypes }

    /// `contributionOf` the import `item` of `imported`, worked out once for the module and the way it is imported, and
    /// reused by every importer after: the checked library's modules, and any other a warm process keeps checked, are
    /// imported the same way on each compile.
    let private contributionFor (qualifies: bool) (providesContexts: bool) (item: ImportItem) (imported: CheckedModule) : ImportContribution =
        let key: ContributionKey = qualifies, item.Source, item.Alias, item.Selection |> Option.map (List.map fst), providesContexts
        contributions
            .GetValue(imported, fun _ -> System.Collections.Concurrent.ConcurrentDictionary<ContributionKey, ImportContribution>())
            .GetOrAdd(key, fun _ -> contributionOf qualifies providesContexts item imported)

    /// The types of a contribution that are not the prelude's, by the contribution's types, with the prelude's types they
    /// were told apart from.
    let private ownInlinedTypes =
        System.Runtime.CompilerServices.ConditionalWeakTable<Map<string, Ty>, System.Tuple<Map<string, Ty>, (string * Ty)[]>>()

    /// The types `contribution` gives an importer whose prelude's definitions have the types `preludeTypes`: those of
    /// the definitions it inlines, and any other the prelude has no type of the name for. A module's types hold the
    /// prelude's, a thousand or so, which every import of it would otherwise look through, so they are told apart
    /// once for the contribution and the prelude, which every module of a program shares.
    let private inlinedTypesBeside (preludeTypes: Map<string, Ty>) (contribution: ImportContribution) : (string * Ty)[] =
        match ownInlinedTypes.TryGetValue contribution.InlinedTypes with
        | true, known when obj.ReferenceEquals(known.Item1, preludeTypes) -> known.Item2
        | _ ->
            let own =
                contribution.InlinedTypes
                |> Seq.filter (fun (KeyValue(name, _)) -> contribution.InlinedValueNames.Contains name || not (preludeTypes.ContainsKey name))
                |> Seq.map (fun (KeyValue(name, ty)) -> name, ty)
                |> Array.ofSeq
            ownInlinedTypes.AddOrUpdate(contribution.InlinedTypes, System.Tuple.Create(preludeTypes, own))
            own

    /// `map` with each of `pairs` added, a later one taking the place of an earlier.
    let private addAll (pairs: ('k * 'v) list) (map: Map<'k, 'v>) =
        pairs |> List.fold (fun acc (key, value) -> acc |> Map.add key value) map

    /// `map` without the entries of `keys`: each one it has is removed, rather than the whole map filtered into a new one.
    let private without (keys: Set<'k>) (map: Map<'k, 'v>) =
        if map.IsEmpty then map
        else keys |> Set.fold (fun acc key -> if acc.ContainsKey key then acc |> Map.remove key else acc) map

    /// Whether `existing` is `value` already, the same object, or the same text: adding it again would change nothing.
    let private alreadyIs (existing: 'v) (value: 'v) =
        obj.ReferenceEquals(existing, value) || (box existing :? string && existing.Equals value)

    /// `into` with each entry of `from` added, taking the place of one of its key. The smaller of the two is added to
    /// the larger, which is kept as it is, rather than the larger copied entry by entry: the prelude's import, the first
    /// of every module's, brings in tables of every node of the prelude. An entry `into` has already, as each module of
    /// the standard library gives again the names the prelude's definitions are written by, is left as it is.
    let internal addEntries (from: Map<'k, 'v>) (into: Map<'k, 'v>) =
        if into.IsEmpty then from
        elif from.IsEmpty then into
        elif from.Count > into.Count then
            into |> Map.fold (fun acc key value -> if acc.ContainsKey key then acc else acc |> Map.add key value) from
        else
            from
            |> Map.fold (fun acc key value ->
                match acc.TryFind key with
                | Some existing when alreadyIs existing value -> acc
                | _ -> acc |> Map.add key value) into

    /// Merges the import `item` of `imported` into `merged`, and gives back the import's symbol, if it has one. A
    /// made-up import has none; what it brings in is used through `through`, if given, as a re-export's names are
    /// used through the import of the module that re-exports them. `preludeKey` is the prelude's `originKey`.
    let private mergeImport (preludeKey: string) (importedOrigin: ModuleOrigin) (item: ImportItem) (through: SymbolId option) (imported: CheckedModule) (merged: MergedImports) : MergedImports * SymbolId option =
        let state = merged.State
        let importedKey = originKey importedOrigin
        let qualifier = ModuleLinking.importQualifier item
        // An import's definitions are inlined under qualified names, so that none takes the place of the importer's, of
        // the library's or of another module's of its name (#2995, #3221), but the standard library's, which every module
        // shares under one name. That is safe only because the standard library selects nothing but types from its
        // imports (`import nanyx/async as (Async)`), so no program's def can take the place of one of its functions. If
        // it ever selects a function by name, that import has to be qualified like the rest.
        let qualifies =
            match importedOrigin with
            | StandardLibraryModule _ -> false
            | SourceFile _
            | InMemory -> true
        let providesContexts = merged.ProvidesContexts importedOrigin
        let contribution = contributionFor qualifies providesContexts item imported
        let unqualifiedSources =
            if qualifier.IsNone && importedKey <> preludeKey then
                let moduleName =
                    match imported.Name, item.Source with
                    | Some name, _ -> name
                    | None, ModuleImport name -> name
                    | None, PathImport path -> path
                contribution.SelectedValues
                |> Set.fold (fun acc name ->
                    let sources = acc |> Map.tryFind name |> Option.defaultValue []
                    if sources |> List.exists (fun (key, _) -> key = importedKey) then acc
                    else acc |> Map.add name (sources @ [ importedKey, moduleName ])) merged.UnqualifiedSources
            else
                merged.UnqualifiedSources
        let exportedTypeDefs = contribution.ExportedTypeDefs
        let exportedSymbols = contribution.ExportedSymbols
        let exportedTypeSymbols = contribution.ExportedTypeSymbols
        let isSelectedType name = contribution.SelectedTypes.Contains name
        let env = contribution.Declared |> List.fold (fun acc (name, symbol, scheme) -> acc |> TypeEnv.declare name symbol scheme) merged.Env
        // The import is a symbol of its own, unless the compiler made it up (for `@entry`).
        let importedThroughSymbol (importId: SymbolId) =
            let addThrough acc id = acc |> Map.add id ((acc |> Map.tryFind id |> Option.defaultValue []) @ [ importId ])
            let through = exportedSymbols |> Map.fold (fun acc id _ -> addThrough acc id) state.ImportedThrough
            exportedTypeSymbols |> Map.fold (fun acc id _ -> addThrough acc id) through
        let importSymbol, importedThrough, importedFiles, state =
            if SourceSpan.isNone item.Span then
                None, (through |> Option.map importedThroughSymbol |> Option.defaultValue state.ImportedThrough), merged.ImportedFiles, state
            else
                let name =
                    match item.Alias, item.Source with
                    | Some alias, _ -> alias
                    | None, ModuleImport moduleName -> moduleName
                    | None, PathImport path -> path
                let import = { Id = SymbolId.next (); Name = name; Kind = ImportedModule; Declaration = item.Span; IsExported = false }
                let importedFiles = merged.ImportedFiles |> Map.add import.Id { File = sourceFileName importedOrigin; Name = imported.Name }
                // Only an alias is written as a name: an import without one has no name to write.
                let state =
                    if item.Alias.IsSome then { state with Scopes = state.Scopes |> Map.add import.Id (Scope.wholeModule item.Span.File) }
                    else state
                Some import, importedThroughSymbol import.Id, importedFiles, state
        // A type an explicit import exports replaces the prelude's type of the same name, and the host's prelude's
        // (#3290), unless it is that type, as `nanyx/clock`'s `Clock` is the prelude's.
        let preludeTypeNames =
            if importedKey = preludeKey then exportedTypeDefs |> Map.fold (fun acc name _ -> acc |> Set.add name) merged.PreludeTypeNames
            else merged.PreludeTypeNames
        let replacesPrelude name (existing: TypeDefInfo) =
            preludeTypeNames.Contains name
            && exportedTypeDefs |> Map.tryFind name |> Option.exists (fun info -> info.Home <> existing.Home)
        let typeDefs =
            if importedKey = preludeKey then
                state.TypeDefs
            else
                state.TypeDefs |> Map.filter (fun name existing -> not (replacesPrelude name existing))
        // An aliased import's types are written with the alias (`m.Email`). Their own names stay known for
        // the signatures that name them, but cannot be written unless something else brings them in. An
        // unaliased import's types can, and replace a type only an aliased import brought in. One that selects
        // names brings in only the types it selects; the rest are as an aliased import's.
        let typeDefs, hiddenTypeNames =
            match qualifier with
            | Some qualifier ->
                let qualified =
                    exportedTypeDefs
                    |> Map.fold (fun acc name info -> if isSelectedType name then acc |> Map.add $"{qualifier}.{name}" info else acc) typeDefs
                let hidden = exportedTypeDefs |> Map.fold (fun acc name _ -> if typeDefs.ContainsKey name then acc else acc |> Set.add name) state.HiddenTypeNames
                qualified, hidden
            | None ->
                let hidden =
                    exportedTypeDefs
                    |> Map.fold (fun acc name _ ->
                        if isSelectedType name then acc |> Set.remove name
                        elif typeDefs.ContainsKey name then acc
                        else acc |> Set.add name) state.HiddenTypeNames
                typeDefs |> Map.filter (fun name _ -> not (state.HiddenTypeNames.Contains name && isSelectedType name)), hidden
        // A function that requires a context requires it wherever it is called, under the name it is imported as. A
        // value the import brings in replaces one of its name brought in before, the prelude's as the module's imports
        // replace it, and so do the contexts it requires, or that it requires none (#3173).
        let contextRequirements = state.ContextRequirements |> without contribution.Replaced |> addAll contribution.ContextRequirements
        let contextSignatures = state.ContextSignatures |> without contribution.Replaced |> addAll contribution.ContextSignatures
        let typeDefs = ModuleLinking.mergeTypeDefs typeDefs exportedTypeDefs |> ReachedTypes.addTo contribution.ReachedTypeDefs
        // A unit is written unqualified, as in `500ms`, under an alias too: an import brings in the units its module
        // exports, or those it selects. Two units of one name are ambiguous where the name is written (see `Units`), but
        // for the prelude's, which another import's replaces.
        let units, ambiguousUnits =
            contribution.Units
            |> List.fold (fun (units, ambiguous) (name, info) ->
                match units |> Map.tryFind name with
                // An import's unit replaces the prelude's of its name, as an import's value does.
                | Some existing when existing <> info && existing.Home <> StandardLibraryModule StandardLibrary.preludeModuleName ->
                    let each = ambiguous |> Map.tryFind name |> Option.defaultValue [ existing ]
                    units, ambiguous |> Map.add name (List.distinct (each @ [ info ]))
                | _ -> units |> Map.add name info, ambiguous) (state.Units, state.AmbiguousUnits)
        // The contexts the imported functions require that this module cannot name are carried in with their
        // definitions, hidden, so a call to one is checked as a call needing the context is here: an ambient
        // one, and a parameterised one, whose instance each call finds (an attached `Point.show` for a
        // `Show(Point)`, say).
        // Under a host, one carried in neither way can only come from the host, and the host does not provide it: a call
        // to a function that requires it is an error (see `InferState.UnprovidedContexts`). `HostRuntime`, which only a
        // host may require, has an error of its own (see `Hosts`).
        let carried, carriedParameterised, unprovided =
            let unnamed =
                contribution.RequiredContextNames
                |> List.filter (fun name -> not (typeDefs.ContainsKey name) && not (state.ContextDefs.ContainsKey name))
            let carried = unnamed |> List.choose (fun name -> imported.AmbientContexts |> Map.tryFind name |> Option.map (fun info -> name, info))
            let carriedParameterised =
                unnamed
                |> List.choose (fun name ->
                    imported.Typed.TypeDefs
                    |> Map.tryFind name
                    |> Option.filter (fun info -> info.IsContext && not info.Parameters.IsEmpty && not (imported.AmbientContexts.ContainsKey name))
                    |> Option.map (fun info -> name, info))
            let unprovided =
                match merged.HostImport with
                | Some hostImport ->
                    let carriedNames = carried @ carriedParameterised |> List.map fst |> Set.ofList
                    unnamed
                    |> List.filter (fun name -> not (carriedNames.Contains name) && name <> Hosts.runtimeContext)
                    |> List.map (fun name -> name, hostImport)
                | None -> []
            carried, carriedParameterised, unprovided
        // So are the types those contexts are of that this module cannot name, as the `Msg` of a `Later(Msg)` (see
        // `CarriedTypeDefs`).
        let carriedTypes = contribution.CarriedTypeDefs |> List.filter (fun (name, _) -> not (typeDefs.ContainsKey name))
        let hiddenHere = carried @ carriedParameterised @ carriedTypes
        let state =
            { state with
                TypeDefs = hiddenHere |> List.fold (fun acc (name, info) -> acc |> Map.add name info) typeDefs
                HiddenTypeNames = hiddenHere |> List.fold (fun acc (name, _) -> acc |> Set.add name) hiddenTypeNames
                CarriedAmbientContexts = carried |> List.fold (fun acc (name, _) -> acc |> Set.add name) state.CarriedAmbientContexts
                UnprovidedContexts = unprovided |> List.fold (fun acc (name, hostImport) -> acc |> Map.add name hostImport) state.UnprovidedContexts
                HostContexts = contribution.HostContexts |> List.fold (fun acc name -> acc |> Set.add name) state.HostContexts
                Symbols =
                    state.Symbols
                    |> addEntries exportedSymbols
                    |> addEntries exportedTypeSymbols
                    |> fun symbols -> importSymbol |> Option.fold (fun acc import -> acc |> Map.add import.Id import) symbols
                ImportedThrough = importedThrough
                // The prelude's contexts are the ones operators are read through (see `OperatorContexts`),
                // but for one whose name an import after it gives to a type of its own.
                PreludeContexts =
                    if importedKey = preludeKey then
                        exportedTypeDefs |> Map.fold (fun acc name info -> if info.IsContext then acc |> Set.add name else acc) Set.empty
                    elif qualifier.IsNone then state.PreludeContexts - contribution.SelectedTypes
                    else state.PreludeContexts
                // Where each definition is imported, since a `module name =` block's imports are its own.
                // What a re-export gives is imported where the import of its module is written.
                ImportSites =
                    let site =
                        through
                        |> Option.bind (fun id -> state.Symbols |> Map.tryFind id)
                        |> Option.filter (fun _ -> SourceSpan.isNone item.Span)
                        |> Option.map _.Declaration
                        |> Option.defaultValue item.Span
                    let addSite acc id = acc |> Map.add id (site :: (acc |> Map.tryFind id |> Option.defaultValue []))
                    let sites = exportedSymbols |> Map.fold (fun acc id _ -> addSite acc id) state.ImportSites
                    exportedTypeSymbols |> Map.fold (fun acc id _ -> addSite acc id) sites
                ContextRequirements = contextRequirements
                ContextSignatures = contextSignatures
                Units = units
                AmbiguousUnits = ambiguousUnits
                ImportedBlockNames = state.ImportedBlockNames |> addAll contribution.BlockNames
                ImportedNames = contribution.InlinedNames |> List.fold (fun acc (_, symbol, inlined) -> acc |> Map.add symbol inlined) state.ImportedNames
                // A name the import brings in takes the place of one brought in before, as it does in scope.
                ImportedNamesAsWritten =
                    contribution.InlinedNames
                    |> List.fold (fun acc (written, _, inlined) -> acc |> Map.add written inlined) (state.ImportedNamesAsWritten |> without contribution.Replaced)
                // A call to an imported conversion marked `@keepsDimension` keeps a measured value's dimension.
                KeepsDimension = Set.union contribution.KeepsDimension state.KeepsDimension
                // A call to an imported function checks what it compares the rests of its unions with as a
                // call to one of the module's own does.
                CheckedRests = state.CheckedRests |> addAll contribution.CheckedRests
                ParameterDefaults = state.ParameterDefaults |> addAll contribution.ParameterDefaults
                // A call to an imported function points back at the types it writes for its parameters, in its file.
                ParameterTypes = state.ParameterTypes |> addAll contribution.ParameterTypes
                // What an import written here keeps private, for the error that names one, which says to export it: not
                // the standard library's, which a program cannot change, nor what a re-export brings in.
                UnexportedImports =
                    if not qualifies || SourceSpan.isNone item.Span then state.UnexportedImports
                    else state.UnexportedImports |> addAll contribution.Unexported }
        let inlinedItems = contribution.InlinedItems
        { merged with
            Env = env
            State = state
            HoldsMeasured = merged.HoldsMeasured || contribution.HoldsMeasured
            Inlined = if importedKey = preludeKey then merged.Inlined else merged.Inlined @ inlinedItems
            // The prelude's definitions are those of its own import, which every module has first: a public module that
            // re-exports some of the prelude's, as `nanyx/collections` does `list`, merges it again, selected, and that
            // must not take their place.
            PreludeInlined = if importedKey = preludeKey && not (merged.Merged.Contains preludeKey) then inlinedItems else merged.PreludeInlined
            PreludeTypeNames = preludeTypeNames
            InlinedTypes =
                if importedKey = preludeKey then merged.InlinedTypes
                else
                    inlinedTypesBeside merged.PreludeInlinedTypes contribution
                    |> Array.fold (fun acc (name, ty) -> if acc |> Map.containsKey name then acc else acc |> Map.add name ty) merged.InlinedTypes
            PreludeInlinedTypes =
                if importedKey = preludeKey && not (merged.Merged.Contains preludeKey) then contribution.InlinedTypes
                else merged.PreludeInlinedTypes
            InlinedInstances = merged.InlinedInstances |> addEntries contribution.InlinedInstances
            InlinedUseContexts = merged.InlinedUseContexts |> addEntries imported.Typed.UseContexts
            InlinedAssociatedArguments = merged.InlinedAssociatedArguments |> addEntries imported.Typed.AssociatedArguments
            ImportedContextTypes = merged.ImportedContextTypes |> addEntries contribution.ImportedContextTypes
            InlinedContexts = merged.InlinedContexts |> addEntries contribution.InlinedContexts
            ContextHomes = exportedSymbols |> Map.fold (fun acc id _ -> acc |> Map.add id imported.Typed.TypeDefs) merged.ContextHomes
            CarriedAmbientMembers = merged.CarriedAmbientMembers @ contribution.AmbientMembers (carried |> List.map fst |> Set.ofList)
            ComponentExports = merged.ComponentExports @ contribution.ComponentExports
            Tests = merged.Tests @ contribution.Tests
            WrittenNames = merged.WrittenNames |> addEntries contribution.WrittenNames
            UnqualifiedSources = unqualifiedSources
            ImportedFiles = importedFiles
            Merged = merged.Merged.Add importedKey },
        importSymbol |> Option.map _.Id

    /// Merges the import `item`, then what `imported` re-exports, as made-up imports of the modules it re-exports
    /// from, under the same alias and limited to what `item` selects. Each is used through the import `item` is,
    /// which is given back.
    let rec private mergeWithReExports (preludeKey: string) (importedOrigin: ModuleOrigin) (item: ImportItem) (through: SymbolId option) (imported: CheckedModule) (merged: MergedImports) : MergedImports * SymbolId option =
        let merged, importSymbol = mergeImport preludeKey importedOrigin item through imported merged
        let through = importSymbol |> Option.orElse through
        let merged =
            imported.ReExports
            |> List.fold (fun merged reExported ->
                // A whole-module re-export gives everything its module gives, or what `item` selects of it.
                let names =
                    match reExported.Item.Selection with
                    | Some names -> Some (names |> List.filter (fun (name, _) -> item.Selection |> Option.forall (List.exists (fun (selected, _) -> selected = name))))
                    | None ->
                        let given = ModuleLinking.reExportSources reExported
                        item.Selection |> Option.map (List.filter (fun (name, _) -> given.ContainsKey name))
                match names with
                | Some [] -> merged
                | names ->
                    let reImport = { Source = reExported.Item.Source; Alias = item.Alias; Selection = names; Span = SourceSpan.none }
                    mergeWithReExports preludeKey reExported.Origin reImport through reExported.Module merged |> fst) merged
        merged, through

    /// Merges the import `item` as written. `as m & (a, b)` is an import under `m` and an import of `a` and `b`
    /// alone. The second is made up, so it is not an import symbol of its own. A name the module does not export is
    /// an error. A re-export (one of `reExportItems`) is an import that selects the names it exports again, which
    /// the module's importers are given.
    let mergeWritten (preludeKey: string) (reExportItems: ImportItem list) (importedOrigin: ModuleOrigin) (item: ImportItem) (imported: CheckedModule) (merged: MergedImports) : MergedImports =
        match ModuleLinking.unexportedSelections item imported, item.Alias, item.Selection with
        | _ :: _ as unexported, _, _ -> { merged with Errors = merged.Errors @ unexported }
        | [], Some _, Some _ ->
            let merged, through = mergeWithReExports preludeKey importedOrigin { item with Selection = None } None imported merged
            mergeWithReExports preludeKey importedOrigin { item with Alias = None; Span = SourceSpan.none } through imported merged |> fst
        | [], _, _ ->
            let merged, _ = mergeWithReExports preludeKey importedOrigin item None imported merged
            if reExportItems |> List.contains item then
                { merged with ReExports = merged.ReExports @ [ { Origin = importedOrigin; Item = item; Module = imported } ] }
            else
                merged

    /// Merges `item`, an import written in an expression's block, which is in scope over `scope`, as `mergeWritten`
    /// merges the module's own, but for the names it brings in: they are noted with where they are in scope (see
    /// `LocalImport`), and are not ambiguous with another import's outside it.
    let mergeLocal (preludeKey: string) (scope: SourceSpan) (importedOrigin: ModuleOrigin) (item: ImportItem) (imported: CheckedModule) (merged: MergedImports) : MergedImports =
        let after = mergeWritten preludeKey [] importedOrigin item imported merged
        let names =
            after.Env.Names
            |> Map.toList
            |> List.filter (fun (name, scheme) -> merged.Env.Names |> Map.tryFind name |> Option.forall (fun existing -> existing.Symbol <> scheme.Symbol))
        let local : InferState.LocalImport = { Scope = scope; Names = names }
        { after with
            State = { after.State with LocalImports = after.State.LocalImports |> Map.add item.Span local }
            UnqualifiedSources = merged.UnqualifiedSources }
