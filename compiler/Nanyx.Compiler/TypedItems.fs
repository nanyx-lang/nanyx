namespace NyxCompiler

open Parser.Program
open NyxCompiler.ExpressionRewrites

/// What `Compiler` makes of a module once it is typed: its types resolved by the substitution unification found, and
/// its typed items turned back into the syntax the backend reads.
module internal TypedItems =
    /// Applies the substitution found by unification to everything inference produced.
    /// A definition's type is reported with the rest variables that only stand for tags it gives out closed (see
    /// `Unifier.outputOnlyRestVars`): a union widened by a call, as a `proc` block's is by each `try`, is left
    /// open for more tags, but no more can come once the definition is done. A rest a context the definition requires
    /// is applied to is left open (`contexts` has each one's contexts): an instance can add tags to it, as
    /// `FromString(int)`'s `#invalidInt` does to the `failure` of `[FromString(a)] string -> #some(a) | failure`.
    let internal resolveTypes (subst: Subst) (types: Map<string, Ty>) (contexts: Map<string, TypeExpr list>) (typeDefs: Map<string, TypeDefInfo>) (items: TypedTopLevelItem list) =
        let closeOutputRests name ty =
            let contextVars = contexts |> Map.tryFind name |> Option.defaultValue [] |> List.collect NyxCompiler.TypeResolution.annotationVarNames |> Set.ofList
            let closed =
                Unifier.outputOnlyRestVars ty
                |> List.filter (fun v -> not (v.Name |> Option.exists contextVars.Contains))
                |> List.map (fun v -> v.Id, TyUnion [])
                |> Map.ofList
            if closed.IsEmpty then ty else Unifier.apply closed ty
        let resolvedTypes = types |> Map.map (fun name ty -> Unifier.applySolved subst ty |> closeOutputRests name)
        let resolvedTypeDefs =
            typeDefs
            |> Map.map (fun _ info ->
                // A definition's type variables are its own: its parameters stand for the types it is applied to, and a
                // context's member's own variables are instantiated at each call. They mean nothing the module found
                // for a variable of the same id: an imported definition's are numbered by the module it came from.
                let ownSubst = TypeEnv.freeTyVars info.Underlying |> Set.fold (fun acc id -> acc |> Map.remove id) subst
                { info with Underlying = Unifier.apply ownSubst info.Underlying })
        let rec applyTypedExpr (typedExpr: TypedExpr) =
            { typedExpr with
                Type = Unifier.applySolved subst typedExpr.Type
                Body = typedExpr.Body |> Option.map applyTypedExpr
                Statements = typedExpr.Statements |> Option.map (List.map applyTypedStatement)
                MatchArms = typedExpr.MatchArms |> Option.map (List.map applyTypedMatchArm)
                Arguments = typedExpr.Arguments |> Option.map (List.map applyTypedExpr) }
        and applyTypedStatement statement =
            match statement with
            | TypedDefStatement(isExport, name, typeOpt, expr) ->
                TypedDefStatement(isExport, name, typeOpt, applyTypedExpr expr)
            | TypedExprStatement expr -> TypedExprStatement (applyTypedExpr expr)
            | TypedUseStatement expr -> TypedUseStatement (applyTypedExpr expr)
            | TypedImportStatement _
            | TypedTypeDefStatement _ -> statement
        and applyTypedMatchArm (patterns, expr) =
            let mappedPatterns =
                patterns |> List.map (fun pattern -> { pattern with Type = Unifier.applySolved subst pattern.Type })
            (mappedPatterns, applyTypedExpr expr)
        let resolvedItems =
            items
            |> List.map (fun item ->
                match item with
                | TypedExprItem expr -> TypedExprItem (applyTypedExpr expr)
                | TypedDef (TypedValueDef(isExport, name, typeOpt, expr)) ->
                    TypedDef (TypedValueDef(isExport, name, typeOpt, applyTypedExpr expr))
                | TypedDef (TypedTypeDef _)
                | TypedImport _
                | TypedModuleDecl _ -> item)
        resolvedTypes, resolvedTypeDefs, resolvedItems

    /// `expr` with each builder block that uses no workflow keyword (`blocks`, by the node of the call it is written
    /// as) replaced by its block, which runs where it is written.
    let internal inlineWorkflowBlocks (blocks: Set<NodeId>) (expr: Expression) : Expression =
        if blocks.IsEmpty then
            expr
        else
            expr
            |> mapExpressionKinds (fun current kind ->
                match kind with
                | FunctionCall(_, _, [ Kind (Lambda([], body, _)) ]) when blocks.Contains current.Id -> body.Kind
                | other -> other)

    /// The module as the backend will see it: the typed items turned back into syntax, with each pipe to an
    /// attached function, and each hole that calls a derived definition, written with the name it resolved to (`pipeTargets`), each operator that calls a definition as
    /// that call (`operatorCalls`, through the instance `operatorInstances` gives where it has one), each expression inference read as another as that one (`readAs`), each statement a block collects as the call that collects it (`collected`), each value an optional field is given as the option it is (`optionalArguments`), each field a default fills in as a call of the function that gives it (`filledDefaults`),
    /// each read of a built-in property as a call (`properties`), each builder block that uses no keyword as its block
    /// (`workflowBlocks`), and without import statements. `defer` compiles the module's errors to traps first, for a
    /// debug build, and gives the diagnostics it placed, which are returned with the module.
    let internal moduleFromTypedItems (defer: Expression -> Expression * Diagnostic list) (pipeTargets: Map<NodeId, Identifier>) (operatorCalls: Map<NodeId, Identifier>) (operatorInstances: Map<NodeId, TypeExpr>) (readAs: Map<NodeId, Expression>) (collected: Map<NodeId, Expression>) (optionalArguments: Map<NodeId, NodeId option>) (filledDefaults: Map<NodeId, (Identifier * Expression) list>) (filledArguments: Map<NodeId, Expression list>) (properties: Map<NodeId, BuiltInProperty>) (workflowBlocks: Set<NodeId>) (items: TypedTopLevelItem list) : Module * Diagnostic list =
        let lower (expr: Expression) =
            let deferred, placed = defer expr
            // An expression an error made a trap stays one, though inference read it as another, as it does a unit
            // literal (#2966), or found the definition a pipe calls, as a pipe that passes a named argument by position
            // has (#3915). A module without errors is given back as it is, with none.
            let readAs, collected, pipeTargets =
                if LanguagePrimitives.PhysicalEquality deferred expr then readAs, collected, pipeTargets
                else
                    let trapped =
                        SyntaxTree.expressionsWithin deferred
                        |> List.choose (fun within -> match within.Kind with CrashSyntax.Call _ -> Some within.Id | _ -> None)
                        |> Set.ofList
                    let untrapped (rewrites: Map<NodeId, 'T>) = rewrites |> Map.filter (fun node _ -> not (trapped.Contains node))
                    untrapped readAs, untrapped collected, untrapped pipeTargets
            deferred |> FieldDefaults.writeFilled optionalArguments filledDefaults filledArguments |> retargetPipes pipeTargets |> callOperators operatorCalls operatorInstances |> writeAsRead readAs |> CollectStatements.writeCollected collected |> callBuiltInProperties properties |> inlineWorkflowBlocks workflowBlocks, placed
        let lowered =
            items
            |> List.choose (function
                | TypedModuleDecl name -> Some (ModuleDecl(false, name), [])
                | TypedImport _ -> None
                | TypedDef (TypedValueDef(isExport, name, typeOpt, expr)) ->
                    let value, placed = lower expr.Expr
                    Some (Def (ValueDef(isExport, name, typeOpt, value)), placed)
                | TypedDef (TypedTypeDef(name, modifiers, parameters, body)) ->
                    Some (Def (TypeDef(name, modifiers, parameters, body)), [])
                | TypedExprItem expr ->
                    let value, placed = lower expr.Expr
                    Some (Expr value, placed))
        lowered |> List.map (fst >> TopLevelItem.synthetic), lowered |> List.collect snd

    /// `typeDefs` with each type `origin` defines given the doc comment its definition has in `docs`, the doc comments of
    /// `origin`'s file, which a type's description says of it (see `TypeDefInfo.Doc`).
    let internal withDocs (origin: ModuleOrigin) (docs: Lazy<FileDocComments>) (typeDefs: Map<string, TypeDefInfo>) =
        if typeDefs |> Map.exists (fun _ info -> info.Home = origin && not info.IsContext) then
            let docs = docs.Value
            let declaredAt = docs.TopLevel |> Map.ofList
            let textAt (span: SourceSpan) =
                docs.Comments |> List.tryPick (fun comment -> match comment.Target with DocumentsDeclaration at when at = span -> Some comment.Text | _ -> None)
            typeDefs
            |> Map.map (fun name info ->
                match declaredAt |> Map.tryFind name |> Option.bind textAt with
                | Some text when info.Home = origin -> { info with Doc = text }
                | _ -> info)
        else typeDefs
