/// The names a module's defs give their parameters, recorded when the module is checked, as its doc comments are (see
/// `TypedModule.ParameterNames`): what an editor's hints name an argument by, since a function's type numbers its
/// positional parameters rather than naming them.
module internal NyxCompiler.ParameterNames

open Parser.Program

/// The names a lambda of `parameters` and `body` gives its parameters. `{ | ... }` makes its parameters up, as the ones
/// its body matches on, so each takes the name that its arms give the whole argument, `{ | [], _ -> [] | xs, count -> ... }`
/// giving `xs` and `count`. One the arms give no name, or different ones, has a made-up name.
let private ofLambda (parameters: Identifier list) (body: Expression) : Identifier list =
    match body.Kind with
    | Match(scrutinees, arms) when scrutinees |> List.forall (fun scrutinee -> scrutinee.Span = body.Span) ->
        parameters
        |> List.mapi (fun index parameter ->
            let given =
                arms
                |> List.choose (fun (patterns, _) ->
                    match List.tryItem index patterns |> Option.map _.Kind with
                    | Some(IdentifierPattern name) -> Some name
                    | _ -> None)
                |> List.distinct
            match given with
            | [ name ] -> name
            | _ -> $"<{parameter}>")
    | _ -> parameters

/// The names each def in `items` whose value is a lambda gives its parameters, `{ s, width -> ... }` giving `s` and
/// `width`, by the def's symbol among `symbols`: the value of its name declared first in its statement, since a def's
/// name comes before its value. Local defs are among them, and so are the defs of a `module name =` block. A parameter
/// the parser made up, for a shorthand lambda or a pattern, has a name that starts with `<`.
let ofModule (items: TopLevelItem list) (symbols: Map<SymbolId, Symbol>) : Map<SymbolId, Identifier list> =
    let byName =
        symbols
        |> Map.values
        |> Seq.filter (fun symbol -> symbol.Kind = TopLevelValue || symbol.Kind = LocalValue)
        |> Seq.groupBy _.Name
        |> Map.ofSeq
    let named (name: Identifier) (statement: SourceSpan) (value: Expression) =
        match value.Kind with
        | Lambda(parameters, body, _) ->
            byName
            |> Map.tryFind name
            |> Option.bind (Seq.filter (fun symbol -> SourceSpan.contains statement symbol.Declaration) >> Seq.sortBy _.Declaration.Start >> Seq.tryHead)
            |> Option.map (fun symbol -> symbol.Id, ofLambda (List.map fst parameters) body)
        | _ -> None
    let rec topLevel (items: TopLevelItem list) =
        items
        |> List.collect (fun item ->
            match item.Kind with
            | Def(ValueDef(_, name, _, value)) -> Option.toList (named name item.Span value)
            | ModuleBlock(_, inner) -> topLevel inner
            | _ -> [])
    let local =
        items
        |> List.collect SyntaxTree.ofItem
        |> List.collect SyntaxTree.expressionsWithin
        |> List.collect (fun expr ->
            match expr.Kind with
            | Block statements ->
                statements
                |> List.choose (fun statement ->
                    match statement.Kind with
                    | DefStatement(_, name, _, value) -> named name statement.Span value
                    | _ -> None)
            | _ -> [])
    topLevel items @ local |> Map.ofList
