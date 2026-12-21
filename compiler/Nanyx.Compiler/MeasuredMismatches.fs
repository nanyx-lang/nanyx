/// A plain number given where a measured value is expected, or a measured value where a plain number is, as in
/// `Priced(cost = p.price * line.qty)` where `cost` is a `GBP` (#3743). The error is reported at the expression that has
/// the number, says what was expected of it there, and how to make one the other: multiply a number by one of the
/// dimension's units, or divide a measured value by one, with a fix that does it.
module internal NyxCompiler.MeasuredMismatches

open Parser.Program
open NyxCompiler.InferState

/// Each expression in `module'`.
let private expressionsOf (module': Module) =
    module' |> List.collect SyntaxTree.ofItem |> List.collect SyntaxTree.expressionsWithin

/// The expression the mismatch at `span`, along `path` from there, is of, with what a message calls the place it is
/// given: `'cost' of 'Priced'` for a field of a record given to `Priced`, `'f'` for an argument of `f`.
let private placeOf (expressions: Expression list) (span: SourceSpan) (path: MismatchStep list) : (Expression * string option * bool) option =
    let within (inner: SourceSpan) = inner.File = span.File && span.Start <= inner.Start && inner.End <= span.End
    let callee (argument: Expression) =
        expressions
        |> List.tryPick (fun expr ->
            match expr.Kind with
            | FunctionCall(name, _, args) when args |> List.exists (fun arg -> obj.ReferenceEquals(arg, argument) || (match arg.Kind with TupleExpr items -> items |> List.exists (fun item -> obj.ReferenceEquals(item, argument)) | _ -> false)) ->
                Some name
            | _ -> None)
    match path with
    | [ FieldStep name ] when not (name |> Seq.forall System.Char.IsDigit) ->
        expressions
        |> List.tryPick (fun expr ->
            match expr.Kind with
            | RecordExpr fields when within expr.Span ->
                fields
                |> List.tryPick (function NamedField(field, value) when field = name -> Some value | _ -> None)
                |> Option.map (fun value ->
                    let owner = callee expr |> Option.map (fun owner -> $"'{name}' of '{owner}'") |> Option.defaultValue $"'{name}'"
                    value, Some owner, true)
            | _ -> None)
    | []
    | [ FieldStep _ ] ->
        expressions
        |> List.tryFind (fun expr -> expr.Span = span)
        |> Option.map (fun value -> value, callee value |> Option.map (sprintf "'%s'"), false)
    | _ -> None

/// Whether `expr`, written before ` * 1unit` or ` / 1unit`, is all that is multiplied or divided, without parentheses.
let private binds (expr: Expression) =
    match expr.Kind with
    | LiteralExpr _
    | IdentifierExpr _
    | FunctionCall _
    | MemberAccess _
    | RecordExpr _
    | TupleExpr _ -> true
    | BinaryOp(("*" | "/" | "//"), _, _, _) -> true
    | _ -> false

/// The field `expr` reads that gives it its number, where there is one: itself, or the first operand of the arithmetic it
/// is, which is likely the field the dimension belongs to (`p.price` in `p.price * line.qty`).
let private readField (expr: Expression) =
    let fieldOf (operand: Expression) =
        match operand.Kind with
        | MemberAccess(_, field, _) -> Some (operand, field)
        | _ -> None
    match expr.Kind with
    | BinaryOp(_, _, left, right) -> fieldOf left |> Option.orElse (fieldOf right)
    | _ -> fieldOf expr

/// Whether the nominal type `nominal` is a dimension: a field of a type declared with one, `cost: GBP`, is of it.
let isDimension (state: InferState) (nominal: NominalId) =
    state.TypeDefs |> Map.exists (fun _ info -> info.IsDimension && TypeDefInfo.nominalId info = nominal)

/// The error for the mismatch at `span`, along `path` from there, of `given` where `expected` is expected, one of them a
/// measured value (see `MeasureMismatch`), with the source text, `textAt`, and how a type is written, `typeText`. Where
/// the other is the plain number type the dimension is stored as, and the expression is found, it is reported there and
/// says how to make one the other; otherwise it is `message` at `span`, as any mismatch is.
let diagnose (state: InferState) (module': Module) (textAt: SourceSpan -> string) (typeText: Ty -> string) (span: SourceSpan) (path: MismatchStep list, given: Ty, expected: Ty) (message: string) : Diagnostic =
    let code = MemoryCells.mismatchCode state span
    let plain = Diagnostics.at code span message
    let storedAs (measured: Ty) (number: Ty) =
        match Unifier.unalias measured with
        | TyMeasure(dimension, storage) when MeasuredHelp.isPlainNumber number ->
            match Unifier.unalias storage with
            | TyVar _ -> Some dimension
            | storage when storage = Unifier.unalias number -> Some dimension
            | _ -> None
        | _ -> None
    let toMeasured, dimension =
        match storedAs expected given, storedAs given expected with
        | Some dimension, _ -> true, Some dimension
        | None, Some dimension -> false, Some dimension
        | None, None -> false, None
    match dimension, placeOf (expressionsOf module') span path with
    | Some dimension, Some (value, place, isField) ->
        let text = textAt value.Span
        let operand = if binds value then text else $"({text})"
        // The measured type is written as its dimension, `GBP`, as the dimension is written in a type.
        let written (ty: Ty) = match Unifier.unalias ty with TyMeasure(dimension, _) -> Dimension.shown dimension | _ -> typeText ty
        let expectedText, givenText = MeasuredHelp.withArticle (written expected), MeasuredHelp.withArticle (written given)
        let said =
            match place, isField with
            | Some place, true -> $"{place} is {expectedText}, but '{text}' is {givenText}"
            | Some callee, false -> $"{callee} takes {expectedText} here, but '{text}' is {givenText}"
            | None, _ -> $"'{text}' is {givenText}, where {expectedText} is expected"
        let dimensionText = MeasuredHelp.withArticle (Dimension.shown dimension)
        let help, fix =
            match MeasuredHelp.unitOf state dimension, value.Kind with
            | None, _ -> [], []
            | Some unitName, LiteralExpr(IntLit _ | FloatLit _) when toMeasured ->
                [ $"write it with a unit of '{Dimension.shown dimension}': '{text}{unitName}'" ], [ $"Write `{text}{unitName}`", $"{text}{unitName}" ]
            | Some unitName, _ when toMeasured ->
                let fields =
                    readField value
                    |> Option.map (fun (operand, field) ->
                        $"'{textAt operand.Span}' is {givenText}; a '{field}' that is {dimensionText} would keep its unit throughout")
                    |> Option.toList
                ($"a number becomes {dimensionText} when it is multiplied by one of its units: '{operand} * 1{unitName}'" :: fields),
                [ $"Multiply by `1{unitName}`", $"{operand} * 1{unitName}" ]
            | Some unitName, _ ->
                let divide = if MeasuredHelp.isWholeNumber expected then "//" else "/"
                [ $"{dimensionText} becomes a number when it is divided by one of its units: '{operand} / 1{unitName}', or '{operand} // 1{unitName}' for a whole number" ],
                [ $"Divide by `1{unitName}`", $"{operand} {divide} 1{unitName}" ]
        { Diagnostics.at code value.Span said with
            Suggestions = help
            Fixes = fix |> List.map (fun (title, newText) -> { Title = title; Edits = [ { Span = value.Span; NewText = newText } ] }) }
    | _ -> plain
