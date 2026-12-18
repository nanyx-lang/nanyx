namespace NyxCompiler

open Parser.Program
open NyxCompiler.InferState

/// The types the operators whose result is an associated type give: `x / y` its operands' `fraction`, `Num`'s, and
/// `x - y` their `delta`, `Sub`'s (see "Num(a)" and "Sub(a)" on the docs' Contexts page). On a built-in number type
/// `fraction` is `float` on `int`, the sized integers and `float`, and `Float32` on `Float32`, and `delta` is the type itself, as
/// it is on a measured value. An operator whose operands' type is still a variable where it is read gives a variable of
/// its own, pending until that type settles (`settle`), or, in an unannotated top-level def generic in it, until the def
/// requires the context of it, whose associated type the variable then is (see `ArithmeticInference.require`).
module internal OperatorResults =
    /// An operator whose result is the associated type `AssociatedType` of the prelude's context `Context`.
    type AssociatedResult =
        { Operator: Identifier
          Context: Identifier
          AssociatedType: Identifier }

    /// `/`, which gives `Num`'s `fraction`.
    let fraction = { Operator = "/"; Context = "Num"; AssociatedType = "fraction" }

    /// `-`, which gives `Sub`'s `delta`.
    let delta = { Operator = "-"; Context = "Sub"; AssociatedType = "delta" }

    /// The operator `op`'s, if its result is an associated type.
    let ofOperator (op: Identifier) : AssociatedResult option =
        [ fraction; delta ] |> List.tryFind (fun result -> result.Operator = op)

    /// What `/` gives on the number type `ty`, if `ty` is one.
    let ofNumber (ty: Ty) : Ty option =
        match Unifier.unalias ty with
        | Float32Type as f32 -> Some f32
        | TyPrimitive("int" | "float")
        | SizedNumberType _ -> Some (TyPrimitive "float")
        | _ -> None

    /// What the operator of `result` gives on operands of the type `ty`, if that is known: `/` on a number, and `-` on
    /// any type that is not a variable, the built-in `-` being on a number or a measured value.
    let private ofKnown (result: AssociatedResult) (ty: Ty) : Ty option =
        if result = fraction then ofNumber ty
        else
            match ty with
            | TyVar _ -> None
            | known -> Some known

    /// The type the operator of `result` at `at` gives on operands of the type `operandTy`, and `state` with it pending
    /// where that is not known yet. A decimal literal's own variable is known enough: it is a `float` or a `Float32`, each
    /// its own fraction. An integer literal's is not, for `/`: it may be an integer type, whose fraction is `float`, or
    /// a type variable of the def that `fromInt` gives it as. Either is its own `delta`.
    let resultOf (result: AssociatedResult) (state: InferState) (at: SourceSpan) (operandTy: Ty) : Ty * InferState =
        let resolved = resolveSoFar state operandTy
        match ofKnown result resolved, NumericLiterals.writtenLiteral state resolved with
        | Some ty, _ -> ty, state
        | None, Some (FloatLit _) -> resolved, state
        | None, Some _ when result = delta -> resolved, state
        | None, _ ->
            let ty, next = freshVar state
            ty, { next with PendingResults = { Operator = result.Operator; OperandTy = operandTy; ResultTy = ty; At = at } :: next.PendingResults }

    /// `state` with each pending operator whose operands are now of a known type given what it gives on that type, and
    /// those of one operator whose operands are still of one variable given one result, as an instance gives one.
    let settle (state: InferState) : InferState =
        if state.PendingResults.IsEmpty then state
        else
            let known, pending =
                state.PendingResults
                |> List.map (fun pending ->
                    pending, ofOperator pending.Operator |> Option.bind (fun result -> ofKnown result (resolveSoFar state pending.OperandTy)))
                |> List.partition (snd >> Option.isSome)
            let pending = List.map fst pending
            let settled =
                known
                |> List.fold
                    (fun current (pending, result) -> addConstraintAt pending.At pending.ResultTy result.Value current)
                    { state with PendingResults = pending }
            pending
            |> List.groupBy (fun pending -> pending.Operator, resolveSoFar settled pending.OperandTy)
            |> List.fold (fun current (_, onOne) ->
                match onOne with
                | first :: others -> others |> List.fold (fun next other -> addConstraintAt other.At other.ResultTy first.ResultTy next) current
                | [] -> current) settled

    /// `NumericLiterals.settle`, but for a literal of the type a pending operator gives, which is settled after the others and
    /// the fractions they make: the `1s` of `10m / 2s / 1s` is of the quotient's `fraction`, a `float` once `10m` and `2s`
    /// are `int`, and defaulted with them it would be an `int` (#3134).
    let settleLiterals (isOwn: Ty -> bool) (state: InferState) : InferState =
        let results =
            state.PendingResults
            |> List.choose (fun pending -> match resolveSoFar state pending.ResultTy with TyVar v -> Some v.Id | _ -> None)
            |> Set.ofList
        // Resolving every literal costs as much as there are, so a def with no operator pending looks at none of them.
        let ofResult, others =
            if results.IsEmpty then [], state.UnsettledLiterals
            else
                state.UnsettledLiterals
                |> List.partition (fun literal -> match resolveSoFar state literal.Type with TyVar v -> results.Contains v.Id | _ -> false)
        if ofResult.IsEmpty then NumericLiterals.settle isOwn state
        else
            let settled = NumericLiterals.settle isOwn { state with UnsettledLiterals = others } |> settle
            NumericLiterals.settle isOwn { settled with UnsettledLiterals = ofResult @ settled.UnsettledLiterals }

    /// `state` with each number literal in `tys` of its default type (see `NumericLiterals.settleIn`), and so with each
    /// literal of the operands of a pending operator that gives a variable in `tys`, which is then settled as far as that
    /// lets it (see `settle`): `println(1s / 1ms)` finds `ToString` of the `float` the literals' `int` divides to.
    /// `None` when there is nothing to settle.
    let settleIn (tys: Ty list) (state: InferState) : InferState option =
        let inTys = tys |> List.map (resolveSoFar state >> TypeEnv.freeTyVars) |> Set.unionMany
        let operands =
            state.PendingResults
            |> List.filter (fun pending ->
                match resolveSoFar state pending.ResultTy with
                | TyVar v -> inTys.Contains v.Id
                | _ -> false)
            |> List.map _.OperandTy
        NumericLiterals.settleIn (tys @ operands) state |> Option.map (fun settled -> if operands.IsEmpty then settled else settle settled)
