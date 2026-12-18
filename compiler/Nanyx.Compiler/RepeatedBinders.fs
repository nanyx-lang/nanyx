namespace NyxCompiler

open Parser.Program

/// The error for a name that one pattern binds twice, as `(a, a)` or `"{a}-{a}"` does (#3509). Each binding would match
/// anything, and the second would hide the first, so `(a, a)` would not match a pair of equal values, as it does in
/// languages that compare the two. The parts of an and-pattern, `p & q`, that bind the same name are reported as the
/// and-pattern's own error (see `InferMatch`), so here an and-pattern binds each of its names once.
module internal RepeatedBinders =
    /// The names `pattern` binds, each with where it is bound, in the order written.
    let rec private binders (pattern: Pattern) : (Identifier * SourceSpan) list =
        match pattern.Kind with
        | IdentifierPattern name -> [ name, pattern.Span ]
        | AndPattern parts -> parts |> List.collect binders |> List.distinctBy fst
        | _ -> Pattern.children pattern |> List.collect binders

    /// The error for each name bound a second time by `bound`, the names a pattern binds with where, at the second
    /// binding, with the first as a related location, saying `why` it is one.
    let private repeatedIn (why: Identifier -> string) (bound: (Identifier * SourceSpan) list) : Diagnostic list =
        bound
        |> List.groupBy fst
        |> List.collect (fun (name, bindings) ->
            match bindings with
            | (_, first) :: repeated ->
                repeated
                |> List.map (fun (_, again) ->
                    Diagnostics.at DiagnosticCodes.NameBoundTwiceInPattern again (why name)
                    |> Diagnostics.withRelated first $"'{name}' is first bound here"
                    |> Diagnostics.about name)
            | [] -> [])
        |> List.sortBy (fun diagnostic -> diagnostic.Span |> Option.map _.Start)

    /// The errors for the names each arm of `arms` binds twice, across its patterns.
    let ofArms (arms: MatchArm list) : Diagnostic list =
        let why name =
            $"This pattern binds '{name}' already, and a name binds one value: give this one another name, and compare the two in the arm if they must be equal"
        arms |> List.collect (fun (patterns, _) -> patterns |> List.collect binders |> repeatedIn why)

    /// The errors for the holes of a `scan`'s template, whose parts are `parts`, that name one already named, and the
    /// parts with each such hole given a made-up name of its own, so that the record the `scan` gives has a field for
    /// each hole and nothing else is reported of it.
    let ofScan (parts: TemplatePart list) : Diagnostic list * TemplatePart list =
        let why name = $"This template has a hole named '{name}' already, and `scan` gives a record of its holes by name: give this one another name"
        let errors = Pattern.templateBinders parts |> List.collect binders |> repeatedIn why
        if errors.IsEmpty then [], parts
        else
            let mutable seen = Set.empty
            let renamed =
                parts
                |> List.mapi (fun index part ->
                    match part with
                    | TemplateHole({ Kind = IdentifierPattern name } as binder, written, spec) ->
                        if seen.Contains name then TemplateHole({ binder with Kind = IdentifierPattern $"__repeated{index}_{name}" }, written, spec)
                        else
                            seen <- seen.Add name
                            part
                    | _ -> part)
            errors, renamed
