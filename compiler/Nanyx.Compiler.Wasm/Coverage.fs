/// What `nanyx test --coverage` records (`WasmOptions.CoverageIn`): each place in the program's own files that a test
/// may run, a coverage point, numbered from 0, and, as a test runs, each it ran. A point is each statement of a block, but
/// a local function's `def`, whose body has points of its own; each arm of a `match` and each branch of an `if`; and each
/// function's body, a lambda's, a top-level def's or a local one's. A point is where it is written, its node's span.
///
/// `wrap` puts a call of `CoverageSyntax.covered` at each: a statement of its own before a block's statement, before the
/// attribute lines it has, and around an arm's, a branch's or a body's expression when that isn't a block, whose
/// statements have points. The lowering makes each a probe of the kind `Covered` (see `CoreIrProbes.covered`), which
/// `CoverageMarks` writes as a store of 1 to the point's byte in the module's coverage block. Only the program's own
/// files have points: a library's code, and what the compiler made up, with no file or a name that starts `__`, are left
/// as they are, as `ShownValues` leaves them.
module Transpiler.Wasm.Coverage

open Parser.Program
open NyxCompiler

/// The type of the call a point that is a statement of its own is.
let private unitType = TyPrimitive "unit"

/// Whether `name` is one the compiler made up, which code can't write: its own name, after the module a test build
/// names it by, `__test0.add`, starts `__`.
let private madeUp (name: Identifier) : bool = MadeUpNames.isMadeUp (name.Substring(name.LastIndexOf '.' + 1))

/// Numbers the points of the files in `files`, in the order the walk meets them, and makes each a call (see `wrap`),
/// recording the type of each call it makes. One that is `listing` only lists them, in code that may not be typed.
type private Rewriter(files: Set<string>, types: Map<NodeId, Ty>, listing: bool) =
    let mutable types = types
    let points = ResizeArray<SourceSpan>()
    let numbers = System.Collections.Generic.Dictionary<SourceSpan, int>()

    member _.Types = types
    member _.Points = List.ofSeq points

    /// Whether `span` is one of the files', where a point may be.
    member _.Covers(span: SourceSpan) = not (SourceSpan.isNone span) && files.Contains span.File

    /// The number of the point at `span`, as a literal: a new one, or the one it has already where the code has one node in
    /// two places, as an `assert` has a value it shows in its condition and among its values, evaluated once.
    member private _.Next(span: SourceSpan) =
        let number =
            match numbers.TryGetValue span with
            | true, number -> number
            | _ ->
                points.Add span
                numbers.[span] <- points.Count - 1
                points.Count - 1
        Expression.synthetic (LiteralExpr (IntLit (bigint number)))

    /// A statement of its own, a point at `span`.
    member this.Statement(span: SourceSpan) : Statement =
        let call = Expression.at span (FunctionCall(CoverageSyntax.covered, Some span, [ this.Next span ]))
        types <- types |> Map.add call.Id unitType
        Statement.at span (ExprStatement call)

    /// `body`, the body of a function, an arm or a branch, as a point when it is in one of the files and isn't a block,
    /// whose statements are points. A body under the names of contexts is a point inside them.
    member this.Around(body: Expression) : Expression =
        match body.Kind, types |> Map.tryFind body.Id with
        | ContextNames(names, inner), _ -> { body with Kind = ContextNames(names, this.Around inner) }
        | Block _, _ -> body
        | _, typed when this.Covers body.Span && (listing || typed.IsSome) ->
            let call = Expression.at body.Span (FunctionCall(CoverageSyntax.covered, Some body.Span, [ this.Next body.Span; body ]))
            typed |> Option.iter (fun ty -> types <- types |> Map.add call.Id ty)
            call
        | _ -> body

    /// A block's statements with a point before each that runs, before the attribute lines it has, since an attribute
    /// applies to the statement after it. A local function's `def` has none: its body has points, and the lowering
    /// reads functions written one after another together. Nor has a block the compiler made up.
    member this.Statements(statements: Statement list) : Statement list =
        let runs (statement: Statement) =
            this.Covers statement.Span
            && (match statement.Kind with
                | DefStatement(_, name, _, value) -> not (madeUp name) && not value.Kind.IsLambda
                | ExprStatement value -> not (value.Kind.IsWorkflowBindExpr || value.Kind.IsWorkflowReturnExpr)
                | UseStatement _ -> true
                | _ -> false)
        // A block the compiler made up, around a def of a made-up name, as an annotated result is (see
        // `LambdaResultSyntax`), has a shape the lowering reads, and is left as it is.
        let madeUpBlock =
            statements |> List.exists (function { Kind = DefStatement(_, name, _, _) } -> madeUp name | _ -> false)
        let rec go (attributes: Statement list) (remaining: Statement list) =
            match remaining with
            | [] -> List.rev attributes
            | ({ Kind = AttributeStatement _ } as attribute) :: rest -> go (attribute :: attributes) rest
            | statement :: rest ->
                let point = if runs statement then [ this.Statement statement.Span ] else []
                point @ List.rev attributes @ statement :: go [] rest
        if madeUpBlock then statements else go [] statements

    /// `expr` with its points made calls, from the inside out.
    member this.Expression(expr: Expression) : Expression =
        let rec visit (current: Expression) : Expression =
            let current = SyntaxTree.mapChildren visit current
            { current with Kind = this.Kind current }
        visit expr

    /// A node's kind, its children rewritten already, with its points made calls.
    member this.Kind(expr: Expression) : ExpressionKind =
        match expr.Kind with
        | Block statements -> Block (this.Statements statements)
        | Lambda(parameters, body, takesUnit) -> Lambda(parameters, this.Around body, takesUnit)
        | Match(scrutinees, arms) -> Match(scrutinees, arms |> List.map (fun (patterns, body) -> patterns, this.Around body))
        | IfExpr(condition, ifTrue, ifFalse) -> IfExpr(condition, this.Around ifTrue, this.Around ifFalse)
        | other -> other

    member this.Item(item: TopLevelItem) : TopLevelItem =
        match item.Kind with
        | ModuleBlock(name, items) -> { item with Kind = ModuleBlock(name, items |> List.map this.Item) }
        // A definition the compiler made up, a derived instance's, is written at the code that needed it; a script's
        // statements, `__script`, aren't run by its tests.
        | Def (ValueDef(_, name, _, _)) when madeUp name -> item
        | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, typeOpt, this.Expression value)) }
        | _ -> item

/// `module'` with a call at each point of its code in `files` (see the module's comment), and `types` with the type of
/// each call. With no files, both as they are.
let wrap (files: Set<string>) (types: Map<NodeId, Ty>) (module': Module) : Module * Map<NodeId, Ty> =
    if files.IsEmpty then
        module', types
    else
        let rewriter = Rewriter(files, types, false)
        let rewritten = module' |> List.map rewriter.Item
        rewritten, rewriter.Types

/// Where each point `wrap`, given the same, makes is written, by its number.
let pointsIn (files: Set<string>) (types: Map<NodeId, Ty>) (module': Module) : SourceSpan list =
    if files.IsEmpty then
        []
    else
        let rewriter = Rewriter(files, types, false)
        module' |> List.iter (rewriter.Item >> ignore)
        rewriter.Points

/// The spans of the top-level defs of `module'` whose values are functions.
let rec private functionDefs (module': Module) : (SourceSpan * TopLevelItem) list =
    module'
    |> List.collect (fun item ->
        match item.Kind with
        | ModuleBlock(_, inner) -> functionDefs inner
        | Def (ValueDef(_, _, _, ({ Kind = Lambda _ } as value))) when not (SourceSpan.isNone value.Span) -> [ value.Span, item ]
        | _ -> [])

/// `points`, those `pointsIn` gives of a build of the files in `files`, then the points of each top-level function of
/// `parsed`, the files as they are written, that the build left out, as nothing calls it: it never runs, so its points
/// are never run, though they are there to run. Each is numbered after the build's.
let withSource (files: Set<string>) (built: Module) (parsed: Module list) (points: SourceSpan list) : SourceSpan list =
    let builtDefs = functionDefs built |> List.map fst |> Set.ofList
    let unbuilt =
        parsed
        |> List.collect functionDefs
        |> List.filter (fun (span, _) -> files.Contains span.File && not (builtDefs.Contains span))
        |> List.map snd
    let rewriter = Rewriter(files, Map.empty, true)
    unbuilt |> List.iter (rewriter.Item >> ignore)
    points @ rewriter.Points
