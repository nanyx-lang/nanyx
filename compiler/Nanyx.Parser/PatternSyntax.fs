namespace Parser.Program

open System

/// `def (x, y) = value` or `def Money(pence) = m` (see the parser's `Destructuring`): the whole value is bound to a
/// temporary named from where the def is written, as `__tuple_3_1`, and each name the pattern binds to its part of it.
module DestructuringSyntax =
    let private tempName = System.Text.RegularExpressions.Regex(@"^__tuple_\d+_\d+$")

    /// The temporary of a destructuring def written at `line` and `column`.
    let temp (line: int64) (column: int64) = $"__tuple_{line}_{column}"

    /// Whether `name` is the temporary of a destructuring def.
    let isTemp (name: Identifier) = tempName.IsMatch name

/// `pattern int -> #Even | #Odd = { n -> ... }` (see the custom patterns page): a top-level def of the pattern's
/// function, typed as written, under a name made up from what its type says, which no code can write. `export pattern`
/// is an exported def. A pattern is identified by its tags, which are capitalised: a capitalised tag is always a
/// pattern's. A `_` among the tags makes the pattern partial, and `_` as an expression in its body is "no match".
module PatternSyntax =
    let keyword = "pattern"
    let private prefix = "__pattern_"

    /// `_`, written in a pattern's body: the input doesn't match.
    let noMatch = "_"

    /// The tag a partial pattern's function returns for `_`, which no code can write. A partial pattern with one tag and
    /// no payload returns a `bool` instead: `true` for its tag, `false` for `_`.
    let noMatchTag = "__noMatch"

    /// Whether `tag` is a pattern's: it is capitalised.
    let isPatternTag (tag: Identifier) = tag <> "" && Char.IsUpper tag[0]

    /// What a pattern's def name says of it, which is what a match that uses it needs to know: the tags it returns,
    /// those of them that carry a payload, whether it takes arguments, whether it is partial, and whether its function
    /// returns a `bool`, as a partial pattern with one tag and no payload does.
    type Shape =
        { Tags: Identifier list
          WithPayload: Identifier list
          TakesArguments: bool
          IsPartial: bool
          ReturnsBool: bool }

    let private flags = [ 'A', (fun shape -> shape.TakesArguments); 'P', (fun shape -> shape.IsPartial); 'B', (fun shape -> shape.ReturnsBool) ]

    /// What follows a tag that carries a payload in a pattern's def name. A tag is read by its length, and the next
    /// starts with a digit, so this can't be taken for either.
    let private payloadMark = 'p'

    /// The def name of the pattern of shape `shape`: its flags, then each tag after its length, so that the tags can be
    /// read back whatever they are made of, with `p` after each that carries a payload. `#Even | #Odd` is
    /// `__pattern__4Even3Odd`, `#Zero | _` is `__pattern_PB_4Zero`, and `#Hsl(float, float, float)` is
    /// `__pattern__3Hslp`.
    let defName (shape: Shape) =
        let written = flags |> List.filter (fun (_, isSet) -> isSet shape) |> List.map (fst >> string) |> String.concat ""
        let tag (name: Identifier) =
            let mark = if List.contains name shape.WithPayload then string payloadMark else ""
            $"{name.Length}{name}{mark}"
        prefix + written + "_" + (shape.Tags |> List.map tag |> String.concat "")

    /// The shape of the pattern whose def is named `name`, the last part of a qualified name, if it is a pattern's.
    let shapeOf (name: Identifier) : Shape option =
        let local = name.Substring(name.LastIndexOf '.' + 1)
        let separator = if local.StartsWith prefix then local.IndexOf('_', prefix.Length) else -1
        if separator < 0 then
            None
        else
            let written = local.Substring(prefix.Length, separator - prefix.Length)
            // Each tag, and whether it carries a payload.
            let rec read (at: int) (tags: (Identifier * bool) list) =
                if at = local.Length then
                    Some (List.rev tags)
                else
                    let digits = Seq.length (Seq.takeWhile Char.IsDigit (local.Substring at))
                    if digits = 0 then
                        None
                    else
                        let length = int (local.Substring(at, digits))
                        let start = at + digits
                        if start + length > local.Length then
                            None
                        else
                            let after = start + length
                            let hasPayload = after < local.Length && local[after] = payloadMark
                            read (if hasPayload then after + 1 else after) ((local.Substring(start, length), hasPayload) :: tags)
            read (separator + 1) []
            |> Option.filter (fun tags -> not tags.IsEmpty)
            |> Option.map (fun tags ->
                { Tags = tags |> List.map fst
                  WithPayload = tags |> List.filter snd |> List.map fst
                  TakesArguments = written.Contains 'A'
                  IsPartial = written.Contains 'P'
                  ReturnsBool = written.Contains 'B' })

    /// What a pattern's type says: the arguments it takes, if it takes any; its input; the tags it returns, each with
    /// its payload's type; and whether it is partial, written with `_` among its tags.
    type Signature =
        { Arguments: TypeExpr option
          Input: TypeExpr
          Results: (Identifier * TypeExpr option) list
          IsPartial: bool }

    /// The shape of a pattern with the signature `signature`.
    let shape (signature: Signature) : Shape =
        { Tags = signature.Results |> List.map fst
          WithPayload = signature.Results |> List.filter (snd >> Option.isSome) |> List.map fst
          TakesArguments = signature.Arguments.IsSome
          IsPartial = signature.IsPartial
          ReturnsBool = signature.IsPartial && (match signature.Results with [ _, None ] -> true | _ -> false) }

    /// The tags `results` writes, and whether they include `_`, if it is only tags and `_`.
    let private resultsOf (results: TypeExpr) =
        let items = match results.Kind with TypeUnion items -> items | _ -> [ results ]
        let tags = items |> List.choose (function { Kind = TypeTag(name, payload) } -> Some (name, payload) | _ -> None)
        let holes = items |> List.filter (function { Kind = TypeHole } -> true | _ -> false)
        if tags.IsEmpty || tags.Length + holes.Length <> items.Length || holes.Length > 1 then None
        else Some (tags, not holes.IsEmpty)

    /// What a pattern's type, `input -> tags` or `arguments -> input -> tags`, says.
    let (|Signature|_|) (typeExpr: TypeExpr) : Signature option =
        match typeExpr.Kind with
        | TypeFunc(arguments, { Kind = TypeFunc(input, results) }) when (resultsOf results).IsSome ->
            let tags, isPartial = (resultsOf results).Value
            Some { Arguments = Some arguments; Input = input; Results = tags; IsPartial = isPartial }
        | TypeFunc(input, results) ->
            resultsOf results
            |> Option.map (fun (tags, isPartial) -> { Arguments = None; Input = input; Results = tags; IsPartial = isPartial })
        | _ -> None

    /// A match that uses patterns is a block that binds each value the patterns run on that is not already a name, and
    /// what each pattern returns for it, then matches on those results as more values (see `NyxCompiler.CustomPatterns`).
    /// These are the names of those, made up from the match's node and the value's, or the result's, position.
    let subjectName (matchId: NodeId) (position: int) = $"__patternSubject_{matchId}_{position}"

    let private resultPrefix = "__patternResult_"
    let resultName (matchId: NodeId) (column: int) = $"{resultPrefix}{matchId}_{column}"

    /// The value a pattern's tag inside another pattern runs on, bound in its arm, made up from the inner pattern's node.
    let nestedName (patternId: NodeId) = $"__patternNested_{patternId}"

    /// Whether `name` is what a pattern returns, bound for a match (see `resultName`).
    let isResultName (name: Identifier) = name.StartsWith resultPrefix

    /// The pattern a def declares, at the top level or in a module block, as the parser writes it: its signature and its
    /// body. A function's block declares one as a def statement of the same name.
    let (|Declaration|_|) (definition: Definition) =
        match definition with
        | ValueDef(_, name, Some (Signature signature), body) when (shapeOf name).IsSome -> Some (signature, body)
        | _ -> None

/// A string pattern, `"{name}: {age:d}"` (see `StringTemplatePattern`), is a custom pattern the compiler declares for
/// it, which runs these prelude functions (see `NyxCompiler.StringPatterns`).
module StringPatternSyntax =
    /// Splits the string at the template's text, giving each hole's text and where it starts.
    let split = "__scanSplit"

    /// Reads a hole's text by its spec, through `Scan`, or says why not.
    let hole = "__scanHole"

    /// Reads the text of a hole with a type and no spec, through `FromString`, or says why not.
    let fromString = "__scanFromString"

    /// The tag of the pattern made for the `index`th distinct string pattern of a module, which no code can write
    /// without its `__`.
    let tag (index: int) = $"Template__{index}"

    /// `__scanHole(whole, hole, "spec")`: the hole a hole of a template read, and its spec, with the spec's span.
    let (|HoleCall|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ _; read; { Kind = LiteralExpr (StringLit spec); Span = span } ]) when name = hole -> Some (read, spec, span)
        | _ -> None

/// `scan(text, "{name}: {age:d}")`, or `text \scan("{name}: {age:d}")`: `text` read by a template, given back as a record
/// of the holes it names, or `#badScan` (see the string patterns page). It is a call of `scan` only where its template
/// is a string with holes and nothing else follows it, so `xs \scan(0) { + }` is `list.scan`'s. The parser reads the
/// template as a string pattern, and writes the call as a match of `text` against it, with `__scan` as the arm's body,
/// which `NyxCompiler.StringPatterns` rewrites.
module ScanSyntax =
    let name = "scan"

    let builtIn = "__scan"

    /// The call, spanning `span`, that reads `subject` by `template`.
    let at (span: SourceSpan) (subject: Expression) (template: Pattern) : Expression =
        Expression.at span (Match([ subject ], [ [ template ], Expression.at span (IdentifierExpr builtIn) ]))

    /// A call of `scan` (see `at`): the text it reads, its template, and the template's parts.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | Match([ subject ], [ [ { Kind = StringTemplatePattern parts } as template ], { Kind = IdentifierExpr body } ]) when body = builtIn ->
            Some (subject, template, parts)
        | _ -> None
