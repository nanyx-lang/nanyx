namespace NyxCompiler

open System.Collections.Generic
open Parser.Program

/// String patterns (see the format patterns page): `"{name}: {age:d}"` in a pattern matches a string that its text and
/// holes could have written, and binds what each hole reads. Each distinct one a module writes is declared as a custom
/// pattern of its own, a top-level def the module doesn't export, which `CustomPatterns` then runs as it runs any other:
/// at the top of an arm, nested, in an `is` or in an `except`.
///
///   pattern string -> #Template__0(string, int) | _ = { __text ->
///     match __scanSplit(__text, ["", ": ", ""], [-1, -1])
///       | #some([__hole0, __hole1]) ->
///         match __scanHole(__text, __hole1, "d")
///           | #some(__value1) -> #Template__0(__hole0.text, __value1)
///           | #badScan(__bad) -> _
///       | #badScan(__bad) -> _
///       | _ -> crash(...)
///   }
///
/// The string pattern is then the pattern's tag, with what its holes bind as the payload: `#Template__0(name, age)`. A
/// hole with no spec and no type reads its text as it is; one with a type and no spec reads it through `FromString`; and
/// one with a spec through `Scan`, as the type written or, without one, the type its spec gives (see
/// `FormatSpecs.holeType`). Each hole runs to the first place the text after it is, or, when another hole is straight
/// after it, reads as many characters as its spec's width; the last runs to the text that ends the string.
///
/// A `scan` (see `ScanSyntax`) reads its text with the same code, giving a record of the holes' values by their
/// names, or the `BadScan` that the split or a hole's read gives.
module internal StringPatterns =
    /// A hole of a string pattern, as its pattern reads it: the type it reads, the call that reads its text, unless it
    /// is the text, and where both are reported.
    type private Hole =
        { Type: TypeExpr
          Read: (Expression -> Expression -> Expression) option
          Span: SourceSpan }

    /// The parts of a string pattern without the names its holes bind, which two string patterns that read the same
    /// strings the same way share, and so share the pattern declared for them.
    type private Shape =
        | ShapeText of string
        | ShapeHole of TypeExprKind option * string option

    let private shapeOf (parts: TemplatePart list) : Shape list =
        parts
        |> List.map (function
            | TemplateText text -> ShapeText text
            | TemplateHole(_, written, spec) -> ShapeHole(written |> Option.map _.Kind, spec |> Option.map fst))

    /// How the hole that binds `binder`, with the type `written` and the spec `spec` where they are written, reads its
    /// text from `whole`, the text it is in, and the hole as `__scanSplit` gives it.
    let private holeOf (binder: Pattern) (written: TypeExpr option) (spec: (string * SourceSpan) option) : Hole =
        match spec, written with
        | Some (spec, specSpan), _ ->
            let typeExpr = written |> Option.defaultWith (fun () -> FormatSpecs.holeType spec specSpan)
            let call whole hole = FunctionCall(StringPatternSyntax.hole, None, [ whole; hole; Expression.at specSpan (LiteralExpr(StringLit spec)) ])
            { Type = typeExpr
              Read = Some (fun whole hole -> Expression.at specSpan (call whole hole))
              Span = specSpan }
        | None, Some typeExpr ->
            let expected = Expression.at binder.Span (LiteralExpr(StringLit $"a value of `{SyntaxTree.typeText typeExpr}`"))
            { Type = typeExpr
              Read = Some (fun whole hole -> Expression.at binder.Span (FunctionCall(StringPatternSyntax.fromString, None, [ whole; hole; expected ])))
              Span = binder.Span }
        | None, None ->
            { Type = TypeExpr.at binder.Span (TypeName "string")
              Read = None
              Span = binder.Span }
    /// The error for a hole, binding `binder`, that another is straight after with nothing between them: where it ends
    /// can't be told without a width.
    let private holesTogether (binder: Pattern) =
        let named = match binder.Kind with IdentifierPattern name -> $"`{{{name}}}`" | _ -> "This hole"
        Diagnostics.at
            DiagnosticCodes.UnreadableStringPattern
            binder.Span
            $"{named} has another hole straight after it, so where it ends can't be told: put text between them, or give it a width, as `{{n:4d}}` has"

    /// The errors for the holes of `parts` that another is straight after, without a width to say where they end.
    let private errorsIn (parts: TemplatePart list) : Diagnostic list =
        parts
        |> List.pairwise
        |> List.choose (fun pair ->
            match pair with
            | TemplateHole(binder, _, spec), TemplateHole _ when (spec |> Option.bind (fst >> FormatSpecs.width)).IsNone -> Some (holesTogether binder)
            | _ -> None)

    /// The text of `parts` before its first hole, then after each, and the width each hole reads when another is
    /// straight after it, or -1.
    let private textsAndWidths (parts: TemplatePart list) : string list * int list =
        let rec go (parts: TemplatePart list) (pending: string) (texts: string list) (widths: int list) =
            match parts with
            | [] -> List.rev (pending :: texts), List.rev widths
            | TemplateText text :: rest -> go rest (pending + text) texts widths
            | TemplateHole(_, _, spec) :: rest ->
                let followedByHole = match rest with TemplateHole _ :: _ -> true | _ -> false
                let width = if followedByHole then spec |> Option.bind (fst >> FormatSpecs.width) |> Option.defaultValue -1 else -1
                go rest "" (pending :: texts) (width :: widths)
        go parts "" [] []

    /// The code that reads `whole`, a name, by the template whose parts are `parts`, all spanned at `span`: it splits the
    /// text, reads each hole that isn't its text, and gives `matched` of the holes' values, in order. Where the text
    /// doesn't split or a hole doesn't read, it gives `failed` of the `BadScan` that says why.
    let private reader (span: SourceSpan) (whole: Identifier) (holes: Hole list) (parts: TemplatePart list) (matched: Expression list -> Expression) (failed: Expression -> Expression) : Expression =
        let expr kind = Expression.at span kind
        let name kind index = $"__{kind}{index}"
        let texts, widths = textsAndWidths parts
        let holeAt index = expr (IdentifierExpr (name "hole" index))
        let values = holes |> List.mapi (fun index hole -> if hole.Read.IsSome then expr (IdentifierExpr (name "value" index)) else expr (MemberAccess(holeAt index, "text", None)))
        let bad = "__bad"
        let badArm (at: SourceSpan) = [ Pattern.at at (TagPattern("badScan", Some (Pattern.at at (IdentifierPattern bad)))) ], failed (expr (IdentifierExpr bad))
        // Each hole that is read, the last innermost.
        let reads =
            List.foldBack
                (fun (index, hole: Hole) inner ->
                    match hole.Read with
                    | None -> inner
                    | Some read ->
                        let value = Pattern.at hole.Span (TagPattern("some", Some (Pattern.at hole.Span (IdentifierPattern (name "value" index)))))
                        expr (Match([ read (expr (IdentifierExpr whole)) (holeAt index) ], [ [ value ], inner; badArm hole.Span ])))
                (List.indexed holes)
                (matched values)
        let split =
            expr (FunctionCall(StringPatternSyntax.split, None,
                [ expr (IdentifierExpr whole)
                  expr (ListExpr(texts |> List.map (fun text -> expr (LiteralExpr(StringLit text)))))
                  expr (ListExpr(widths |> List.map (fun width -> expr (LiteralExpr(IntLit(bigint width)))))) ]))
        let holeNames = holes |> List.mapi (fun index _ -> Pattern.at span (IdentifierPattern (name "hole" index)))
        // `__scanSplit` gives as many holes as the template has, so the last arm is never reached.
        let unreachable = expr (FunctionCall("crash", None, [ expr (LiteralExpr(StringLit "A template split into a count of holes it doesn't have")) ]))
        expr (Match([ split ],
            [ [ Pattern.at span (TagPattern("some", Some (Pattern.at span (ListPattern(holeNames, None))))) ], reads
              badArm span
              [ Pattern.at span WildcardPattern ], unreachable ]))

    /// The holes of the template whose parts are `parts`, as they are read.
    let private holesOf (parts: TemplatePart list) : Hole list =
        parts |> List.choose (function TemplateHole(binder, written, spec) -> Some (holeOf binder written spec) | TemplateText _ -> None)

    /// The def of the pattern declared for the string pattern `pattern`, whose parts are `parts`, under the tag `tag`.
    let private declaration (pattern: Pattern) (parts: TemplatePart list) (tag: Identifier) : TopLevelItem =
        let span = pattern.Span
        let expr kind = Expression.at span kind
        let holes = holesOf parts
        let payloadType =
            match holes with
            | [ single ] -> single.Type
            | several -> TypeExpr.at span (TypeTuple(several |> List.map _.Type))
        let signature =
            TypeExpr.at span (TypeFunc(TypeExpr.at span (TypeName "string"), TypeExpr.at span (TypeUnion [ TypeExpr.at span (TypeTag(tag, Some payloadType)); TypeExpr.at span TypeHole ])))
        let matched (values: Expression list) =
            match values with
            | [ single ] -> expr (TagExpr(tag, Some single))
            | several -> expr (TagExpr(tag, Some (expr (TupleExpr several))))
        let body = reader span "__text" holes parts matched (fun _ -> expr (IdentifierExpr PatternSyntax.noMatch))
        let shape: PatternSyntax.Shape = { Tags = [ tag ]; WithPayload = [ tag ]; TakesArguments = false; IsPartial = true; ReturnsBool = false }
        TopLevelItem.at span (Def(ValueDef(false, PatternSyntax.defName shape, Some signature, expr (Lambda([ "__text", None ], body, false)))))

    /// A `scan` of `subject` by the template whose parts are `parts`, at `span` (see `ScanSyntax`): `#some` of a record of
    /// the values of the holes that name one, by those names, or `#badScan` with why the text doesn't read.
    let private scanOf (span: SourceSpan) (subject: Expression) (parts: TemplatePart list) : ExpressionKind =
        let expr kind = Expression.at span kind
        let whole = "__scanned"
        let holes = holesOf parts
        let names = Pattern.templateBinders parts |> List.map (fun binder -> match binder.Kind with IdentifierPattern name -> Some name | _ -> None)
        let matched (values: Expression list) =
            let fields = List.zip names values |> List.choose (fun (name, value) -> name |> Option.map (fun name -> NamedField(name, value)))
            expr (TagExpr("some", Some (if fields.IsEmpty then expr UnitExpr else expr (RecordExpr fields))))
        let read = reader span whole holes parts matched (fun bad -> expr (TagExpr("badScan", Some bad)))
        // What it gives, written, so that each hole reads the type it says.
        let typed kind = TypeExpr.at span kind
        let fields = List.zip names holes |> List.choose (fun (name, hole) -> name |> Option.map (fun name -> TypeField(name, false, Some hole.Type, None)))
        let record = if fields.IsEmpty then typed TypeUnit else typed (TypeRecord fields)
        let result = typed (TypeUnion [ typed (TypeTag("some", Some record)); typed (TypeTag("badScan", Some (typed (TypeName "BadScan")))) ])
        let given = "__scanResult"
        Block
            [ Statement.at subject.Span (DefStatement(false, whole, None, subject))
              Statement.at span (DefStatement(false, given, Some result, read))
              Statement.at span (ExprStatement(expr (IdentifierExpr given))) ]
    /// `items` with each string pattern written in a match's or an `except`'s arms the tag of the pattern declared for
    /// it, those declarations after them, and the errors for the string patterns whose holes can't be told apart.
    let rewrite (items: Module) : Module * Diagnostic list =
        let tags = Dictionary<Shape list, Identifier>(HashIdentity.Structural)
        let declarations = ResizeArray<TopLevelItem>()
        let errors = ResizeArray<Diagnostic>()
        let rec inPattern (pattern: Pattern) : Pattern =
            match pattern.Kind with
            | StringTemplatePattern parts ->
                let shape = shapeOf parts
                let tag =
                    match tags.TryGetValue shape with
                    | true, tag -> tag
                    | false, _ ->
                        let tag = StringPatternSyntax.tag tags.Count
                        tags[shape] <- tag
                        errors.AddRange(errorsIn parts)
                        declarations.Add(declaration pattern parts tag)
                        tag
                let binders = Pattern.templateBinders parts
                let payload =
                    match binders with
                    | [ single ] -> single
                    | several -> Pattern.at pattern.Span (TuplePattern(several, false))
                { pattern with Kind = TagPattern(tag, Some payload) }
            | _ -> Pattern.mapChildren inPattern pattern
        let inArms (arms: MatchArm list) = arms |> List.map (fun (patterns, body) -> List.map inPattern patterns, body)
        let inValue =
            ExpressionRewrites.mapExpressionKinds (fun current kind ->
                match kind with
                | ScanSyntax.Call(subject, _, parts) ->
                    errors.AddRange(errorsIn parts)
                    // A `scan` gives a record of its holes by name, so a hole that names one already named is an error.
                    let repeated, parts = RepeatedBinders.ofScan parts
                    errors.AddRange repeated
                    scanOf current.Span subject parts
                | Match(scrutinees, arms) -> Match(scrutinees, inArms arms)
                | Except(value, arms) -> Except(value, inArms arms)
                | other -> other)
        let rec inItem (item: TopLevelItem) =
            match item.Kind with
            | Def(ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def(ValueDef(isExport, name, typeOpt, inValue value)) }
            | Expr value -> { item with Kind = Expr(inValue value) }
            | ModuleBlock(name, blockItems) -> { item with Kind = ModuleBlock(name, List.map inItem blockItems) }
            | Def(TypeDef _)
            | ModuleDecl _
            | Import _
            | ReExport _
            | Attribute _
            | DimensionDecl _
            | UnitDecl _ -> item
        let rewritten = List.map inItem items
        rewritten @ List.ofSeq declarations, List.ofSeq errors
