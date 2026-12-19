/// Printing patterns: a match arm's, a lambda parameter's, a destructuring def's.
module internal Nanyx.Formatter.PatternPrinter

open Parser.Program
open Nanyx.Formatter.SourceText

/// Prints patterns. A literal is printed by `literal`, the expressions in a pattern (a range's ends, a guard's
/// predicate) by `expression`, and the type a string pattern's hole reads by `typeExpr`.
type PatternPrinter(source: string, sourceText: SourceText, literal: SourceSpan -> Literal -> Doc, expression: Expression -> Doc, typeExpr: TypeExpr -> Doc) =
    let text = Doc.text
    let cat = Doc.concat
    let commaJoin docs = Doc.join (text ", ") docs

    /// Where the text after a string pattern's hole starts, the hole ending at `last`: past the `}`, and the `)` of a
    /// hole with a type before it, that close it.
    let afterHole (last: SourceSpan) (closers: char list) =
        let mutable at = Some last.End
        for closer in closers do
            at <-
                at
                |> Option.bind (fun i ->
                    let mutable i = i
                    while sourceText.Valid last && i < source.Length && System.Char.IsWhiteSpace source[i] do
                        i <- i + 1
                    if sourceText.Valid last && i < source.Length && source[i] = closer then Some (i + 1) else None)
        at

    /// A string pattern's parts, each run of text as it is written and each hole as `{name}`, `{_}` or `{(name: T)}`,
    /// with its spec as it is written.
    let template (p: Pattern) (parts: TemplatePart list) =
        let part start each =
            match each with
            | TemplateText s -> sourceText.WrittenStringText start s, None
            | TemplateHole(binder, written, spec) ->
                let bound = match binder.Kind with IdentifierPattern n -> text (Names.written n) | _ -> text "_"
                let hole, last, closers =
                    match written with
                    | Some t -> cat [ text "("; bound; text ": "; typeExpr t; text ")" ], t.Span, [ ')'; '}' ]
                    | None -> bound, binder.Span, [ '}' ]
                match spec with
                | Some (spec, span) -> cat [ text "{"; hole; text (":" + spec); text "}" ], afterHole span [ '}' ]
                | None -> cat [ text "{"; hole; text "}" ], afterHole last closers
        let opening = if sourceText.Valid p.Span && p.Span.Start < source.Length && source[p.Span.Start] = '"' then Some (p.Span.Start + 1) else None
        cat [ text "\""; cat (List.mapFold part opening parts |> fst); text "\"" ]

    /// Whether the field `n` of a record member pattern, matched by `p`, is written by its name alone, `x` in
    /// `(x, y = b)`: `p` binds the name, and no `=` is written before it.
    let punned (n: Identifier) (p: Pattern) =
        match p.Kind with
        | IdentifierPattern bound when bound = n && sourceText.Valid p.Span ->
            let mutable before = p.Span.Start - 1
            while before >= 0 && System.Char.IsWhiteSpace source[before] do
                before <- before - 1
            before < 0 || source[before] <> '='
        | _ -> false

    /// A tuple pattern's elements, and `...` after them where it leaves the other fields out.
    let rec tupleItems (ps: Pattern list) (hasRest: bool) : Doc =
        commaJoin (List.map pattern ps @ (if hasRest then [ text "..." ] else []))

    and pattern (p: Pattern) : Doc =
        match p.Kind with
        | LiteralPattern l -> literal p.Span l
        | IdentifierPattern n -> text (Names.written n)
        | WildcardPattern -> text "_"
        | UnitPattern -> text "()"
        | ElsePattern -> text "else"
        | TuplePattern(ps, hasRest) -> cat [ text "("; tupleItems ps hasRest; text ")" ]
        // Brackets that leave fields out, or name them, are the constructor's: `Email(local, ...)`, `Email(address = a)`.
        | RecordPattern(n, [ Kind (TuplePattern(ps, true)) ]) -> cat [ text n; text "("; tupleItems ps true; text ")" ]
        | RecordPattern(n, [ Kind (RecordMemberPattern _) as fields ]) -> cat [ text n; pattern fields ]
        | RecordPattern(n, ps) -> cat [ text n; text "("; commaJoin (List.map pattern ps); text ")" ]
        | RecordMemberPattern(fields, hasRest) ->
            let restDoc = if hasRest then [ text "..." ] else []
            let field (n, p: Pattern) = if punned n p then text (Names.written n) else cat [ text (Names.written n); text " = "; pattern p ]
            cat [ text "("; commaJoin ((fields |> List.map field) @ restDoc); text ")" ]
        | ListPattern(ps, rest) ->
            let restDoc =
                match rest with
                | Some (Kind WildcardPattern) -> [ text "..." ]
                | Some r -> [ cat [ text "..."; pattern r ] ]
                | None -> []
            cat [ text "["; commaJoin (List.map pattern ps @ restDoc); text "]" ]
        | ListSplatMiddle(before, after) ->
            cat [ text "["; commaJoin (List.map pattern before @ [ text "..." ] @ List.map pattern after); text "]" ]
        | RangePattern(a, b, includesEnd) -> cat [ expression a; text (if includesEnd then ".." else "..<"); expression b ]
        // The bare `> 5` is kept bare: it is the shorthand lambda `{ > 5 }` without its braces.
        | GuardPattern(Kind (Lambda([ (only, None) ], body, _))) when
            only = implicitArgument && sourceText.Valid p.Span && p.Span.Start < source.Length && source[p.Span.Start] <> '{' ->
            expression body
        | GuardPattern predicate -> expression predicate
        | AndPattern parts -> parts |> List.map pattern |> List.reduce (fun left right -> cat [ left; text " & "; right ])
        | StringTemplatePattern parts -> template p parts
        | TagPattern(n, None) -> text ("#" + n)
        | TagPattern(n, Some (Kind UnitPattern)) when n = OkSyntax.tag -> text OkSyntax.keyword
        | TagPattern(n, Some (Kind UnitPattern)) -> text $"#{n}()"
        | TagPattern(n, Some payload) ->
            let afterName = p.Span.Start + 1 + n.Length
            if sourceText.Valid p.Span && afterName < source.Length && source[afterName] <> '(' then
                match payload.Kind with
                // `#n (a & b)`: without its brackets, the and-pattern would take in the tag.
                | AndPattern _ -> cat [ text $"#{n} ("; pattern payload; text ")" ]
                | _ -> cat [ text $"#{n} "; pattern payload ]
            else
                match payload.Kind with
                | TuplePattern(ps, hasRest) -> cat [ text $"#{n}("; tupleItems ps hasRest; text ")" ]
                // A record payload's brackets are the tag's: `#some(count = 0, ...)`.
                | RecordMemberPattern _ -> cat [ text $"#{n}"; pattern payload ]
                | _ -> cat [ text $"#{n}("; pattern payload; text ")" ]
        | ArgumentTagPattern(n, args, payload) ->
            let argDocs =
                match args.Kind with
                | TupleExpr items -> List.map expression items
                | _ -> [ expression args ]
            let payloadDoc =
                match payload with
                | None -> []
                | Some (Kind UnitPattern) -> [ text "()" ]
                | Some (Kind (TuplePattern(ps, hasRest))) -> [ text "("; tupleItems ps hasRest; text ")" ]
                | Some (Kind (RecordMemberPattern _) as record) -> [ pattern record ]
                | Some single -> [ text "("; pattern single; text ")" ]
            cat ([ text $"#{n}("; commaJoin argDocs; text ")" ] @ payloadDoc)

    member _.Pattern(p: Pattern) : Doc = pattern p
