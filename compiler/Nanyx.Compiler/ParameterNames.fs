/// The names a module's defs give their parameters, recorded when the module is checked, as its doc comments are (see
/// `TypedModule.ParameterNames`): what an editor's hints name an argument by, since a function's type numbers its
/// positional parameters rather than naming them.
module internal NyxCompiler.ParameterNames

open Parser.Program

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
        | Lambda(parameters, _, _) ->
            byName
            |> Map.tryFind name
            |> Option.bind (Seq.filter (fun symbol -> SourceSpan.contains statement symbol.Declaration) >> Seq.sortBy _.Declaration.Start >> Seq.tryHead)
            |> Option.map (fun symbol -> symbol.Id, parameters |> List.map fst)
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
