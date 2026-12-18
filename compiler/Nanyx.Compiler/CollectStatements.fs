namespace NyxCompiler

open Parser.Program
open NyxCompiler.InferState

/// A context's member marked `@customKeywordType(#collect)`, of type `a -> ()`, as the prelude's `Emit`'s `emit` is,
/// collects the statements of a lambda that gives back `()` and is given the context, or is the value of a def whose
/// signature requires it: each one whose value is not `()` is read as a call of the member with it, so
/// `list.build { 1; 2 }` is `list.build { emit(1); emit(2) }`. The last statement is collected too, and the lambda's
/// value is `()`. A lambda that gives back something else, as one that emits and returns a value does, collects nothing. A statement of type `()`, a `println` or an `emit` written out, is left as it is. The
/// statements of a `for` or `while` loop's body and of an `if`'s or a `match`'s branches in the lambda are collected,
/// but not those of a lambda written in it, which is a function of its own unless its type requires the context too.
///
/// The lambda's type, which the function it is passed to or the type it is checked against gives it, says which
/// context it is given (see `Contexts.extendEnvForLambdaArgument`), as a def's signature does for the lambda that is its
/// value (`markDef`, see `Infer.inferDefValue`), so the statements are marked before its body is
/// inferred (`mark`) and each is checked as it is inferred (`infer`). A collected statement keeps its node, and the call
/// has one of its own, which the backend's tree takes in its place (`writeCollected`).
module internal CollectStatements =
    /// The tag `@customKeywordType` names the kind with, as a field's attribute records its argument.
    let private collectTag =
        "#" + (WorkflowSyntax.keywordKinds |> List.find (snd >> (=) KeywordKind.Collect) |> fst)

    /// The member of `info`, a context, that `@customKeywordType(#collect)` marks, if it has one.
    let collectMember (info: TypeDefInfo) : Identifier option =
        if not info.IsContext then None
        else
            info.FieldAttributes
            |> Map.tryFindKey (fun _ attributes ->
                attributes |> List.exists (fun attribute -> attribute.Name = WorkflowSyntax.kindAttribute && attribute.Arguments = [ "0", collectTag ]))

    /// `expr`, a statement of a lambda that collects, with the statements within it that are collected too: those of a
    /// block's expressions, a loop's body and the branches of an `if` or a `match`. A lambda is a function of its own,
    /// whose statements are not, and is not collected itself.
    let rec private positions (expr: Expression) : Expression list =
        let within =
            match expr.Kind with
            | Block statements ->
                statements |> List.collect (fun statement -> match statement.Kind with ExprStatement inner -> positions inner | _ -> [])
            | IfExpr(_, thenExpr, elseExpr) -> positions thenExpr @ positions elseExpr
            | Match(_, arms) -> arms |> List.collect (snd >> positions)
            | UseIn(_, body) -> positions body
            | ForSyntax.Call(_, _, _, body) -> positions body
            | WhileSyntax.Call(_, { Kind = Lambda(_, body, _) }) -> positions body
            | WhileSyntax.Call(_, body) -> positions body
            | _ -> []
        match expr.Kind with
        | Lambda _ -> []
        | _ -> expr :: within

    /// `state` with the statements of `lambda` marked to be collected through the `#collect` member of one of
    /// `contexts`, those it is given, if one has such a member and `result`, what the lambda gives back as far as `state`
    /// says, is `()`, the value of a block that collects.
    let mark (contexts: TypeDefInfo list) (result: Ty) (lambda: Expression) (state: InferState) : InferState =
        match contexts |> List.tryPick collectMember, lambda.Kind with
        | Some memberName, Lambda(_, body, _) when Unifier.unalias (resolveSoFar state result) = TyPrimitive "unit" ->
            let body = match body.Kind with ContextNames(_, inner) -> inner | _ -> body
            { state with
                CollectPositions = positions body |> List.fold (fun marked statement -> marked |> Map.add statement.Id memberName) state.CollectPositions }
        | _ -> state

    /// `state` with the statements of `lambda`, the value of a def whose signature requires `contexts`, marked to be
    /// collected, as a lambda given them is (see `mark`): `def banner: [Emit(Html)] () -> () = { h1(...) }` collects.
    let markDef (contexts: TypeExpr list) (result: Ty) (lambda: Expression) (state: InferState) : InferState =
        let infos =
            contexts
            |> List.choose (fun context ->
                match context.Kind with
                | TypeName name
                | TypeApply(name, _) -> TypeResolution.tryFindTypeDef name state
                | _ -> None)
        mark infos result lambda state

    /// The error for `statement`, which a block would collect through `memberName`, whose type is a variable nothing has
    /// settled.
    let private unknownTypeError (statement: Expression) (memberName: Identifier) =
        Diagnostics.at DiagnosticCodes.UncollectableStatement statement.Span
            $"This block collects each statement whose value is not `()` with '{memberName}', but nothing says yet what this one's type is: write `{memberName}(...)` to collect it, or give it a type"

    /// Whether `var` is, so far, a type variable a signature in scope writes, as `a` in `def f: a -> list(a)`, which the
    /// constraints may have resolved to a variable of their own.
    let private writes (state: InferState) (var: TyVar) =
        state.TypeVars |> Map.exists (fun _ written -> resolveSoFar state (TyVar written) = TyVar var)

    /// `statement`, marked to be collected through `memberName`, inferred by `inferExpr`: as it is, if its value is `()`,
    /// never comes or failed to check, else as the call of the member with it. A type variable a signature writes is a
    /// type, whose values are collected, and so is a number's whose type the code around it settles later (see
    /// `NumericLiterals`); any other variable is one nothing has settled, which is an error at the statement.
    let infer
        (inferExpr: TypeEnv -> InferState -> Expression -> Result<TypedExpr * InferState, Diagnostic list>)
        (env: TypeEnv)
        (state: InferState)
        (statement: Expression)
        (memberName: Identifier)
        : Result<TypedExpr * InferState, Diagnostic list> =
        let state = { state with CollectPositions = state.CollectPositions |> Map.remove statement.Id }
        inferExpr env state statement
        |> Result.bind (fun (typed, next) ->
            match Unifier.unalias (resolveSoFar next typed.Type) with
            | TyPrimitive "unit" -> Ok (typed, next)
            | ty when Unifier.isError ty || Unifier.isBottom ty -> Ok (typed, next)
            | TyVar ({ Name = None } as var) when not (writes next var || NumericLiterals.isUnsettledVar next var) ->
                Ok (mkTypedExpr statement Unifier.errorType None None None,
                    { next with FailedExprs = (statement.Id, [ unknownTypeError statement memberName ]) :: next.FailedExprs })
            | _ ->
                let call = Expression.from statement (FunctionCall(memberName, None, [ statement ]))
                inferExpr env { next with Inferred = next.Inferred |> Map.add statement.Id typed } call
                |> Result.map (fun (typedCall, next) -> typedCall, { next with Collected = next.Collected |> Map.add statement.Id call }))

    /// `expr` with each statement inference collected (`collected`, by the statement's node) written as the call of the
    /// member it is read as, which takes the statement as it is rewritten.
    let writeCollected (collected: Map<NodeId, Expression>) (expr: Expression) : Expression =
        if collected.IsEmpty then expr
        else
            let rec rewrite (current: Expression) =
                let rewritten = SyntaxTree.mapChildren rewrite current
                match collected |> Map.tryFind current.Id with
                | Some ({ Kind = FunctionCall(callee, span, [ _ ]) } as call) -> { call with Kind = FunctionCall(callee, span, [ rewritten ]) }
                | _ -> rewritten
            rewrite expr
