/// What `nanyx run --show-values` shows: each value the program's own code binds or gives, made a call of
/// `DbgSyntax.shown` around it, which is lowered as a `dbg` is but reported to the runtime's `value`, not its `dbg`.
/// A value is shown where it is bound or given: a local `def` that isn't a function, at the `def`, and a top-level one,
/// at its value; a statement whose value isn't `()`, the last of a block among them; a lambda's body that isn't a
/// block; and a script's top-level expression. A function is left out, as is a value of no type worth reading (`()`,
/// an empty record or a function), a written `dbg`, and what the compiler made up: a node with no file, or a name that
/// starts `__`, and the whole of a definition of such a name. Only the program's own files are shown (`files`): a
/// library's code is left as it is.
///
/// Each function of those files, a lambda, a top-level def's or a local one's, is entered too: its body is made a call
/// of `DbgSyntax.entered` around it, which tells the runtime's `entered` where the function is written before the body
/// runs, so that a tool knows which functions ran, and which didn't, though a function that ran showed no value.
/// `functionsIn` lists them.
module Transpiler.Wasm.ShownValues

open Parser.Program

open NyxCompiler

/// A function `--show-values` reports entering: where it is written, its lambda's span, and the name of the `def` whose
/// value it is, top-level or local, if it is one.
type ShownFunction = { Span: SourceSpan; Definition: Identifier option }

/// Whether a value of `ty` is worth showing: not `()`, an empty record or a function.
let rec private worthShowing (ty: Ty) : bool =
    match ty with
    | TyAlias(_, _, aliased) -> worthShowing aliased
    | TyPrimitive "unit"
    | TyFunc _ -> false
    | TyRecord(fields, _) -> not fields.IsEmpty
    | _ -> true

/// Whether `name` is one the compiler made up, which code can't write.
let private madeUp (name: Identifier) : bool = MadeUpNames.isMadeUp name

/// Whether `expr` is one the compiler made up, or a written `dbg`, which is shown as it is.
let private leftAlone (expr: Expression) : bool =
    SourceSpan.isNone expr.Span
    || (match expr.Kind with
        | FunctionCall(name, _, _) -> name = DbgSyntax.builtIn || madeUp name
        | Pipe(_, name, _, _) -> name = DbgSyntax.builtIn
        | IdentifierExpr name -> madeUp name
        | WorkflowBindExpr _
        | WorkflowReturnExpr _ -> true
        | _ -> false)

/// Rewrites the shown values of the files in `files`, recording each call it makes at the type of its value.
type private Rewriter(files: Set<string>, types: Map<NodeId, Ty>) =
    let mutable types = types
    /// The functions entered, by their lambdas' spans.
    let mutable entered: Map<SourceSpan, Identifier option> = Map.empty

    member _.Types = types

    member _.Entered = entered |> Map.toList |> List.map (fun (span, definition) -> { Span = span; Definition = definition })

    /// `value`, shown at `span` when it is in one of the files and of a type worth showing.
    member _.Show (span: SourceSpan) (value: Expression) : Expression =
        match types |> Map.tryFind value.Id with
        | Some ty when files.Contains span.File && not (leftAlone value) && worthShowing ty ->
            let shown = Expression.at value.Span (FunctionCall(DbgSyntax.shown, Some span, [ value ]))
            types <- types |> Map.add shown.Id ty
            shown
        | _ -> value

    /// `body`, the body of the function `lambda`, entered first when the function is in one of the files. A body under
    /// the names of contexts is entered inside them.
    member this.Enter (lambda: Expression) (body: Expression) : Expression =
        match body.Kind, types |> Map.tryFind body.Id with
        | ContextNames(names, inner), _ -> { body with Kind = ContextNames(names, this.Enter lambda inner) }
        | _, Some ty when not (SourceSpan.isNone lambda.Span) && files.Contains lambda.Span.File ->
            let call = Expression.at body.Span (FunctionCall(DbgSyntax.entered, Some lambda.Span, [ body ]))
            types <- types |> Map.add call.Id ty
            entered <- entered |> Map.add lambda.Span None
            call
        | _ -> body

    /// Names the function `value` is, if it is one that is entered, by the `def` it is the value of.
    member _.Name (name: Identifier) (value: Expression) =
        if value.Kind.IsLambda && entered.ContainsKey value.Span then
            entered <- entered |> Map.add value.Span (Some name)

    member this.Statement (statement: Statement) : Statement =
        match statement.Kind with
        | DefStatement(isMutable, name, typeOpt, value) when not (madeUp name) ->
            this.Name name value
            { statement with Kind = DefStatement(isMutable, name, typeOpt, this.Show statement.Span value) }
        | ExprStatement value -> { statement with Kind = ExprStatement (this.Show value.Span value) }
        | _ -> statement

    /// `expr` with the values bound and given inside it shown, and the functions inside it entered.
    /// A script's statements are in a block the compiler made up (see `Scripts.asEntry`), so the walk goes into every
    /// expression, and `Show` keeps to the files.
    member this.Expression (expr: Expression) : Expression =
        let rec visit (current: Expression) : Expression =
            let current = SyntaxTree.mapChildren visit current
            { current with Kind = this.Kind current }
        visit expr

    /// A node's kind, its children rewritten already, with the values it binds and gives shown, and a function entered.
    member this.Kind (expr: Expression) : ExpressionKind =
        match expr.Kind with
        | Block statements -> Block (statements |> List.map this.Statement)
        | Lambda(parameters, body, takesUnit) ->
            let shown = if body.Kind.IsBlock || body.Kind.IsContextNames then body else this.Show body.Span body
            Lambda(parameters, this.Enter expr shown, takesUnit)
        | ContextNames(names, body) when not body.Kind.IsBlock -> ContextNames(names, this.Show body.Span body)
        | other -> other

    member this.Item (item: TopLevelItem) : TopLevelItem =
        match item.Kind with
        | ModuleBlock(name, items) -> { item with Kind = ModuleBlock(name, items |> List.map this.Item) }
        // A definition the compiler made up, such as a derived instance's, is written at the code that needed it; a
        // script's statements are the one made up of the program's own code.
        | Def (ValueDef(_, name, _, _)) when madeUp name && name <> Scripts.definitionName -> item
        | Def (ValueDef(isExport, name, typeOpt, value)) ->
            let rewritten = this.Expression value
            this.Name name value
            // At the value: a top-level item comes back from the type checker with no span of its own.
            { item with Kind = Def (ValueDef(isExport, name, typeOpt, this.Show value.Span rewritten)) }
        | Expr value -> { item with Kind = Expr (this.Show value.Span (this.Expression value)) }
        | _ -> item

/// `module'` with the values its code in `files` binds and gives shown, and its functions there entered, and `types`
/// with the type of each call that shows one or enters one. With no files, both as they are.
let wrap (files: Set<string>) (types: Map<NodeId, Ty>) (module': Module) : Module * Map<NodeId, Ty> =
    if files.IsEmpty then
        module', types
    else
        let rewriter = Rewriter(files, types)
        let rewritten = module' |> List.map rewriter.Item
        rewritten, rewriter.Types

/// The functions `wrap`, given the same, enters, in the order they are written in each file.
let functionsIn (files: Set<string>) (types: Map<NodeId, Ty>) (module': Module) : ShownFunction list =
    if files.IsEmpty then
        []
    else
        let rewriter = Rewriter(files, types)
        module' |> List.iter (rewriter.Item >> ignore)
        rewriter.Entered

/// `functions`, those `functionsIn` lists, with what `parsed`, the files they are in as they are written, says of them:
/// a top-level def's name as written, where the build names it by its module too (`todos.add`), and each top-level def
/// that is a function but isn't among them, which the build left out, as nothing calls it, and so never runs.
let withSource (parsed: Module list) (functions: ShownFunction list) : ShownFunction list =
    let rec defs (items: TopLevelItem list) =
        items
        |> List.collect (fun item ->
            match item.Kind with
            | ModuleBlock(_, inner) -> defs inner
            | Def (ValueDef(_, name, _, ({ Kind = Lambda _ } as value))) when not (SourceSpan.isNone value.Span) -> [ value.Span, name ]
            | _ -> [])
    let written = parsed |> List.collect defs |> Map.ofList
    let listed = functions |> List.map _.Span |> Set.ofList
    let unbuilt =
        written
        |> Map.toList
        |> List.filter (fun (span, _) -> not (listed.Contains span))
        |> List.map (fun (span, name) -> { Span = span; Definition = Some name })
    functions
    |> List.map (fun function' -> { function' with Definition = written |> Map.tryFind function'.Span |> Option.orElse function'.Definition })
    |> List.append unbuilt
    |> List.sortBy (fun function' -> function'.Span.File, function'.Span.Start)
