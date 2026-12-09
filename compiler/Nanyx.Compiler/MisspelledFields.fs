/// A record written with a field that its type doesn't have, where the type has a field of a close name in its place
/// (#2078): `(first = "a", lsat = "b")` given for `P`, whose fields are `first` and `last`. The mismatch is reported at
/// the misspelled field, as the field it is likely to be, with a fix that writes that. A field the type has no place
/// for, close to none of its fields, is reported at its name too (see `writtenField`).
module internal NyxCompiler.MisspelledFields

open Parser.Program
open NyxCompiler.InferState

/// The first field of a record value or a record pattern in `module'` within `span` that is written with one of `names`:
/// its name, the node that declares it, and where the name is written, which the state's `Declared` has.
let private writtenWith (state: InferState) (module': Module) (span: SourceSpan) (names: string list) : (string * SourceSpan) option =
    let within (inner: SourceSpan) = inner.File = span.File && span.Start <= inner.Start && inner.End <= span.End
    let written (fields: (Identifier * NodeId) list) = fields |> List.tryFind (fun (name, _) -> List.contains name names)
    let expressions = module' |> List.collect SyntaxTree.ofItem |> List.collect SyntaxTree.expressionsWithin
    let inValues () =
        expressions
        |> List.tryPick (fun expr ->
            match expr.Kind with
            | RecordExpr fields when within expr.Span ->
                fields |> List.choose (function NamedField(name, value) -> Some (name, value.Id) | PositionalField _ -> None) |> written
            | _ -> None)
    let inPatterns () =
        expressions
        |> List.collect (fun expr ->
            match expr.Kind with
            | Match(_, arms)
            | Except(_, arms) -> arms |> List.collect (fst >> List.collect Pattern.within)
            | _ -> [])
        |> List.tryPick (fun pattern ->
            match pattern.Kind with
            | RecordMemberPattern(members, _) when within pattern.Span -> members |> List.map (fun (name, value) -> name, value.Id) |> written
            | _ -> None)
    inValues ()
    |> Option.orElseWith inPatterns
    |> Option.bind (fun (name, node) ->
        state.Declared
        |> Map.tryFind (node, NamedFieldValue)
        |> Option.bind (List.tryFind (fun (declared, _) -> declared = name)))

/// What a call passes its arguments to, which the errors for them name (#3564): a type, whose constructor's input is
/// its fields, or a def, whose input is its parameters.
type private Callee =
    | Constructor of Identifier
    | Def of Identifier

/// Whether `arg`, the record of a call's arguments, is written in the call's own brackets, `f(x = 1)`, rather than as a
/// record in brackets of its own, `f((x = 1))`, which is one argument, a record: its first field starts where it does.
let private writtenInCall (state: InferState) (arg: Expression) (fields: RecordField list) =
    match fields with
    | PositionalField value :: _ -> value.Span.Start = arg.Span.Start
    | NamedField(name, value) :: _ ->
        state.Declared
        |> Map.tryFind (value.Id, NamedFieldValue)
        |> Option.bind (List.tryFind (fst >> (=) name))
        |> Option.exists (fun (_, nameSpan) -> nameSpan.Start = arg.Span.Start)
    | [] -> false

/// The call in `module'` whose arguments, written as a record because one is named, are the record at `span` or the
/// call is at `span`: what it calls, and the names of the arguments it writes by name.
let private callAt (state: InferState) (module': Module) (span: SourceSpan) : (Callee * string list) option =
    module'
    |> List.collect SyntaxTree.ofItem
    |> List.collect SyntaxTree.expressionsWithin
    |> List.tryPick (fun expr ->
        match expr.Kind with
        | FunctionCall(callee, _, [ { Kind = RecordExpr fields } as arg ]) when (expr.Span = span || arg.Span = span) && writtenInCall state arg fields ->
            let named = fields |> List.choose (function NamedField(name, _) -> Some name | PositionalField _ -> None)
            let callee = if state.TypeDefs.ContainsKey callee then Constructor callee else Def callee
            Some (callee, named)
        | _ -> None)

/// What a call's argument named `name` is not, for `callee`: a field of a type, or a parameter of a def.
let private notOf (callee: Callee) (name: string) =
    match callee with
    | Constructor typeName -> $"'{name}' is not a field of {typeName}"
    | Def defName -> $"'{name}' is not a parameter of {defName}"

/// The error for the mismatch at `span` between two records that differ in one field each, `onlyLeft` and `onlyRight`
/// (see `MisspelledField`), at the field of a record value or a record pattern in `module'` within `span` that is
/// written with one of them, if there is one. A call's arguments are named as the type's fields or the def's parameters
/// they are given for.
let diagnose (state: InferState) (module': Module) (span: SourceSpan) (onlyLeft: string, rightRecord: string, onlyRight: string, leftRecord: string) : Diagnostic option =
    writtenWith state module' span [ onlyLeft; onlyRight ]
    |> Option.map (fun (written, nameSpan) ->
        let record, meant = if written = onlyLeft then rightRecord, onlyRight else leftRecord, onlyLeft
        let notThere =
            match callAt state module' span with
            | Some (callee, named) when List.contains written named -> notOf callee written
            | _ -> $"'{written}' is not a field of {record}"
        let diagnostic = Diagnostics.at (MemoryCells.mismatchCode state span) nameSpan $"{notThere}: did you mean '{meant}'?"
        { diagnostic with Fixes = [ { Title = $"Write `{meant}`"; Edits = [ { Span = nameSpan; NewText = meant } ] } ] })

/// Where the mismatch at `span` between two records whose fields differ otherwise is reported (see `FieldsDiffer`): at
/// the first field of a record value or pattern within it written with a name only one of them has, `onlyLeft` or
/// `onlyRight`, as the field the other has no place for; at `span` if none is, as when a field is left out (#2718).
let writtenField (state: InferState) (module': Module) (span: SourceSpan) (onlyLeft: string list, onlyRight: string list) : SourceSpan =
    writtenWith state module' span (onlyLeft @ onlyRight) |> Option.map snd |> Option.defaultValue span

/// The error for the mismatch at `span` between a call's arguments, written as a record, and the input of the type or
/// def it calls, whose fields differ otherwise (see `FieldsDiffer`): at an argument it writes by a name the input
/// doesn't have, else at the call, for a field or parameter it leaves out. `None` for any other mismatch.
let callFieldsDiffer (state: InferState) (module': Module) (span: SourceSpan) (onlyLeft: string list, onlyRight: string list) : Diagnostic option =
    match callAt state module' span with
    | Some (callee, named) ->
        let differ = onlyLeft @ onlyRight |> List.filter (fun name -> not (name |> Seq.forall System.Char.IsDigit))
        let code = MemoryCells.mismatchCode state span
        match differ |> List.filter (fun name -> List.contains name named), differ with
        | extra :: _, _ ->
            let message =
                match callee with
                | Constructor _ -> notOf callee extra
                | Def defName -> $"{defName} has no parameter '{extra}'"
            Some (Diagnostics.at code (writtenField state module' span (onlyLeft, onlyRight)) message)
        | [], left :: _ ->
            let calleeName = match callee with Constructor name | Def name -> name
            Some (Diagnostics.at code span $"{calleeName}(...) leaves out '{left}', which has no default")
        | [], [] -> None
    | None -> None

/// Each record value in `module'`, with its fields written with a name.
let private recordValues (module': Module) : (Expression * (string * Expression) list) list =
    module'
    |> List.collect SyntaxTree.ofItem
    |> List.collect SyntaxTree.expressionsWithin
    |> List.choose (fun expr ->
        match expr.Kind with
        | RecordExpr fields -> Some (expr, fields |> List.choose (function NamedField(name, value) -> Some (name, value) | PositionalField _ -> None))
        | _ -> None)

/// The part of a record value in `records` that a mismatch at `origin`, along `path` from there, is in: the record, the
/// part named as a message names it, and the value of its field. The part is the field `path` starts with, of a record
/// at `origin` or one with that field's value there, or else a field whose value is at `origin`.
let private partOf (records: (Expression * (string * Expression) list) list) (origin: SourceSpan, path: MismatchStep list) =
    let field (fields: (string * Expression) list) (name: string) = fields |> List.tryFind (fun (field, _) -> field = name)
    records
    |> List.tryPick (fun (record, fields) ->
        match path with
        | FieldStep name :: _ when record.Span = origin || (field fields name |> Option.exists (fun (_, value) -> value.Span = origin)) ->
            field fields name |> Option.map (fun (_, value) -> record.Span, MismatchPaths.describe path, value)
        | _ ->
            fields
            |> List.tryFind (fun (_, value) -> value.Span = origin)
            |> Option.map (fun (name, value) -> record.Span, MismatchPaths.describe (FieldStep name :: path), value))

/// Whether `expr` is a value written out, whose type is what is written there, rather than one named or computed, whose
/// type comes from elsewhere.
let private isWrittenOut (expr: Expression) =
    match expr.Kind with
    | LiteralExpr _
    | TupleExpr _
    | RecordExpr _
    | ListExpr _
    | TagExpr _ -> true
    | _ -> false

/// The error for a mismatch at `span`, along `second` from there, of what a variable stands for, which the part at
/// `firstAt`, along `first`, made what it is (see `SharedVariable`). Where the two are fields of one record value, it
/// names both, as `named` says it with their names, written by `render`: at the one that is written out when the other
/// is not, as a literal given with a function written with a type is, and so is likely the one that is wrong; otherwise
/// at the first, with the second as a related location (#3729). Otherwise it is `message` at `span`, as any mismatch is.
let sharedVariable (state: InferState) (module': Module) (span: SourceSpan) (firstAt: SourceSpan, first: MismatchStep list, second: MismatchStep list, named: string * string -> MismatchText) (render: MismatchText -> string) (message: string) : Diagnostic =
    let code = MemoryCells.mismatchCode state span
    let records = recordValues module'
    match partOf records (firstAt, first), partOf records (span, second) with
    | Some (record, oneName, one), Some (otherRecord, otherName, other) when record = otherRecord && one.Span <> other.Span ->
        let message = render (named (oneName, otherName))
        if isWrittenOut one <> isWrittenOut other then Diagnostics.at code (if isWrittenOut one then one.Span else other.Span) message
        else Diagnostics.at code one.Span message |> Diagnostics.withRelated other.Span $"{otherName} is here"
    | _ -> Diagnostics.at code span message
