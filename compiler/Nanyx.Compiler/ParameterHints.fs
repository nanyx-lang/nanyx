/// The hints an editor shows before an argument of a direct call to say which parameter it is, `width:` in
/// `string.pad(s, 8, ' ')`, where the argument alone doesn't: one that is a literal, a tag without a payload or `()`.
/// The names are those the called def's lambda gives its parameters (see `TypedModule.ParameterNames`). Positions are
/// character offsets into the source as the parser saw it, as for `Hover`.
module NyxCompiler.ParameterHints

open Parser.Program

/// A parameter's name, shown before the argument written at `Argument`.
type ParameterHint = { Argument: SourceSpan; Name: string }

/// Whether `expr` says what it is only by its value: a literal, a tag without a payload, or `()`. A name says what it
/// is already.
let private isBare (expr: Expression) =
    match expr.Kind with
    | LiteralExpr _
    | UnitExpr
    | TagExpr(_, None) -> true
    | _ -> false

/// The positional arguments a call writes, in order: a call of several takes them as one tuple, and one that names some
/// takes them as one record, whose named fields come after.
let private positional (args: Expression list) =
    match SyntaxTree.flattenCallArgs args with
    | [ { Kind = RecordExpr fields } ] -> fields |> List.choose (function PositionalField arg -> Some arg | NamedField _ -> None)
    | args -> args

/// Whether a hint naming the parameter `name` tells the reader something: not a name the parser made up for a
/// shorthand lambda or a pattern, nor a single letter.
let private isTelling (name: Identifier) = name.Length > 1 && System.Char.IsLetter name.[0]

/// The hints of the compiled root module: before each bare argument of a call written with the name of a def, or a
/// pipe to one, the name the def gives that parameter. None for an operator, for a call of a def of one parameter, or
/// for a pipe's first argument, the value piped. Empty when the module did not type-check.
let at (result: CompileResult) : ParameterHint list =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let names = typed.ParameterNames.Value
        let parametersOf (call: Expression) =
            WrittenReferences.symbolOf typed call.Id
            |> Option.filter (fun symbol -> (symbol.Kind = TopLevelValue || symbol.Kind = LocalValue) && not (ReservedNames.isHidden symbol))
            |> Option.bind (fun symbol -> names |> Map.tryFind symbol.Id)
            |> Option.filter (fun parameters -> parameters.Length > 1)
        // The arguments after the first `first` parameters, which a pipe gives the value piped.
        let hints (call: Expression) (first: int) (args: Expression list) =
            match parametersOf call with
            | Some parameters ->
                positional args
                |> List.indexed
                |> List.choose (fun (index, arg) ->
                    match List.tryItem (first + index) parameters with
                    | Some name when isTelling name && isBare arg && not (SourceSpan.isNone arg.Span) -> Some { Argument = arg.Span; Name = name }
                    | _ -> None)
            | None -> []
        Hover.allExpressions syntax
        |> List.collect (fun expr ->
            match expr.Kind with
            | FunctionCall(_, Some _, args) -> hints expr 0 args
            | Pipe(_, _, Some _, args) -> hints expr 1 args
            | _ -> [])
    | _ -> []
