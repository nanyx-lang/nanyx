namespace NyxCompiler

open Parser.Program

/// A script: a module without an `@entry` whose top-level statements are the program. They run as its entry point,
/// passed to the console host's `run` as an `@entry` def is (see `Attributes`), so they read and write through the
/// `Console` the host provides. A value of the script that needs a context (`def line = readLine()`) runs in the entry
/// point too, as a local def, in the order written, so it is computed once; one that needs none stays at the top level
/// (see `InferState.ScriptEntryValues`).
module Scripts =
    /// `module'` with its statements made the body of a lambda passed to the host's `run`, followed by `()`, so that the
    /// lambda's type stays as it is when a value is moved in after the last statement (see `asDefinition`). A statement
    /// in a module block (`inBlock`) is left where it is, to be reported. In a module with `@entry`s (`entries`), whose
    /// calls of their host's `run` are not statements, the statements run before them, as they would at the top level,
    /// and the host is imported once. The host is `host`: a package's, or the console host for a loose script. With the
    /// entry point and the lambda's node, if there are any statements.
    let asEntry (host: Host) (inBlock: SourceSpan -> bool) (entries: EntryPoint list) (module': Module) : Module * (EntryPoint * NodeId) option =
        let entryCalls = entries |> List.collect _.Call |> Set.ofList
        let isEntryCall (item: TopLevelItem) =
            match item.Kind with
            | Expr expr -> entryCalls.Contains expr.Id
            | _ -> false
        let isStatement (item: TopLevelItem) =
            match item.Kind with
            | Expr expr -> not (inBlock expr.Span) && not (entryCalls.Contains expr.Id)
            | _ -> false
        match module' |> List.filter isStatement with
        | [] -> module', None
        | statements ->
            let body =
                (statements |> List.choose (function Kind (Expr expr) -> Some (Statement.from expr (ExprStatement expr)) | _ -> None))
                @ [ Statement.synthetic (ExprStatement (Expression.synthetic UnitExpr)) ]
            let lambda = Expression.synthetic (Lambda([], Expression.synthetic (Block body), false))
            let call = Expression.synthetic (FunctionCall($"{Hosts.importAlias}.{Hosts.runFunction}", None, [ lambda ]))
            let entry =
                { Attribute = call.Id
                  Name = "the script"
                  Host = host
                  Argument = SourceSpan.none
                  Call = [ call.Id ]
                  Parts = [] }
            let items = module' |> List.filter (fun item -> not (isStatement item) && not (isEntryCall item))
            // A script sees the host's prelude, as any module of a program does: only the host is imported for it.
            let hostImport = if entries.IsEmpty then [ Attributes.hostImport host ] else []
            hostImport @ items @ [ TopLevelItem.synthetic (Expr call) ] @ (module' |> List.filter isEntryCall), Some (entry, lambda.Id)
    /// The name of the def a script's entry point is made into once it is typed (see `asDefinition`). No code can write
    /// a name that starts with `__`.
    let definitionName = "__script"

    /// `entryTy`, the type of a script's entry point, requiring of the plain contexts only those that are ambient in the
    /// module (`ambient`, by name): the statements run in those, and in no other. A statement that calls a function whose
    /// type is an error leaves the entry point's contexts open, to take on all those the host's `run` provides, those
    /// the script's scope doesn't bring in among them; the backend would then look for members that nothing supplies.
    let withAmbientContextsOnly (ambient: Set<Identifier>) (entryTy: Ty) : Ty =
        match entryTy with
        | TyFunc(input, output, own) ->
            TyFunc(input, output, own |> List.filter (function TyApply(name, []) -> ambient.Contains name | _ -> true))
        | _ -> entryTy

    /// `module'`, a script typed as `asEntry` made it, with each of its values in `entryValues` moved from the top level
    /// into the entry point `entry`, as a local def among the statements in the order they are written, and the entry
    /// point made a def of its own, `__script`, which the call of the host's `run` names. Its type, `entryTy`, writes the
    /// contexts it requires, `[Console]`, so that the backend passes their members to it, and from it to the lambdas in
    /// it, as it does for an `@entry` def that infers them. With the node of the name the call passes, to be typed as
    /// the entry point is.
    let asDefinition (entry: EntryPoint) (entryValues: Set<string>) (entryTy: Ty) (module': Module) : Module * NodeId =
        let moved =
            module'
            |> List.choose (function
                | Kind (Def (ValueDef(_, name, typeOpt, value))) when entryValues.Contains name ->
                    Some (Statement.from value (DefStatement(false, name, typeOpt, value)))
                | _ -> None)
        let annotation =
            match Unifier.unalias entryTy with
            | TyFunc(_, _, contexts) ->
                match contexts |> List.choose (function TyApply(name, []) -> Some (TypeExpr.synthetic (TypeName name)) | _ -> None) with
                | [] -> None
                | written -> Some (TypeExpr.synthetic (TypeContext written))
            | _ -> None
        let named = Expression.synthetic (IdentifierExpr definitionName)
        let items =
            module'
            |> List.collect (fun item ->
                match item.Kind with
                | Def (ValueDef(_, name, _, _)) when entryValues.Contains name -> []
                | Expr ({ Kind = FunctionCall(run, span, [ { Kind = Lambda(parameters, body, takesUnit) } as lambda ]) } as call)
                    when call.Id = entry.Attribute ->
                    let body =
                        match body.Kind with
                        // The `()` that ends the body stays last.
                        | Block statements ->
                            let written, final = List.splitAt (statements.Length - 1) statements
                            { body with Kind = Block ((written @ moved |> List.sortBy _.Span.Start) @ final) }
                        // Statements that wait were rewritten into one call, a top-level `concurrent { ... }`'s say
                        // (#3737): the values run before it.
                        | _ when moved.IsEmpty -> body
                        | _ -> { body with Kind = Block (moved @ [ Statement.from body (ExprStatement body) ]) }
                    let lambda = { lambda with Kind = Lambda(parameters, body, takesUnit) }
                    [ TopLevelItem.synthetic (Def (ValueDef(false, definitionName, annotation, lambda)))
                      { item with Kind = Expr { call with Kind = FunctionCall(run, span, [ named ]) } } ]
                | _ -> [ item ])
        items, named.Id
