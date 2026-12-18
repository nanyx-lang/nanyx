/// A record literal checked against a record whose fields' types are known checks each field's value where it is written,
/// as an argument is, so a mistake in each field is reported at that field, with its own message, however many fields
/// have one (#3545). The record then has each such field at the type expected of it, and its own check against the
/// record expected is left with the fields it is missing or has over, and the fields whose types aren't known yet.
module internal NyxCompiler.RecordFieldChecks

open Parser.Program
open NyxCompiler.InferState

/// Whether a field of `expected` is checked where its value is: its type has no variable in it, and it is no function,
/// which is left to the record's check, where the contexts a lambda's instance member uses are fitted.
let private checkedAlone (expected: Ty) =
    (TypePrinting.varOccurrences expected).IsEmpty && not (match Unifier.unalias expected with TyFunc _ -> true | _ -> false)

/// The fields of the record literal `expr`, `fields`, each with its name and its typed value, with the type each has in
/// the record, and `state` with each value checked at its field where the record expected of `expr` says what it is; and
/// the names of those fields. What is given an optional field is the payload of the `#some` it is wrapped in (see
/// `FieldDefaults.optionalArguments`), and is checked against the option's payload.
let check (state: InferState) (expr: Expression) (fields: (string * TypedExpr) list) : (string * Ty) list * Set<string> * InferState =
    match ExpectedLiterals.expectedRecord state expr with
    | None -> fields |> List.map (fun (name, typed) -> name, typed.Type), Set.empty, state
    | Some (_, expectedFields) ->
        let isWrapped (typed: TypedExpr) = state.OptionalArguments |> Map.exists (fun _ made -> made = Some typed.Expr.Id)
        let typed, state =
            fields
            |> List.mapFold
                (fun (current: InferState) (name, typed: TypedExpr) ->
                    match expectedFields |> Map.tryFind name |> Option.map (resolveSoFar current) with
                    | Some expected when checkedAlone expected ->
                        let span = typed.Expr.Span
                        let checkedState =
                            match typed.Type, Unifier.payloadOfTag "some" expected with
                            | TyTag("some", Some given), Some payload when isWrapped typed -> addAssignableConstraintAt span given payload current
                            | _ -> addAssignableConstraintAt span typed.Type expected current
                        (name, expected, true), checkedState
                    | _ -> (name, typed.Type, false), current)
                state
        typed |> List.map (fun (name, ty, _) -> name, ty),
        typed |> List.choose (fun (name, _, alone) -> if alone then Some name else None) |> Set.ofList,
        state
