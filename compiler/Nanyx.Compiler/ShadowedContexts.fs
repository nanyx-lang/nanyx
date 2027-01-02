namespace NyxCompiler

open Parser.Program
open NyxCompiler.ExpressionRewrites

/// A context that another of its name takes the place of where a module writes the name: the host's `Clock` (the
/// standard library's `nanyx/clock`) in a program that declares a `Clock` of its own, or imports one (#3415). Each
/// module is checked with the context its own code names, so where the program meets a type or a definition of a
/// module whose context of the name is another, that context is renamed (see `ShadowedContextNames`), and the two are
/// two contexts: in the types of the definitions the program imports, and in the definitions it inlines for the
/// backend, which knows a context by its name.
module internal ShadowedContexts =
    /// The name a reader knows the module `home` by: `nanyx/clock` for the standard library's, and a file's name.
    let moduleName (home: ModuleOrigin) =
        match home with
        | StandardLibraryModule name -> StandardLibrary.importPrefix + name
        | SourceFile path -> System.IO.Path.GetFileNameWithoutExtension path
        | InMemory -> "main"

    /// The contexts of `typeDefs`, a module's types, whose names the program gives a type from another module
    /// (`program` gives the home of the program's type of a name), each with the name it is renamed to.
    let renamesOf (program: string -> ModuleOrigin option) (typeDefs: Map<string, TypeDefInfo>) : Map<string, string> =
        typeDefs
        |> Map.filter (fun name info ->
            info.IsContext
            && not (name.Contains '.')
            && not (ShadowedContextNames.isRenamed name)
            && program name |> Option.exists (fun home -> home <> info.Home))
        |> Map.map (fun name info -> ShadowedContextNames.renamed (moduleName info.Home) name)

    /// `ty` with each context `renames` names under its new name.
    let rec renameTy (renames: Map<string, string>) (ty: Ty) : Ty =
        if renames.IsEmpty then ty
        else
            match ty with
            | TyApply(name, args) when renames.ContainsKey name -> TyApply(renames.[name], args |> List.map (renameTy renames))
            // A context a signature writes is an alias of its members' record.
            | TyAlias(name, args, underlying) when renames.ContainsKey name ->
                TyAlias(renames.[name], args |> List.map (renameTy renames), renameTy renames underlying)
            | _ -> Ty.map (renameTy renames) ty

    /// `typeExpr` with each context `renames` names under its new name.
    let rec renameTypeExpr (renames: Map<string, string>) (typeExpr: TypeExpr) : TypeExpr =
        if renames.IsEmpty then typeExpr
        else
            let typeExpr = TypeExpr.mapChildren (renameTypeExpr renames) typeExpr
            match typeExpr.Kind with
            | TypeName name when renames.ContainsKey name -> { typeExpr with Kind = TypeName renames.[name] }
            | TypeApply(name, args) when renames.ContainsKey name -> { typeExpr with Kind = TypeApply(renames.[name], args) }
            | _ -> typeExpr

    /// `expr` with each context `renames` names, in the types it writes, under its new name.
    /// `instance`, where a call finds a context, with each context `renames` names under its new name.
    let rec renameInstance (renames: Map<string, string>) (instance: ContextInstance) : ContextInstance =
        match instance with
        | InstanceInScope(written, provider) -> InstanceInScope(renameTypeExpr renames written, provider)
        | InstanceForVariable(context, inner) -> InstanceForVariable(renameTy renames context, renameInstance renames inner)
        | other -> other

    let renameInExpression (renames: Map<string, string>) (expr: Expression) : Expression =
        if renames.IsEmpty then expr
        else
            let rename = renameTypeExpr renames
            expr
            |> mapExpressionKinds (fun _ kind ->
                match kind with
                | Lambda(parameters, body, takesUnit) -> Lambda(parameters |> List.map (fun (name, typeOpt) -> name, Option.map rename typeOpt), body, takesUnit)
                | ContextNames(names, body) -> ContextNames(names |> List.map (fun (name, context, span) -> name, Option.map rename context, span), body)
                | ContextMemberAccess(context, field) -> ContextMemberAccess(rename context, field)
                | ContextMemberCall(context, field, args) -> ContextMemberCall(rename context, field, args)
                | TypeValue written -> TypeValue(rename written)
                | Block statements ->
                    Block(
                        statements
                        |> List.map (fun statement ->
                            match statement.Kind with
                            | DefStatement(isExport, name, typeOpt, value) -> { statement with Kind = DefStatement(isExport, name, Option.map rename typeOpt, value) }
                            | _ -> statement)
                    )
                | other -> other)

    /// The definitions the program imports, as the merged imports have them (`env`, `state`), with each context their
    /// types name renamed where the program gives its name to another context, by the contexts of the module each came
    /// from (`homes`, by the definition's symbol): the module's own types are `own`, of `origin`. The renamed contexts are
    /// the program's too, under names no source can write, and a host's still the host's. So are the contexts the imported definitions require
    /// (`importedContextTypes`, see `TypedModule.ImportedContextTypes`).
    let ofImports
        (homes: Map<SymbolId, Map<string, TypeDefInfo>>)
        (origin: ModuleOrigin)
        (own: Set<string>)
        (env: TypeEnv)
        (state: NyxCompiler.Infer.InferState)
        (importedContextTypes: Map<SymbolId, Ty * Ty list>)
        : TypeEnv * NyxCompiler.Infer.InferState * Map<SymbolId, Ty * Ty list> =
        let program (name: string) =
            if own.Contains name then Some origin else state.TypeDefs |> Map.tryFind name |> Option.map _.Home
        // The definitions of a module share its types, so each module's are read once.
        let byModule = System.Collections.Generic.Dictionary<Map<string, TypeDefInfo>, Map<string, string>>(HashIdentity.Reference)
        let renamesOfModule (typeDefs: Map<string, TypeDefInfo>) =
            match byModule.TryGetValue typeDefs with
            | true, renames -> renames
            | false, _ ->
                let renames = renamesOf program typeDefs
                byModule.[typeDefs] <- renames
                renames
        let renamesBySymbol =
            homes
            |> Map.map (fun _ typeDefs -> renamesOfModule typeDefs, typeDefs)
            |> Map.filter (fun _ (renames, _) -> not renames.IsEmpty)
        if renamesBySymbol.IsEmpty then
            env, state, importedContextTypes
        else
            let renamesOfSymbol (symbol: SymbolId option) =
                symbol |> Option.bind (fun id -> renamesBySymbol |> Map.tryFind id) |> Option.map fst |> Option.defaultValue Map.empty
            let renamedNames = env.Names |> Map.map (fun _ scheme -> renamesOfSymbol scheme.Symbol)
            let renamesOfName (name: string) = renamedNames |> Map.tryFind name |> Option.defaultValue Map.empty
            let env =
                { env with Names = env.Names |> Map.map (fun name scheme -> { scheme with Type = renameTy (renamesOfName name) scheme.Type }) }
            let renamed =
                renamesBySymbol
                |> Map.values
                |> Seq.collect (fun (renames, typeDefs) ->
                    renames |> Map.toSeq |> Seq.map (fun (name, newName) -> name, newName, { typeDefs.[name] with Name = newName }))
                |> Seq.distinctBy (fun (_, newName, _) -> newName)
                |> List.ofSeq
            let isHostContext (name: string) (info: TypeDefInfo) =
                state.HostContexts.Contains name && state.TypeDefs |> Map.tryFind name |> Option.exists (fun host -> host.Home = info.Home)
            env,
            { state with
                TypeDefs = renamed |> List.fold (fun acc (_, newName, info) -> acc |> Map.add newName info) state.TypeDefs

                HostContexts =
                    renamed
                    |> List.fold (fun acc (name, newName, info) -> if isHostContext name info then acc |> Set.add newName else acc) state.HostContexts
                ContextRequirements = state.ContextRequirements |> Map.map (fun name contexts -> contexts |> List.map (renameTypeExpr (renamesOfName name)))
                ContextSignatures = state.ContextSignatures |> Map.map (fun name signature -> renameTypeExpr (renamesOfName name) signature) },
            importedContextTypes
            |> Map.map (fun symbol (ty, contexts) ->
                let renames = renamesOfSymbol (Some symbol)
                renameTy renames ty, contexts |> List.map (renameTy renames))

    /// `typed`, the root module's, with each context of an inlined definition renamed where the program gives its name
    /// to another context (`renamesOf`), by the context of the module the definition came from, one of `imported`: in
    /// the definitions and the types they declare, the types of their nodes, the contexts of their `use`s and the
    /// instances of their calls, and the types the inlined modules declare, under their new names, kept with
    /// `InlinedTypeDefs`. The root's own definitions, the last `ownCount` items of its module, are named as the program
    /// names its contexts already.
    let ofInlined (imported: CheckedModule list) (ownCount: int) (typed: TypedModule) : TypedModule =
        let program (name: string) = typed.TypeDefs |> Map.tryFind name |> Option.map _.Home
        let withRenames =
            imported
            |> List.map (fun checkedModule -> checkedModule, renamesOf program checkedModule.Typed.TypeDefs)
            |> List.filter (fun (_, renames) -> not renames.IsEmpty)
        if withRenames.IsEmpty then
            typed
        else
            // The module an inlined definition is from, by a node of it.
            let ofNode (node: NodeId) =
                withRenames |> List.tryFind (fun (checkedModule, _) -> checkedModule.RawExprTypes.ContainsKey node)
            // The module an inlined type is declared in, by its definition.
            let ofTypeDef (definition: Definition) =
                withRenames |> List.tryFind (fun (checkedModule, _) -> checkedModule.Own |> List.exists (fun item -> item.Kind = Def definition))
            let nodeRenames = System.Collections.Generic.Dictionary<NodeId, Map<string, string>>()
            let defRenames = System.Collections.Generic.Dictionary<string, Map<string, string>>()
            let renamed = System.Collections.Generic.Dictionary<string, TypeDefInfo>()
            for checkedModule, renames in withRenames do
                for KeyValue(name, newName) in renames do
                    renamed.[newName] <- { checkedModule.Typed.TypeDefs.[name] with Name = newName }
            let inlined, own = List.splitAt (typed.Module.Length - ownCount) typed.Module
            let module' =
                inlined
                |> List.map (fun item ->
                    match item.Kind with
                    | Def (ValueDef(isExport, name, typeOpt, value)) ->
                        match ofNode value.Id with
                        | Some (_, renames) ->
                            for within in SyntaxTree.expressionsWithin value do
                                nodeRenames.[within.Id] <- renames
                            defRenames.[name] <- renames
                            { item with Kind = Def (ValueDef(isExport, name, Option.map (renameTypeExpr renames) typeOpt, renameInExpression renames value)) }
                        | None -> item
                    | Def (TypeDef(name, modifiers, parameters, body) as definition) ->
                        match ofTypeDef definition with
                        | Some (_, renames) ->
                            let name = renames |> Map.tryFind name |> Option.defaultValue name
                            { item with Kind = Def (TypeDef(name, modifiers, parameters, renameTypeExpr renames body)) }
                        | None -> item
                    | _ -> item)
            // The inlined types keep one definition of each name (see `ModuleLinking.distinctDefinitions`), which may have
            // been the context renamed here: the program's of its name is brought back, from the module it is declared in.
            let declared = module' @ own |> List.choose (function Kind (Def (TypeDef(name, _, _, _))) -> Some name | _ -> None) |> Set.ofList
            let brought =
                withRenames
                |> List.collect (fun (_, renames) -> List.ofSeq renames.Keys)
                |> List.distinct
                |> List.filter (fun name -> not (declared.Contains name))
                |> List.choose (fun name ->
                    let home = typed.TypeDefs |> Map.tryFind name |> Option.map _.Home
                    imported
                    |> List.tryPick (fun checkedModule ->
                        if checkedModule.Typed.TypeDefs |> Map.tryFind name |> Option.map _.Home <> home then None
                        else checkedModule.Own |> List.tryFind (fun item -> match item.Kind with Def (TypeDef(typeName, _, _, _)) -> typeName = name | _ -> false)))
            let module' = module' @ brought @ own
            let byNode (rename: Map<string, string> -> 'a -> 'a) (types: Map<NodeId, 'a>) =
                types
                |> Map.map (fun node value ->
                    match nodeRenames.TryGetValue node with
                    | true, renames -> rename renames value
                    | false, _ -> value)

            { typed with
                Module = module'
                Types =
                    typed.Types
                    |> Map.map (fun name ty ->
                        match defRenames.TryGetValue name with
                        | true, renames -> renameTy renames ty
                        | false, _ -> ty)
                InlinedExprTypes = lazy (typed.InlinedExprTypes.Value |> byNode renameTy)
                InlinedCalleeTypes = lazy (typed.InlinedCalleeTypes.Value |> byNode renameTy)
                UseContexts = typed.UseContexts |> byNode renameTypeExpr
                ContextInstances = typed.ContextInstances |> byNode (fun renames -> List.map (Option.map (renameInstance renames)))
                InlinedTypeDefs =
                    lazy
                        (renamed
                         |> Seq.filter (fun (KeyValue(name, _)) -> not (typed.TypeDefs.ContainsKey name))
                         |> Seq.fold (fun acc (KeyValue(name, info)) -> acc |> Map.add name info) typed.InlinedTypeDefs.Value) }

    /// `diagnostic` with each renamed context it names written as a reader sees it, `nanyx/clock.Clock`, and without
    /// the fixes that would write one into the source, which can't name it.
    let writtenIn (diagnostic: Diagnostic) : Diagnostic =
        let written = ShadowedContextNames.writtenInText
        { diagnostic with
            Subject = Option.map written diagnostic.Subject
            Message = written diagnostic.Message
            Related = diagnostic.Related |> List.map (fun (span, label) -> span, written label)
            Suggestions = List.map written diagnostic.Suggestions
            Fixes =
                diagnostic.Fixes
                |> List.filter (fun fix -> fix.Edits |> List.forall (fun edit -> written edit.NewText = edit.NewText)) }
