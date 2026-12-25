namespace NyxCompiler

open Parser.Program
open NyxCompiler.ExpressionRewrites

/// Linking a checked module into the modules that import it: what an import brings into scope, the items it inlines
/// for the backend and the names they are inlined under.
module internal ModuleLinking =
    /// Whether `name` is a definition attached to a type (`Regex.toString`, `int.double`), one of `typeNames` or a
    /// built-in one, which an instance finds by its type's name: not a block's (`outer.twice`).
    let internal isAttachedName (typeNames: string -> bool) (name: string) =
        match name.LastIndexOf '.' with
        | -1 -> false
        | index ->
            let qualifier = name.Substring(0, index)
            TypeResolution.isBuiltInTypeName qualifier || typeNames qualifier

    let internal importQualifier (item: ImportItem) =
        item.Alias |> Option.map IdentifierNames.sanitizeIdentifier

    /// The name an imported definition `name` is known by: `m.name` under the import's qualifier `m`, else `name`.
    let internal importedName (qualifierOpt: string option) (name: string) =
        match qualifierOpt with
        | Some qualifier -> $"{qualifier}.{name}"
        | None -> name

    let internal reExportsOf (module': Module) =
        module'
        |> List.choose (function
            | Kind (ReExport item) -> Some item
            | _ -> None)

    /// Renames every reference to a name in `renames` throughout an expression. Used when a module is
    /// inlined into its importer, so that its definitions keep pointing at each other under their new names.
    /// A name that inference resolved to a parameter, a local definition, a pattern variable or a context member of the
    /// module (`typed`), as a `use` loads one, shadows the top-level definition, so it keeps its name (#3804).
    let private renameReferences (references: Map<NodeId, SymbolId>) (symbols: Map<SymbolId, Symbol>) (renames: Map<string, string>) (expr: Expression) : Expression =
        let isShadowed (node: Expression) =
            references |> Map.tryFind node.Id |> Option.bind (fun id -> symbols |> Map.tryFind id)
            |> Option.exists (fun symbol ->
                symbol.Kind = Parameter || symbol.Kind = LocalValue || symbol.Kind = PatternVariable || symbol.Kind = ContextMember)
        let rename (node: Expression) (name: string) =
            if isShadowed node then name else renames |> Map.tryFind name |> Option.defaultValue name
        expr
        |> mapExpressionKinds (fun current kind ->
            match kind with
            | IdentifierExpr name -> IdentifierExpr(rename current name)
            | FunctionCall(name, rangeOpt, args) -> FunctionCall(rename current name, rangeOpt, args)
            | Pipe(value, name, rangeOpt, args) -> Pipe(value, rename current name, rangeOpt, args)
            // A definition attached to a type, named as a value, `Set.empty`, is written as a member of the type's name.
            | MemberAccess _ as access ->
                match SyntaxTree.dottedName current with
                | Some name when rename current name <> name -> IdentifierExpr(rename current name)
                | _ -> access
            | other -> other)

    let private renameReferencesInExpr (typed: TypedModule) (renames: Map<string, string>) (expr: Expression) : Expression =
        renameReferences typed.References typed.Symbols renames expr

    /// `expr`, of a program's root, with each name of `renames` that names a top-level definition written as its new
    /// name: one the checker resolved to something that is no parameter, local or pattern variable, and one the
    /// compiler wrote with a type's name before it, `Point.show`, which no local can be named. A plain name the
    /// checker resolved to nothing is left: it may be a local's, as a cell's is where it is read (see `CellSyntax`),
    /// and a root's locals may be named as its definitions are.
    let private renameRootReferences (typed: TypedModule) (renames: Map<string, string>) (expr: Expression) : Expression =
        let rename (node: Expression) (name: string) =
            match typed.References |> Map.tryFind node.Id |> Option.bind (fun id -> typed.Symbols |> Map.tryFind id) with
            | Some symbol when symbol.Kind = Parameter || symbol.Kind = LocalValue || symbol.Kind = PatternVariable || symbol.Kind = ContextMember -> name
            | None when not (name.Contains '.') -> name
            | _ -> renames |> Map.tryFind name |> Option.defaultValue name
        expr
        |> mapExpressionKinds (fun current kind ->
            match kind with
            | IdentifierExpr name -> IdentifierExpr(rename current name)
            | FunctionCall(name, rangeOpt, args) -> FunctionCall(rename current name, rangeOpt, args)
            | Pipe(value, name, rangeOpt, args) -> Pipe(value, rename current name, rangeOpt, args)
            | MemberAccess _ as access ->
                match SyntaxTree.dottedName current with
                | Some name when rename current name <> name -> IdentifierExpr(rename current name)
                | _ -> access
            | other -> other)

    /// The module's own top-level definitions, of `own`, that are named like a definition of a module it reaches, as a
    /// program names that one (`library` says whether a name is one), each with the name the backend knows it by:
    /// after the module, `moduleName`, as an importer names a private definition of it (see
    /// `CheckedModule.OwnRenames`). A definition attached to a type, one of `typeNames`, keeps its name, and wins over
    /// the library's of its name (see `Library`).
    let internal ownRenames (moduleName: string) (typeNames: string -> bool) (library: string -> bool) (own: Module) : Map<string, string> =
        let qualifier = IdentifierNames.sanitizeIdentifier moduleName
        own
        |> List.choose (function
            | Kind (Def (ValueDef(_, name, _, _))) when library name && not (isAttachedName typeNames name) -> Some (name, $"{qualifier}.{name}")
            | _ -> None)
        |> Map.ofList

    /// `own` with each definition `renames` names under its new name, and each reference to it, that inference resolved
    /// to it rather than to a local of the same name (`state`), written so.
    let internal renameOwn (state: NyxCompiler.Infer.InferState) (renames: Map<string, string>) (own: Module) : Module =
        if renames.IsEmpty then
            own
        else
            let rename = renameReferences state.References state.Symbols renames
            own
            |> List.map (fun item ->
                match item.Kind with
                | Def (ValueDef(isExport, name, typeOpt, value)) ->
                    { item with Kind = Def (ValueDef(isExport, renames |> Map.tryFind name |> Option.defaultValue name, typeOpt, rename value)) }
                | Expr value -> { item with Kind = Expr (rename value) }
                | _ -> item)

    /// The name the definition `name` of the module whose file declares `moduleName` is written by: its name in its
    /// block for a block's (`twice` for `lib.outer.twice`), and otherwise `name` (see `TypedModule.WrittenNames`).
    let internal nameAsWritten (moduleName: string option) (name: string) =
        match moduleName with
        | Some declared when name.StartsWith(declared + ".") -> name.Substring(name.LastIndexOf '.' + 1)
        | _ -> name

    /// The types of `checkedModule`'s definitions by the names it writes: its own under their own names, though `Typed`
    /// knows those it renames by their new ones (see `CheckedModule.OwnRenames`).
    let internal ownTypes (checkedModule: CheckedModule) : Map<string, Ty> =
        checkedModule.OwnRenames
        |> Map.fold (fun acc own renamed ->
            match checkedModule.Typed.Types |> Map.tryFind renamed with
            | Some ty -> acc |> Map.add own ty
            | None -> acc) checkedModule.Typed.Types

    /// `name`, a definition `Typed` names (see `CheckedModule.OwnRenames`), by the name the module writes.
    let private writtenName (checkedModule: CheckedModule) (name: string) =
        checkedModule.OwnRenames |> Map.tryFindKey (fun _ renamed -> renamed = name) |> Option.defaultValue name

    /// `module'` with each name a block import brought in (`zero`, `Money.new`, `m.zero`), or a block's name without its
    /// file's module in front (`money.zero` in `module shop`), written as the definition it stands for (`money.zero`, or
    /// `shop.money.zero`), which is the only name the backend knows, and each name an import brought in from what a
    /// module re-exports of its blocks written as the name its definition is inlined under. Only a name inference resolved to that definition
    /// is rewritten, not a local that shadows it. So is each context a def's type requires (`Tx`, as `db.Tx`), whose
    /// members the backend finds by the context's layout, which the block's type definition has under its own name.
    let internal writeBlockAliases (state: NyxCompiler.Infer.InferState) (module': Module) : Module =
        if state.BlockAliases.IsEmpty && state.ImportedBlockNames.IsEmpty && state.ImportedNames.IsEmpty && state.ImportedNamesAsWritten.IsEmpty then
            module'
        else
            let declaredContext (context: TypeExpr) =
                match context.Kind with
                | TypeName name -> { context with Kind = TypeName (WrittenContexts.canonical state name) }
                | TypeApply(name, args) -> { context with Kind = TypeApply(WrittenContexts.canonical state name, args) }
                | _ -> context
            let declaredContexts (typeOpt: TypeExpr option) =
                match typeOpt with
                | Some ({ Kind = TypeWithContext(contexts, inner) } as annotation) ->
                    Some { annotation with Kind = TypeWithContext(contexts |> List.map declaredContext, inner) }
                | _ -> typeOpt
            let resolvedAs (written: bool) (node: Expression) (name: string) =
                let reference = state.References |> Map.tryFind node.Id
                match state.BlockAliases |> Map.tryFind name, reference |> Option.bind (fun id -> state.Symbols |> Map.tryFind id) with
                // A block's re-export of a name another module defines (`export util (double)`) is no alias of its own.
                | Some qualified, Some symbol when symbol.Name = qualified && qualified <> name -> qualified
                | _ ->
                    // The symbol the checker resolved the node to. An expression read as a part of it that never
                    // returns, as `println(crash("no"))` is read as the `crash`, is that part under the whole
                    // expression's id (see `Unreached`): the node is then the part, and its symbol is the one the
                    // checker resolved the part to, under the part's own id. One part may be read as a part of its
                    // own in turn, and no expression is a part of itself, so the steps are few.
                    let rec read (id: NodeId) (steps: int) =
                        match state.ReadAs |> Map.tryFind id with
                        | Some part when part.Id <> id && steps < 64 -> read part.Id (steps + 1)
                        | _ -> id
                    // The `__crash` put in place of a call that failed to check is no reference: it keeps the call's
                    // id, and so the symbol of what was called (see `CrashSyntax`), and nor is the `not` around the
                    // call of `==` that `!=` is written as, which keeps the operator's (see
                    // `ExpressionRewrites.callOperators`). Every other name is what its node
                    // was resolved to, whatever it is written as: under an alias, by a name a module gives its
                    // definition to a root as (`__entry_model`, see `Attributes.partName`), or as it is.
                    let resolvedTo =
                        if name = CrashSyntax.builtIn || name = NotSyntax.builtIn then None
                        else state.References |> Map.tryFind (read node.Id 0) |> Option.bind (fun symbol -> state.ImportedNames |> Map.tryFind symbol)
                    match resolvedTo with
                    | Some inlined -> inlined
                    | None ->
                        // A type an import brings in of what a module gives from its blocks, named as a value is where
                        // it is made, `Shape(width = 2)`.
                        match state.ImportedBlockNames |> Map.tryFind name with
                        | Some (symbol, inlined) when reference = Some symbol -> inlined
                        // A name the compiler wrote, which the checker resolved to nothing, is an attached definition's
                        // as the module writes it: `list.length`, which `xs.length` is read as. A member access the
                        // program wrote that resolved to nothing reads a field, as `list.length` of a local `list` does.
                        | _ when not written && reference.IsNone && name.Contains '.' -> state.ImportedNamesAsWritten |> Map.tryFind name |> Option.defaultValue name
                        | _ -> name
            let resolved = resolvedAs false
            let rewrite =
                mapExpressionKinds (fun current kind ->
                    match kind with
                    | IdentifierExpr name -> IdentifierExpr(resolved current name)
                    | FunctionCall(name, rangeOpt, args) -> FunctionCall(resolved current name, rangeOpt, args)
                    | Pipe(value, name, rangeOpt, args) -> Pipe(value, resolved current name, rangeOpt, args)
                    // `c.penny` or `coins.penny`, naming a block's definition under another name, is the definition.
                    | MemberAccess _ as access ->
                        match SyntaxTree.dottedName current with
                        | Some name when resolvedAs true current name <> name -> IdentifierExpr(resolvedAs true current name)
                        | _ -> access
                    | other -> other)
            module'
            |> List.map (fun item ->
                match item.Kind with
                | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, declaredContexts typeOpt, rewrite value)) }
                | Expr value -> { item with Kind = Expr (rewrite value) }
                | _ -> item)

    /// `module'` with each context member named under an import's alias (`c.write`, of `c.Console`) written by its own
    /// name (`write`), the key the backend passes it by: a member of a context a def declares, or of one a host provides.
    /// Only a name inference resolved to the member is rewritten.
    let internal writeMemberAliases (state: NyxCompiler.Infer.InferState) (module': Module) : Module =
        let members =
            Seq.append
                (state.TypeDefs |> Map.values |> Seq.filter _.IsContext |> Seq.collect (fun info -> info.Members.Values))
                (state.AmbientMembers |> Map.values |> Seq.filter (fun (_, context) -> state.HostContexts.Contains context) |> Seq.map fst)
            |> Set.ofSeq
        let resolved (node: Expression) (name: string) =
            match state.References |> Map.tryFind node.Id with
            | Some id when name.Contains '.' && members.Contains id ->
                let own = name.Substring(name.LastIndexOf '.' + 1)
                match state.Symbols |> Map.tryFind id with
                | Some symbol when symbol.Name = own -> own
                | _ -> name
            | _ -> name
        let rewrite =
            mapExpressionKinds (fun current kind ->
                match kind with
                | IdentifierExpr name -> IdentifierExpr(resolved current name)
                | FunctionCall(name, rangeOpt, args) -> FunctionCall(resolved current name, rangeOpt, args)
                | Pipe(value, name, rangeOpt, args) -> Pipe(value, resolved current name, rangeOpt, args)
                | other -> other)
        module'
        |> List.map (fun item ->
            match item.Kind with
            | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, typeOpt, rewrite value)) }
            | Expr value -> { item with Kind = Expr (rewrite value) }
            | _ -> item)

    /// `module'` with each call of a context's member by its own name, where the context is in scope at several
    /// instances, written as a call of the member of the instance its arguments fit, `Hash(v).hash(y)` for `hash(y)` (see
    /// `MemberCallInstances`), which the backend passes that instance's member for.
    let internal writeMemberCallInstances (state: NyxCompiler.Infer.InferState) (module': Module) : Module =
        if state.MemberCallInstances.IsEmpty then module'
        else
            let rewrite =
                mapExpressionKinds (fun current kind ->
                    match kind, state.MemberCallInstances |> Map.tryFind current.Id with
                    | FunctionCall(name, _, args), Some written -> ContextMemberCall(written, name, args)
                    | other, _ -> other)
            module'
            |> List.map (fun item ->
                match item.Kind with
                | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, typeOpt, rewrite value)) }
                | Expr value -> { item with Kind = Expr (rewrite value) }
                | _ -> item)

    /// `module'` with each bare name that reaches a def attached to a context written as that def's name, `start` as
    /// `Async.start` (see `AttachedContextDefs`), so that what follows inference sees the def it names.
    let internal writeAttachedNames (state: NyxCompiler.Infer.InferState) (module': Module) : Module =
        if state.AttachedByBareName.IsEmpty then module'
        else
            // The def's name is as the module writes it, and the def is known by the name it is inlined under.
            let resolved (node: Expression) (name: string) =
                match state.AttachedByBareName |> Map.tryFind node.Id with
                | Some attached -> state.ImportedNamesAsWritten |> Map.tryFind attached |> Option.defaultValue attached
                | None -> name
            let rewrite =
                mapExpressionKinds (fun current kind ->
                    match kind with
                    | IdentifierExpr name -> IdentifierExpr(resolved current name)
                    | FunctionCall(name, rangeOpt, args) -> FunctionCall(resolved current name, rangeOpt, args)
                    | Pipe(value, name, rangeOpt, args) -> Pipe(value, resolved current name, rangeOpt, args)
                    | other -> other)
            module'
            |> List.map (fun item ->
                match item.Kind with
                | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, typeOpt, rewrite value)) }
                | Expr value -> { item with Kind = Expr (rewrite value) }
                | _ -> item)

    /// The inlined items `own` uses: the value definitions it reaches, directly or through other inlined
    /// definitions, and every type definition, in their original order. A definition named like a member of a
    /// context is always kept, because the backend supplies it as the ambient instance of that context (the
    /// runtime's `Console`, say) without anything naming it. So is each attached definition an instance the type
    /// checker built for a call in `own`, or in a definition kept, is made of (`instances`, by the call's node), as
    /// `int.toString` for a `ToString(int)`: the backend passes it where the instance is required, unnamed. And so is
    /// each definition a component exports (`exported`), which the program needn't name either. And so are a map's and a
    /// set's `toList`, and the functions that convert one's store, which the backend calls to read one, as `dbg` does,
    /// or to box one for its type's description, where nothing names them (see `Maps.toList` and `Maps.convertedStore`),
    /// and, in a program with measured values, `printers`, the functions `dbg` writes one with (see
    /// `MeasuredText.printerFunctions`), a dimension's attached `toString` among them. A member access `x.m` keeps
    /// nothing by `m`: it reads a field, and a read of a definition attached to `x`'s type is written as a call of that
    /// definition before this, as `xs.length` is `list.length(xs)` (#3634).
    let internal reachedItems (instances: Map<NodeId, ContextInstance option list>) (own: Module) (exported: string list) (printers: string list) (inlined: TopLevelItem list) : TopLevelItem list =
        let bodies =
            inlined
            |> List.choose (function
                | Kind (Def (ValueDef(_, name, _, value))) -> Some (name, value)
                | _ -> None)
        // The members of the contexts whose type parameters `included` accepts.
        let membersOfContexts (included: (Identifier * TypeExpr option) list -> bool) =
            inlined @ own
            |> List.collect (function
                | Kind (Def (TypeDef(_, modifiers, parameters, Kind (TypeRecord fields)))) when modifiers |> List.contains Context && included parameters ->
                    fields |> List.choose (function TypeField(fieldName, _, _, _) -> Some fieldName | TypeFieldAttribute _ -> None)
                | _ -> [])
            |> Set.ofList
        let contextMembers = membersOfContexts (fun _ -> true)
        // The members of the contexts without parameters, each with the qualifier of its context's name, which an import
        // under an alias defines it under (`c.write`, of `c.Console`): another module's definition of the member's name
        // (`tcp.write`) isn't one.
        let plainContextMembers =
            inlined @ own
            |> List.collect (function
                | Kind (Def (TypeDef(name, modifiers, [], Kind (TypeRecord fields)))) when modifiers |> List.contains Context ->
                    let qualifier = if name.Contains '.' then name.Substring(0, name.LastIndexOf '.') else ""
                    fields |> List.choose (function TypeField(fieldName, _, _, _) -> Some (qualifier, fieldName) | TypeFieldAttribute _ -> None)
                | _ -> [])
            |> Set.ofList
        // A definition attached to a type (`int.zero`) is not one an import's alias qualifies, whatever its name.
        let typeNames = inlined @ own |> List.choose (function Kind (Def (TypeDef(name, _, _, _))) -> Some name | _ -> None) |> Set.ofList
        let isAttached (name: string) =
            let qualifier = name.Substring(0, name.LastIndexOf '.')
            TypeResolution.isBuiltInTypeName qualifier || typeNames.Contains qualifier
        let rootNames =
            own
            |> List.collect (function
                | Kind (Def (ValueDef(_, _, _, value))) | Kind (Expr value) -> SyntaxTree.referencedNames value @ synthesizedMembersIn instances value
                | _ -> [])
        // A definition kept whatever refers to it: a context's member, or a plain context's under its qualifier.
        let alwaysReached (name: string) =
            contextMembers.Contains name
            || (name.Contains "."
                && not (isAttached name)
                && plainContextMembers.Contains (name.Substring(0, name.LastIndexOf '.'), name.Substring(name.LastIndexOf '.' + 1)))
        // The definitions reached from `roots`: each one a name reached refers to. What a definition reaches is its
        // own to say, whatever else the program holds.
        let reach (roots: string list) : System.Collections.Generic.HashSet<string> =
            let valuesOf = System.Collections.Generic.Dictionary<string, ResizeArray<Expression>>()
            for name, value in bodies do
                match valuesOf.TryGetValue name with
                | true, values -> values.Add value
                | false, _ -> valuesOf[name] <- ResizeArray [ value ]
            let reached = System.Collections.Generic.HashSet<string>()
            let referenced = System.Collections.Generic.HashSet<string>()
            let pending = System.Collections.Generic.Queue<Expression>()
            let reachDefinition (name: string) =
                match valuesOf.TryGetValue name with
                | true, values when reached.Add name -> for value in values do pending.Enqueue value
                | _ -> ()
            let refer (name: string) = if referenced.Add name then reachDefinition name
            for name in valuesOf.Keys |> Seq.filter alwaysReached |> List.ofSeq do reachDefinition name
            for name in roots do refer name
            while pending.Count > 0 do
                let value = pending.Dequeue()
                for name in SyntaxTree.referencedNames value @ synthesizedMembersIn instances value do refer name
            reached
        // Each is reached by the name it is inlined under, and by the name its own module writes it by.
        let printing =
            [ Maps.toList; Sets.toList; Maps.convertedStore; Sets.convertedStore ] @ printers
            |> List.collect (fun name -> [ name; StandardLibrary.preludeDefinition name ])
        let reached = reach (rootNames @ exported @ printing)
        inlined
        |> List.filter (function
            | Kind (Def (ValueDef(_, name, _, _))) -> reached.Contains name
            | _ -> true)

    let internal exportedTypeNames (module': Module) =
        module'
        |> List.choose (function
            | Kind (Def (TypeDef(name, modifiers, _, _))) when modifiers |> List.contains Export -> Some name
            | _ -> None)
        |> Set.ofList

    /// `byName`, something of `imported`'s by the names of its definitions or types, with the same under each name it
    /// gives from its blocks (see `CheckedModule.BlockReExports`).
    let internal withBlockReExports (imported: CheckedModule) (byName: Map<string, 'a>) : Map<string, 'a> =
        imported.BlockReExports
        |> List.fold (fun acc (name, target) ->
            match byName |> Map.tryFind target with
            | Some found -> acc |> Map.add name found
            | None -> acc) byName

    /// The names of the values `imported` exports: its own exported definitions, those it re-exports from its blocks, and
    /// those of the program's parts, exported or not, which only the build's root imports (see `ComponentDefs.Parts`).
    let internal exportedValues (imported: CheckedModule) : Set<string> =
        let own = SyntaxTree.exportedValueNames imported.Own
        imported.BlockReExports |> List.fold (fun acc (name, target) -> if own.Contains target || Attributes.isPartName name then acc.Add name else acc) own

    /// The names of the types and contexts `imported` exports: its own, and those it re-exports from its blocks.
    let internal exportedTypes (imported: CheckedModule) : Set<string> =
        let own = exportedTypeNames imported.Own
        imported.BlockReExports |> List.fold (fun acc (name, target) -> if own.Contains target then acc.Add name else acc) own

    /// The units of measure `imported` exports, by name: those it declares with `export unit` (see `Units`), in any of
    /// its files, if it is split across files. A unit it imports is not one of them: it is not exported where it is
    /// imported (see `ImportMerging`).
    let internal exportedUnits (imported: CheckedModule) : Map<string, UnitInfo> =
        imported.Typed.Units |> Map.filter (fun _ info -> info.IsExport)

    /// What the file `module'` gives its importers by re-exporting its own `module name =` blocks at its top level, as
    /// `export shapes`: each re-export, with the names it gives that stand for a definition or type of the file. What a
    /// block re-exports from another file's module is a re-export of that module (see `Library`).
    let internal blockReExports (state: NyxCompiler.Infer.InferState) (module': Module) : (NyxCompiler.InferState.BlockImport * (string * string) list) list =
        let defined =
            module'
            |> List.choose (function
                | Kind (Def (ValueDef(_, name, _, _)))
                | Kind (Def (TypeDef(name, _, _, _))) -> Some name
                | _ -> None)
            |> Set.ofList
        state.BlockImports
        |> List.filter (fun blockImport -> blockImport.IsReExport && (NyxCompiler.InferState.blockAround state.ModuleBlocks blockImport.Import.Span).IsNone)
        |> List.map (fun blockImport -> blockImport, blockImport.Names |> Map.toList |> List.filter (snd >> defined.Contains))

    /// The definitions `imported` exports attached to the type `typeName`, as `Email.parse` to `Email`, whether the module
    /// defines the type or only attaches to it, as the prelude does to `list`.
    let private attachedTo (imported: CheckedModule) (typeName: string) : Set<string> =
        exportedValues imported |> Set.filter (fun name -> name.StartsWith(typeName + "."))

    /// The exports of `imported` that `selection` brings in unqualified: each name it selects, and the definitions
    /// attached to each type it selects, as `Email.parse` with `Email`, or `list.map` with `list`.
    let internal selectedExports (imported: CheckedModule) (selection: (Identifier * SourceSpan) list) : Set<string> =
        let names = selection |> List.map fst |> Set.ofList
        names |> Seq.map (attachedTo imported) |> Set.unionMany |> Set.union names


    /// The names an importer inlines a module's own value definitions under, for the backend (see
    /// `ownProgramItems`). A definition is inlined under its one name (see `DefinitionNames`), whatever the
    /// import, so it can't collide with a definition of the importer's or of another module's, and is the same
    /// definition in every module that imports it; the importer's references to it are written as that name (see
    /// `writeBlockAliases`). So is a definition attached to a type (`Regex.toString`): an instance the checker builds
    /// of it names it as the module that asks writes it, and is written with that name (see
    /// `InferState.ImportedNamesAsWritten`).
    ///
    /// Not so yet, and named as they were: of the standard library's (not `qualified`), those whose names, or whose
    /// names after the type they are attached to, start `__`, which the compiler and the backend call by those names
    /// (`__interpolate`, `__less`). Of those, an export keeps its name, and a private definition takes the module's
    /// own name. No name depends on the import: its alias, or what it selects.
    let private inlinedRenamesAfresh (qualified: bool) (checkedModule: CheckedModule) : Map<string, string> =
        let moduleName =
            checkedModule.Name
            |> Option.map IdentifierNames.sanitizeIdentifier
            |> Option.defaultValue "import"
        checkedModule.Own
        |> List.choose (function
            // A definition of the standard library that the compiler calls by its name keeps that name, under an
            // alias too. Every definition of the library whose name starts `__` is taken for one, until the compiler
            // has a table of those it calls.
            | Kind (Def (ValueDef(true, name, _, _))) when not qualified && name.StartsWith "__" -> None
            // Any other definition has its one name, however it is imported.
            | Kind (Def (ValueDef(_, name, _, _))) when (qualified || not (name.Substring(name.LastIndexOf '.' + 1).StartsWith "__")) ->
                Some (name, string (DefinitionNames.nameOf checkedModule.Names name))
            | Kind (Def (ValueDef(true, _, _, _))) -> None
            | Kind (Def (ValueDef(false, name, _, _))) -> Some (name, $"{moduleName}.{name}")
            | _ -> None)
        |> Map.ofList

    /// The renames worked out for a module, kept with the module: merging one import asks for them several times over,
    /// and every module of a program imports the prelude.
    let private keptRenames =
        System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, System.Collections.Concurrent.ConcurrentDictionary<bool, Map<string, string>>>()

    /// `inlinedRenamesAfresh`, worked out once for a module. The import `item` changes nothing of it.
    let private inlinedRenames (qualified: bool) (_item: ImportItem) (checkedModule: CheckedModule) : Map<string, string> =
        keptRenames.GetOrCreateValue(checkedModule).GetOrAdd(qualified, fun _ -> inlinedRenamesAfresh qualified checkedModule)

    /// The name the import `item` of `checkedModule` inlines each of its definitions under (see `ownProgramItems`).
    /// The renames are worked out once, when it is given the import, so give it the import once and look names up in
    /// what it gives back: working them out for each name is quadratic in the size of the module.
    let internal inlinedNames (qualified: bool) (item: ImportItem) (checkedModule: CheckedModule) : string -> string =
        let renames = inlinedRenames qualified item checkedModule
        fun name -> renames |> Map.tryFind name |> Option.defaultValue name


    /// The names `imported`, from `origin`, gives its importers, each with the module that defines it: its own exports,
    /// and what it re-exports, which for a whole-module re-export (`export m`) is everything `m` gives, so through
    /// chains of them.
    let rec internal exportSources (origin: ModuleOrigin) (imported: CheckedModule) : Map<string, ModuleOrigin> =
        let own =
            Set.union (exportedValues imported) (exportedTypes imported)
            |> Seq.map (fun name -> name, origin)
            |> Map.ofSeq
        imported.ReExports
        |> List.fold (fun sources reExport -> reExportSources reExport |> Map.fold (fun acc name source -> Map.add name source acc) sources) own

    /// The names the re-export `reExport` gives the importers of the module that writes it, each with the module that
    /// defines it.
    and internal reExportSources (reExport: ReExported) : Map<string, ModuleOrigin> =
        let all = exportSources reExport.Origin reExport.Module
        match reExport.Item.Selection with
        | Some selection -> selection |> List.choose (fun (name, _) -> all |> Map.tryFind name |> Option.map (fun source -> name, source)) |> Map.ofList
        | None -> all

    /// The module a re-export names, as it is written.
    let private writtenSource (item: ImportItem) =
        match item.Source with
        | ModuleImport name -> name
        | PathImport path -> $"\"{path}\""

    /// An error for each name a whole re-export gives that the module `own` defines itself, or that a re-export before
    /// it gives from elsewhere, at the whole one, naming both. Each re-export is given with what it gives, by where each
    /// name is defined: in a module, or in a block of `own`, by the name of its definition there. Its fix turns the whole
    /// re-export into one that selects the rest of what it gives.
    let private clashesAmong (own: Module) (reExports: (ImportItem * Map<string, Choice<ModuleOrigin, string>>) list) : Diagnostic list =
        let defined =
            own
            |> List.choose (function
                | Kind (Def (ValueDef(_, name, _, _)))
                | Kind (Def (TypeDef(name, _, _, _))) -> Some name
                | _ -> None)
            |> Set.ofList
        let fix (item: ImportItem) (sources: Map<string, _>) (clashing: Set<string>) =
            match sources.Keys |> Seq.filter (clashing.Contains >> not) |> List.ofSeq with
            | [] -> []
            | rest ->
                let written = writtenSource item
                [ { Title = $"Re-export only what doesn't clash from '{written}'"
                    Edits = [ { Span = item.Span; NewText = $"""{written} ({String.concat ", " rest})""" } ] } ]
        reExports
        |> List.fold (fun (given: Map<string, Choice<ModuleOrigin, string> * ImportItem>, errors) (item, sources) ->
            let written = writtenSource item
            let clashes =
                match item.Selection with
                | Some _ -> []
                | None ->
                    sources
                    |> Map.toList
                    |> List.choose (fun (name, source) ->
                        if defined.Contains name then
                            Some (name, $"'{name}' is re-exported from '{written}', but this module defines '{name}' too", SourceSpan.none)
                        else
                            match given |> Map.tryFind name with
                            | Some (other, earlier) when other <> source ->
                                let message = $"'{name}' is re-exported from '{written}', but also from '{writtenSource earlier}', where it is another definition"
                                Some (name, message, earlier.Span)
                            | _ -> None)
            let fixes = fix item sources (clashes |> List.map (fun (name, _, _) -> name) |> Set.ofList)
            let errors =
                errors
                @ (clashes
                   |> List.map (fun (name, message, earlier) ->
                       { (Diagnostics.at DiagnosticCodes.ReExportClash item.Span message |> Diagnostics.about name) with Fixes = fixes }
                       |> Diagnostics.withRelated earlier "Re-exported here too"))
            Map.fold (fun acc name source -> acc |> Map.add name (source, item)) given sources, errors) (Map.empty, [])
        |> snd

    let private ofModules (reExports: ReExported list) =
        reExports |> List.map (fun reExport -> reExport.Item, reExportSources reExport |> Map.map (fun _ origin -> Choice1Of2 origin))

    /// An error for each name a whole-module re-export (`export m`) gives that the module `own` defines itself, or that
    /// a re-export before it gives from another module (see `clashesAmong`).
    let internal reExportClashes (own: Module) (reExports: ReExported list) : Diagnostic list =
        clashesAmong own (ofModules reExports)

    /// `reExportClashes` for the re-exports of `own`'s blocks (see `blockReExports`), each with the names it gives
    /// and what they stand for, among its re-exports of other modules, `reExports`.
    let internal blockReExportClashes (own: Module) (reExports: ReExported list) (blockReExports: (ImportItem * (string * string) list) list) : Diagnostic list =
        let blocks = blockReExports |> List.map (fun (item, given) -> item, given |> List.map (fun (name, target) -> name, Choice2Of2 target) |> Map.ofList)
        let spans = blocks |> List.map (fun (item, _) -> item.Span) |> Set.ofList
        clashesAmong own (ofModules reExports @ blocks |> List.sortBy (fun (item, _) -> item.Span.Start))
        |> List.filter (fun diagnostic -> diagnostic.Span |> Option.exists spans.Contains)

    /// The error for each name `item` selects that `imported` does not export, with the exports closest to it.
    let internal unexportedSelections (item: ImportItem) (imported: CheckedModule) : Diagnostic list =
        let own = Set.unionMany [ exportedValues imported; exportedTypes imported; Set.ofSeq (exportedUnits imported).Keys ]
        let exports = imported.ReExports |> List.fold (fun names reExport -> Set.union names (Set.ofSeq (reExportSources reExport).Keys)) own
        let shown =
            match item.Source with
            | ModuleImport name -> name
            | PathImport path -> path
        // A type the module only attaches definitions to, as the prelude does to `list`, is selected for them.
        item.Selection
        |> Option.defaultValue []
        |> List.filter (fun (name, _) -> not (exports.Contains name) && (attachedTo imported name).IsEmpty)
        |> List.map (fun (name, span) ->
            NameSuggestions.unknown DiagnosticCodes.NotExported span $"'{shown}' does not export '{name}'" exports name)

    /// The members of the ambient contexts `carried` names that `checkedModule` records (see
    /// `TypedModule.AmbientMembers`), each under the name `ownProgramItems` inlines its definition under.
    let internal ambientMembersForImport (qualified: bool) (item: ImportItem) (checkedModule: CheckedModule) (carried: Set<string>) : AmbientMember list =
        let renames = inlinedRenames qualified item checkedModule
        checkedModule.Typed.AmbientMembers
        |> List.filter (fun ambient -> carried.Contains ambient.Context)
        |> List.map (fun ambient -> { ambient with Definition = renames |> Map.tryFind ambient.Definition |> Option.defaultValue ambient.Definition })



    /// The renames of a module's own definitions for a program that reaches it (see `inlinedRenamesAfresh`).
    let private programRenames (checkedModule: CheckedModule) : Map<string, string> =
        keptRenames.GetOrCreateValue(checkedModule).GetOrAdd(not checkedModule.InLibrary, fun qualified -> inlinedRenamesAfresh qualified checkedModule)

    /// A module's own tests, each with its definition named as a program that reaches the module names it.
    let internal ownProgramTests (checkedModule: CheckedModule) : Test list =
        let renames = programRenames checkedModule
        checkedModule.OwnTests
        |> List.map (fun test ->
            let definition = writtenName checkedModule test.Definition
            { test with Definition = renames |> Map.tryFind definition |> Option.defaultValue definition })

    /// The definitions a module itself exports from a component, named in the same way.
    let internal ownProgramComponentExports (checkedModule: CheckedModule) : ComponentExport list =
        let renames = programRenames checkedModule
        checkedModule.OwnComponentExports
        |> List.map (fun export ->
            let definition = writtenName checkedModule export.Definition
            { export with Definition = renames |> Map.tryFind definition |> Option.defaultValue definition })

    /// The names a module's own definitions are written by, by the names a program that reaches the module holds them
    /// under (see `TypedModule.WrittenNames`), where the two differ. `underAlias` is the alias the module is imported
    /// under where the compiler made the import, as it does a host's (see `Hosts.importAlias`): what the module exports
    /// is then written under it, `__host.run`, which no source writes, so a stack leaves it out.
    let internal ownProgramWrittenNames (underAlias: string option) (checkedModule: CheckedModule) : Map<string, string> =
        let renames = programRenames checkedModule
        checkedModule.Own
        |> List.fold (fun names own ->
            match own.Kind with
            | Def (ValueDef(isExport, name, _, _)) ->
                let inlined = renames |> Map.tryFind name |> Option.defaultValue name
                let written =
                    match underAlias with
                    | Some alias when isExport -> $"{alias}.{name}"
                    | _ -> nameAsWritten checkedModule.Name name
                if inlined = written then names else names |> Map.add inlined written
            | _ -> names) Map.empty

    let private keptProgramItems = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, TopLevelItem list>()

    /// A module's own definitions as a program that reaches the module holds them: each value under its name, with
    /// its references to the module's own written as their names, and each type. They are the module's alone to say,
    /// whoever imports it and however, so they are worked out once for it.
    let internal ownProgramItems (checkedModule: CheckedModule) : TopLevelItem list =
        keptProgramItems.GetValue(checkedModule, fun _ ->
            let renames = keptRenames.GetOrCreateValue(checkedModule).GetOrAdd(not checkedModule.InLibrary, fun qualified -> inlinedRenamesAfresh qualified checkedModule)
            let rename (name: string) = renames |> Map.tryFind name |> Option.defaultValue name
            checkedModule.Own
            |> List.choose (function
                | Kind (Def (ValueDef(_, name, typeOpt, expr))) as item ->
                    Some { item with Kind = Def (ValueDef(false, rename name, typeOpt, renameReferencesInExpr checkedModule.Typed renames expr)) }
                | Kind (Def (TypeDef _)) as typeDef -> Some typeDef
                | _ -> None))

    let private keptProgramNames = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, System.Collections.Generic.HashSet<string>>()

    /// The names a program that reaches a module holds the module's own value definitions under (see
    /// `ownProgramItems`). Worked out once for the module.
    let internal ownProgramNames (checkedModule: CheckedModule) : System.Collections.Generic.HashSet<string> =
        keptProgramNames.GetValue(checkedModule, fun _ ->
            let renames = keptRenames.GetOrCreateValue(checkedModule).GetOrAdd(not checkedModule.InLibrary, fun qualified -> inlinedRenamesAfresh qualified checkedModule)
            let names = System.Collections.Generic.HashSet<string>()
            for item in checkedModule.Own do
                match item.Kind with
                | Def (ValueDef(_, name, _, _)) -> names.Add(renames |> Map.tryFind name |> Option.defaultValue name) |> ignore
                | _ -> ()
            names)

    /// What `byName` knows of a module's own value definitions, by the names `Typed` knows them by (see
    /// `CheckedModule.OwnRenames`), by the names a program that reaches the module holds them under (see
    /// `ownProgramItems`).
    let private ownProgramByName (checkedModule: CheckedModule) (byName: Map<string, 'a>) : Map<string, 'a> =
        let renames = keptRenames.GetOrCreateValue(checkedModule).GetOrAdd(not checkedModule.InLibrary, fun qualified -> inlinedRenamesAfresh qualified checkedModule)
        checkedModule.Own
        |> List.fold (fun known item ->
            match item.Kind with
            | Def (ValueDef(_, name, _, _)) ->
                match byName |> Map.tryFind (checkedModule.OwnRenames |> Map.tryFind name |> Option.defaultValue name) with
                | Some found -> known |> Map.add (renames |> Map.tryFind name |> Option.defaultValue name) found
                | None -> known
            | _ -> known) Map.empty

    let private keptProgramTypes = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, Map<string, Ty>>()
    let private keptProgramContexts = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, Map<string, Ty list>>()

    /// The types of a module's own definitions, as a program that reaches the module names them, so that the backend
    /// knows them as it knows the root's own (the layout of an imported record, say). Worked out once for the module.
    let internal ownProgramTypes (checkedModule: CheckedModule) : Map<string, Ty> =
        keptProgramTypes.GetValue(checkedModule, fun _ -> ownProgramByName checkedModule checkedModule.Typed.Types)

    /// The contexts a module's own definitions declare (see `TypedModule.DeclaredContexts`), named in the same way.
    let internal ownProgramContexts (checkedModule: CheckedModule) : Map<string, Ty list> =
        keptProgramContexts.GetValue(checkedModule, fun _ -> ownProgramByName checkedModule checkedModule.Typed.DeclaredContexts)

    /// `instances` with each definition one is made of named as `rename` names it.
    let internal renameInstances (rename: string -> string) (instances: Map<NodeId, ContextInstance option list>) : Map<NodeId, ContextInstance option list> =
        let rec renameInstance instance =
            match instance with
            | InstanceSynthesized members -> InstanceSynthesized(members |> List.map (fun (memberName, definition) -> memberName, rename definition))
            | InstanceDerived members -> InstanceDerived(members |> List.map (fun (memberName, definition, at) -> memberName, rename definition, at))
            | InstanceForVariable(context, inner) -> InstanceForVariable(context, renameInstance inner)
            | InstanceInScope _
            | InstanceBuiltIn -> instance
        instances |> Map.map (fun _ found -> found |> List.map (Option.map renameInstance))

    let private keptProgramInstances = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, Map<NodeId, ContextInstance option list>>()

    /// The instances the calls in a module's own definitions find, as a program that reaches the module holds them
    /// (see `ownProgramItems`): the definitions they name are named as the program names them, so a private
    /// `__toString_1` a module derives is `two.__toString_1` (#1812). Worked out once for the module.
    let internal ownProgramInstances (checkedModule: CheckedModule) : Map<NodeId, ContextInstance option list> =
        keptProgramInstances.GetValue(checkedModule, fun _ ->
            let renames = keptRenames.GetOrCreateValue(checkedModule).GetOrAdd(not checkedModule.InLibrary, fun qualified -> inlinedRenamesAfresh qualified checkedModule)
            checkedModule.OwnInstances |> renameInstances (fun name -> renames |> Map.tryFind name |> Option.defaultValue name))

    /// What names the own definitions of `checkedModule` where it is the root of a program: each under its name, as
    /// those of the modules it reaches are (see `ownProgramItems`). `rootProgram` then gives the module with them so:
    /// the definitions, each reference to one that the checker resolved to it, and what the module knows of them by
    /// name. Not named so yet: a definition whose name starts `__`, which the compiler made and calls by that name,
    /// and one renamed already (see `CheckedModule.OwnRenames`).
    let internal rootNames (checkedModule: CheckedModule) : RootNames =
        { Renames =
            programRenames checkedModule
            |> Map.filter (fun name _ -> not (name.StartsWith "__") && not (checkedModule.OwnRenames.ContainsKey name))
          Own = checkedModule.Own.Length
          Module = checkedModule.Name
          Written = Map.empty }

    /// `typed` as the root of a program (see `rootNames`), by what `typed.Root` says. A module with none is given
    /// back as it is.
    let internal rootProgram (typed: TypedModule) : TypedModule =
        match typed.Root with
        | None -> typed
        | Some root when root.Renames.IsEmpty -> typed
        | Some root ->
            let renames = root.Renames
            let rename (name: string) = renames |> Map.tryFind name |> Option.defaultValue name
            let inlined, own = List.splitAt (typed.Module.Length - root.Own) typed.Module
            let named =
                own
                |> List.map (fun item ->
                    match item.Kind with
                    | Def (ValueDef(isExport, name, typeOpt, value)) ->
                        { item with Kind = Def (ValueDef(isExport, rename name, typeOpt, renameRootReferences typed renames value)) }
                    | Expr value -> { item with Kind = Expr (renameRootReferences typed renames value) }
                    | _ -> item)
            let byName (known: Map<string, 'a>) =
                renames |> Map.fold (fun known name inlined -> match known |> Map.tryFind name with Some found -> known |> Map.add inlined found | None -> known) known
            { typed with
                Root = Some { root with Renames = Map.empty; Written = renames |> Map.fold (fun written name inlined -> written |> Map.add inlined name) Map.empty }
                Module = inlined @ named
                Types = byName typed.Types
                // A field's default is given by a function of the module's, called by its name (see `FieldDefaults`).
                TypeDefs =
                    typed.TypeDefs
                    |> Map.map (fun _ info ->
                        if info.FieldDefaults.IsEmpty then info
                        else { info with FieldDefaults = info.FieldDefaults |> Map.map (fun _ definition -> rename definition) })
                DeclaredContexts = byName typed.DeclaredContexts
                ContextInstances = renameInstances rename typed.ContextInstances
                Tests = typed.Tests |> List.map (fun test -> { test with Definition = rename test.Definition })
                ComponentExports = typed.ComponentExports |> List.map (fun export -> { export with Definition = rename export.Definition })
                AmbientMembers = typed.AmbientMembers |> List.map (fun ambient -> { ambient with Definition = rename ambient.Definition })
                ParameterDefaults = typed.ParameterDefaults |> Map.map (fun _ defaults -> { defaults with Defaults = defaults.Defaults |> Map.map (fun _ name -> rename name) })
                WrittenNames =
                    renames |> Map.fold (fun written name inlined -> written |> Map.add inlined (nameAsWritten root.Module name)) typed.WrittenNames }

    /// Keeps the first definition of each name, so a module inlined along two import paths appears once.
    let internal distinctDefinitions (items: TopLevelItem list) : TopLevelItem list =
        let seen = System.Collections.Generic.HashSet<string>()
        items
        |> List.filter (function
            | Kind (Def (ValueDef(_, name, _, _))) -> seen.Add("value:" + name)
            | Kind (Def (TypeDef(name, _, _, _))) -> seen.Add("type:" + name)
            | _ -> true)

    let internal mergeTypeDefs (target: Map<string, TypeDefInfo>) (incoming: Map<string, TypeDefInfo>) =
        incoming
        |> Map.fold (fun acc key value ->
            if Map.containsKey key acc then acc else acc |> Map.add key value) target

    /// The type `ty` of an imported module's exported value as the importer's scope binds it: every type variable left in
    /// it is quantified, so each use takes fresh ones. The imported module numbered its variables separately from the
    /// importer, so they are first renumbered below zero, where the importer never numbers one: a quantified variable
    /// that shared an id with one of its fresh replacements would be replaced twice.
    let internal quantifyImported (ty: Ty) : TypeScheme =
        // A context variable keeps its name, which a call binds it by (see `ContextVariables`).
        let contextVariables = FunctionContexts.variablesIn ty
        let renumbered =
            TypeEnv.freeTyVars ty
            |> Seq.mapi (fun index id -> id, TyVar (TyVar.ordinary (-(index + 1)) (contextVariables |> Map.tryFind id |> Option.flatten)))
            |> Map.ofSeq
        TypeEnv.generalize TypeEnv.empty (Unifier.apply renumbered ty)
