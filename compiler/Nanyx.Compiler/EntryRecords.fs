/// An entry point that is a record, as the browser host's `(init = ..., update = update, view = view)` is, is checked
/// against the parameter of its host's `run` from the outside in, as a value declared at that type is (#3726). The
/// variables of `run`'s type are settled first by the fields whose values are defs whose types are known, so that
/// `update`'s `State` is the type `init` is checked against, and `(count = 0)` is reported as the record that has no
/// `message`, not as a record of its own that the host's `a` can't also be. Each field is then checked against its
/// type where it is written.
module internal NyxCompiler.EntryRecords

open Parser.Program
open NyxCompiler.InferState

/// The fields of the record literal `value`, each with its value.
let private fieldsOf (value: Expression) =
    match value.Kind with
    | RecordExpr fields -> fields |> List.choose (function NamedField(name, fieldValue) -> Some (name, fieldValue) | PositionalField _ -> None)
    | _ -> []

/// `fields`, each what a field is and what is expected of it, with those at odds with the fewest of the others first, so
/// that where one is at odds with two that agree, as a model with the `update` and the `view` of another, it is the one
/// that doesn't fit.
let private inAgreement fields =
    let fits constraints = Solving.unify constraints |> Result.isOk
    if fits fields then fields
    else
        fields
        |> List.filter (fun field -> fits [ field ])
        |> fun fitting -> fitting |> List.sortBy (fun field -> fitting |> List.filter (fun other -> not (fits [ field; other ])) |> List.length)

/// Whether `ty` is a record, tag or union that goes by no name, as `(count = 0)`'s is.
let private isUnnamed (ty: Ty) =
    match ty with
    | TyRecord _ | TyTag _ | TyUnion _ -> true
    | _ -> false

/// `state` with the entry point `name`'s value, `value`, checked against the parameter of its host's `run` (see
/// `InferState.EntryRuns`), with the variables that the fields that name defs settle settled, if `value` is a record
/// literal and the parameter is a record. A field whose def doesn't fit, by itself or with the others (see `inAgreement`),
/// settles nothing: `checkFields` reports it.
let expect (env: TypeEnv) (name: Identifier) (value: Expression) (state: InferState) : InferState =
    match value.Kind, state.EntryRuns |> Map.tryFind name with
    | RecordExpr _, Some run ->
        let runTy, state = instantiate state run
        match Unifier.unalias runTy with
        | TyFunc(parameter, _, _) ->
            match Unifier.unalias parameter with
            | TyRecord(expectedFields, _) ->
                let named, state =
                    fieldsOf value
                    |> List.fold (fun (named, state) (fieldName, fieldValue) ->
                        match fieldValue.Kind, expectedFields |> Map.tryFind fieldName with
                        | IdentifierExpr written, Some expected ->
                            match TypeEnv.tryFind written env with
                            | Some scheme ->
                                let found, state = instantiate state scheme
                                named @ [ found, expected, Assignable, fieldValue.Span ], state
                            | None -> named, state
                        | _ -> named, state) ([], state)
                // A type that goes by a name settles before one that doesn't, so that the model is `update`'s `State`, with
                // its fields' defaults and units, though the def of the first one writes no type.
                let settling =
                    named
                    |> List.sortBy (fun (found, _, _, _) -> isUnnamed found)
                    |> inAgreement
                    |> List.fold (fun settling field ->
                        let candidate = settling @ [ field ]
                        if Solving.unify candidate |> Result.isOk then candidate else settling) []
                match Solving.unify settling with
                | Ok subst -> ExpectedLiterals.expect (Unifier.apply subst parameter) state value
                | Error _ -> state
            | _ -> state
        | _ -> state
    | _ -> state

/// `state` with each field of the entry point `name`'s value, `value`, once inferred, checked where it is written
/// against the type `expect` expected of it, so that one that doesn't fit is reported there (see
/// `InferState.EntryFields`).
let checkFields (name: Identifier) (value: Expression) (state: InferState) : InferState =
    match state.EntryRuns.ContainsKey name, ExpectedLiterals.expectedRecord state value with
    | true, Some (_, expectedFields) ->
        fieldsOf value
        |> List.fold (fun state (fieldName, fieldValue) ->
            match expectedFields |> Map.tryFind fieldName, state.ExprTypes |> Map.tryFind fieldValue.Id with
            | Some expected, Some found ->
                let isLiteral =
                    match fieldValue.Kind with
                    // An optional part of a program, as the compiler's root passes it (see `EntryRoots`), is no literal the
                    // program wrote.
                    | TagExpr(_, Some (Kind (IdentifierExpr name))) when MadeUpNames.isMadeUp name -> false
                    | RecordExpr _ | TupleExpr _ | ListExpr _ | TagExpr _ | LiteralExpr _ -> true
                    | _ -> false
                let field = { Entry = name; Field = fieldName; IsLiteral = isLiteral; Expected = expected; Found = found }
                { addAssignableConstraintAt fieldValue.Span found expected state with
                    EntryFields = state.EntryFields |> Map.add fieldValue.Span field }
            | _ -> state) state
    | _ -> state

/// The other fields of the entry point record that the one written at `span` can't be with: each fits what its host's
/// `run` takes, as the one at `span` does, but not both together, since `run`'s type gives them a type in common, as the
/// message of `update` and `view` is. Each is its name and where it is written, in the order they are written. None if the
/// field doesn't fit the host whatever the others are. `apply` gives a type as inference left it, which is only read
/// where the types as they were found don't conflict: a variable of one field's may have been settled by another's that
/// this one is at odds with, which is no fault of the first.
let conflicts (apply: Ty -> Ty) (span: SourceSpan) (state: InferState) : (Identifier * SourceSpan) list =
    let field = state.EntryFields.[span]
    match state.EntryRuns |> Map.tryFind field.Entry |> Option.map (instantiate state >> fst >> Unifier.unalias) with
    | Some(TyFunc(parameter, _, _)) ->
        match Unifier.unalias parameter with
        | TyRecord(taken, _) ->
            let fits constraints = Solving.unify constraints |> Result.isOk
            let conflictsAs (typeOf: Ty -> Ty) =
                let constraints (at: SourceSpan) (field: EntryField) =
                    taken |> Map.tryFind field.Field |> Option.map (fun expected -> typeOf field.Found, expected, Assignable, at) |> Option.toList
                let own = constraints span field
                if not (fits own) then []
                else
                    state.EntryFields
                    |> Map.toList
                    |> List.filter (fun (at, other) ->
                        at <> span && other.Entry = field.Entry && fits (constraints at other) && not (fits (constraints at other @ own)))
                    |> List.sortBy (fun (at, _) -> at.Start)
                    |> List.map (fun (at, other) -> other.Field, at)
            match conflictsAs id with
            | [] -> conflictsAs apply
            | found -> found
        | _ -> []
    | _ -> []
