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

/// `state` with the entry point `name`'s value, `value`, checked against the parameter of its host's `run` (see
/// `InferState.EntryRuns`), with the variables that the fields that name defs settle settled, if `value` is a record
/// literal and the parameter is a record. A field whose def doesn't fit settles nothing: `checkFields` reports it.
let expect (env: TypeEnv) (name: Identifier) (value: Expression) (state: InferState) : InferState =
    match value.Kind, state.EntryRuns |> Map.tryFind name with
    | RecordExpr _, Some run ->
        let runTy, state = instantiate state run
        match Unifier.unalias runTy with
        | TyFunc(parameter, _, _) ->
            match Unifier.unalias parameter with
            | TyRecord(expectedFields, _) ->
                let settling, state =
                    fieldsOf value
                    |> List.fold (fun (settling, state) (fieldName, fieldValue) ->
                        match fieldValue.Kind, expectedFields |> Map.tryFind fieldName with
                        | IdentifierExpr named, Some expected ->
                            match TypeEnv.tryFind named env with
                            | Some scheme ->
                                let found, state = instantiate state scheme
                                let candidate = settling @ [ found, expected, Assignable, fieldValue.Span ]
                                if Solving.unify candidate |> Result.isOk then candidate, state else settling, state
                            | None -> settling, state
                        | _ -> settling, state) ([], state)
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
