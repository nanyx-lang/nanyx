/// Loops (see the loops page of the docs). The parser makes `for xs, ys | arms` a call to the built-in "__for" (see
/// `ForSyntax`), and `while condition -> body` one to "__while" (see `WhileSyntax`); a loop is unit, and runs its body
/// where it is written.
module internal NyxCompiler.Loops

open Parser.Program
open NyxCompiler.InferState
open NyxCompiler.TypeResolution

/// Whether a `for` loop reads an iterable of `var`, a type nothing has settled yet, through its `Iterable`: where a
/// signature around the loop requires `Iterable` of it, and in the body of a def that writes no type, which then
/// requires it (see `ContextInference.resolvePending`), a sequence's step in one included (see `InferState.CarriedFrom`,
/// #3093). Nothing else can require it, so anywhere else, such as the top level, the loop reads it as before.
let private readsThroughIterable (env: TypeEnv) (current: InferState) (var: TyVar) =
    let inScope =
        env.Instances
        |> List.exists (fun instance ->
            match resolveSoFar current instance.Context with
            | TyApply(ctxName, TyVar forVar :: _) -> ctxName = Seqs.iterable && forVar.Id = var.Id
            | _ -> false)
    inScope
    || (match current.ContextScope with
        | DefScope(_, true) -> true
        | AmbientScope -> current.CarriedFrom.IsSome
        | _ -> false)

/// `state` where `iterable`, a `for` loop's input, if it is a range written in place, is read as the sequence of its
/// values, not as an interval (see `InferCalls.inferRange`), so that it is walked in step with the others as a sequence
/// is, and one with no end is pulled only as far as the loop goes.
let rangeAsSequence (iterable: Expression) (state: InferState) : InferState =
    match iterable.Kind with
    | RangeSyntax.Call _ -> { state with RangesAsSequences = state.RangesAsSequences.Add iterable.Id }
    | _ -> state

/// The call `__iterating(iterable)` that a `for` loop over one collection read through its `Iterable` gives
/// `__forEach` (see `inferFor`).
let private iteratingOf (iterable: Expression) = Expression.from iterable (FunctionCall(ForSyntax.iterating, None, [ iterable ]))

/// Whether a `for` loop over `iterable` alone runs through `__forEach` (see `inferFor`): `iterable` is read through its
/// `Iterable`, not being a list, an array, a sequence (a range written in place among them), a map or a set, and its
/// `Iterable` is found where the loop is, with elements of a type that has no variables. A loop over elements of a type
/// the def leaves open, its own `elem` or an unannotated def's parameter's, walks the sequence instead, where its body
/// is checked as code run where it is written, so that what the body needs of the elements is required of the def,
/// rather than carried by the lambda `__forEach` is given. The inference is set aside.
let private runsThroughLoop
    (inferExpr: TypeEnv -> InferState -> Expression -> Result<TypedExpr * InferState, Diagnostic list>)
    (env: TypeEnv) (state: InferState) (iterable: Expression) =
    let readsThroughItsIterable =
        match inferExpr env (rangeAsSequence iterable state) iterable with
        | Ok (typedIterable, afterIterable) ->
            match Unifier.unalias (resolveSoFar afterIterable typedIterable.Type) with
            | Lists.ListType _
            | Arrays.ArrayType _
            | Seqs.SeqType _
            | Maps.MapType _
            | Sets.SetType _ -> false
            | TyVar var -> readsThroughIterable env afterIterable var
            | _ -> true
        | Error _ -> false
    readsThroughItsIterable
    && (match inferExpr env state (iteratingOf iterable) with
        | Ok (typed, next) ->
            match recordFieldsOf (resolveSoFar next typed.Type) |> Option.bind (Map.tryFind "1") |> Option.map (resolveSoFar next >> Unifier.unalias) with
            | Some (Lists.ListType element) -> (TypeEnv.freeTyVars element).IsEmpty
            | _ -> false
        | Error _ -> false)

/// Whether a `for` loop over `iterable` alone counts through it with its bounds (see `inferFor`): `iterable` is an
/// `Interval(int)`, not a range written in place, which is read as the sequence of its values. The inference is set
/// aside.
let private countsInterval
    (inferExpr: TypeEnv -> InferState -> Expression -> Result<TypedExpr * InferState, Diagnostic list>)
    (env: TypeEnv) (state: InferState) (iterable: Expression) =
    match iterable.Kind with
    | RangeSyntax.Call _ -> false
    | _ ->
        match inferExpr env state iterable with
        | Ok (typedIterable, afterIterable) ->
            match resolveSoFar afterIterable typedIterable.Type with
            | TyAlias(name, [ element ], _) when name = Seqs.intervalTypeName ->
                Unifier.unalias (resolveSoFar afterIterable element) = TyPrimitive "int"
            | _ -> false
        | Error _ -> false

/// The block a `for` loop over the `Interval(int)` `iterable` is read as, at `expr`: the prelude's `intervalCounted` of
/// it, its first and last values, held in a local, and the loop's lambda over the range from one to the other, written
/// in place, which is counted through with nothing made (#3627).
let private countedInterval (expr: Expression) (iterable: Expression) (lambdaExpr: Expression) =
    let bound (index: int) =
        Expression.from iterable (MemberAccess(Expression.from iterable (IdentifierExpr ForSyntax.counted), string index, None))
    let range = Expression.from iterable (FunctionCall(RangeSyntax.builtIn, None, [ bound 0; bound 1 ]))
    let counted = Expression.from iterable (FunctionCall(ForSyntax.intervalCounted, None, [ iterable ]))
    let loop = Expression.from expr (FunctionCall(ForSyntax.builtIn, None, [ range; lambdaExpr ]))
    { expr with
        Kind =
            Block [ Statement.from iterable (DefStatement(false, ForSyntax.counted, None, counted))
                    Statement.from expr (ExprStatement loop) ] }

/// `for xs, ys | arms`, at `expr`: the parser passes the iterables and a lambda of one element of each. Each iterable
/// is anything `Iterable`, and the loop is unit. A `list(a)`, an `Array(a)`, a `seq(a)`, a `Map(k, v)` and a `Set(a)` are walked as
/// they are. A loop over one of anything else, whose elements' type has no variables, is read as the prelude's
/// `__forEach(__iterating(xs), { x -> ... })`, which calls the loop's lambda on each element through the prelude's `loop` over `Iterable`,
/// so that nothing is made for each element (#3521, see `runsThroughLoop`); any other reads it as `__toSeq(xs)`, its
/// sequence. So is a type nothing has settled where
/// something can require `Iterable` of it (see `readsThroughIterable`): an unannotated def that loops over its
/// parameter, `{ xs -> for xs | x -> ... }`, requires `Iterable` of it. Anywhere else such a type is a list. The loop
/// stops when the shortest iterable does, so a range with no end, `0..`, is only walked in step with one that ends. A
/// range written as an iterable is read as the sequence of its values, not as the interval it is anywhere else.
let inferFor
    (inferExpr: TypeEnv -> InferState -> Expression -> Result<TypedExpr * InferState, Diagnostic list>)
    (inferLambdaWithExpected: TypeEnv -> InferState -> Expression -> (Identifier * TypeExpr option) list -> Expression -> Ty option -> Ty option -> Result<TypedExpr * InferState, Diagnostic list>)
    (env: TypeEnv) (state: InferState) (expr: Expression)
    (iterables: Expression list) (lambdaExpr: Expression) (lambdaArgs: (Identifier * TypeExpr option) list) (lambdaBody: Expression) =
    match iterables with
    // An `Interval(int)` is counted through with its bounds, as a range written in place is, rather than its lambda
    // called through `Iterable` for each value (#3627). The loop is read as the block that does it.
    | [ iterable ] when countsInterval inferExpr env state iterable ->
        let read = countedInterval expr iterable lambdaExpr
        inferExpr env state read |> Result.map (fun (typed, next) -> typed, { next with ReadAs = next.ReadAs |> Map.add expr.Id read })
    | [ iterable ] when runsThroughLoop inferExpr env state iterable ->
        // The loop's lambda is the function `__forEach` calls: what it uses is required where the loop is, through the
        // contexts `__forEach` passes on to it. The iterable goes through `__iterating`, whose call finds its `Iterable`
        // before the lambda is checked, so that the lambda takes the elements' type, as `p.x` on a record needs.
        inferAsCall (inferExpr env) state expr ForSyntax.forEach [ iteratingOf iterable; lambdaExpr ]
        |> Result.map (fun (_, next) -> mkTypedExpr expr (TyPrimitive "unit") None None None, next)
    | _ ->
    let elementOf (current: InferState) (iterable: Expression) =
        let current = rangeAsSequence iterable current
        inferExpr env current iterable
        |> Result.bind (fun (typedIterable, afterIterable) ->
            // A range of `int`s the loop walks is counted through with its bounds, not read as the sequence it is (see
            // `Seqs`). A range of any other type is the sequence, pulled as any is.
            let afterIterable =
                match iterable.Kind, Unifier.unalias (resolveSoFar afterIterable typedIterable.Type) with
                | RangeSyntax.Call _, Seqs.SeqType (TyPrimitive "int") -> { afterIterable with ReadAs = afterIterable.ReadAs |> Map.remove iterable.Id }
                | _ -> afterIterable
            match Unifier.unalias (resolveSoFar afterIterable typedIterable.Type) with
            | Lists.ListType elementTy -> Ok ((elementTy, false), afterIterable)
            // An array is walked by index, as a list by its cells (#2207).
            | Arrays.ArrayType elementTy -> Ok ((elementTy, false), afterIterable)
            | Seqs.SeqType elementTy -> Ok ((elementTy, (match iterable.Kind with RangeSyntax.Call(_, RangeEnd.Open) -> true | _ -> false)), afterIterable)
            // A map's elements are its entries, each a key and its value, and a set's its elements: the backend walks
            // the store (see `StoreWalk`).
            | Maps.MapType(key, value) -> Ok ((tupleRecordType [ key; value ], false), afterIterable)
            | Sets.SetType element -> Ok ((element, false), afterIterable)
            | TyVar var when not (readsThroughIterable env afterIterable var) ->
                let elementTy, next = freshVar afterIterable
                Ok ((elementTy, false), addConstraint typedIterable.Type (listType elementTy) next)
            // The first inference is set aside: the iterable is inferred again, at a node of its own, as the argument of
            // the call it is read as.
            | _ ->
                inferAsCall (inferExpr env) current iterable ForSyntax.toSeq [ Expression.from iterable iterable.Kind ]
                |> Result.map (fun (typedSeq, next) ->
                    match Unifier.unalias (resolveSoFar next typedSeq.Type) with
                    | Seqs.SeqType elementTy -> (elementTy, false), next
                    | _ ->
                        let elementTy, next = freshVar next
                        (elementTy, false), next))
    let elements =
        iterables |> List.fold (fun result iterable ->
            result |> Result.bind (fun (found, current) ->
                elementOf current iterable |> Result.map (fun (element, next) -> found @ [ element ], next))) (Ok ([], state))
    match elements with
    | Error err -> Error err
    | Ok (elements, _) when elements |> List.forall snd ->
        let message = "A `for` loop over a range with no end alone never ends: walk it in step with a list or a range with an end, as `for xs, 0.. | x, i` does"
        Error [ Diagnostics.at DiagnosticCodes.EndlessForLoop (List.head iterables).Span message ]
    | Ok (elements, constrained) ->
        let expectedInput = inputTypeFromArgs (List.map fst elements)
        match inferLambdaWithExpected env constrained lambdaExpr lambdaArgs lambdaBody (Some expectedInput) None with
        // The loop runs its body where it is written: what the body uses is used here.
        | Ok (typedLambda, next) ->
            match ScopedCalls.unsuppliedToLoop next typedLambda.Type expr.Span with
            | [] -> Ok (mkTypedExpr expr (TyPrimitive "unit") None None None, LambdaContexts.recordRunHere env typedLambda.Type next)
            | errors -> Error errors
        | Error err -> Error err

/// `while condition -> body`, at `expr`: the condition is a `bool`, and the body's value is thrown away each time
/// round. Neither is a lambda, so what they use is used where the loop is written. A condition whose tests bind names
/// is checked as the loop that binds them in the body (see `IsSyntax.whileAsIf`).
let inferWhile
    (inferExpr: TypeEnv -> InferState -> Expression -> Result<TypedExpr * InferState, Diagnostic list>)
    (env: TypeEnv) (state: InferState) (expr: Expression) (condition: Expression) (body: Expression) =
    let condition, body = IsSyntax.whileAsIf condition body |> Option.defaultValue (condition, body)
    inferExpr env state condition
    |> Result.bind (fun (typedCondition, afterCondition) ->
        let constrained = addConstraintAt condition.Span typedCondition.Type (TyPrimitive "bool") afterCondition
        inferExpr env constrained body
        |> Result.map (fun (_, next) -> mkTypedExpr expr (TyPrimitive "unit") None None None, next))

/// Whether `iterable`, which a `for` loop walks as `__toSeq(iterable)` (see `inferFor`, and `WorkflowDesugaring` for
/// one in a sequence's block), is walked as the sequence it is, its steps' contexts and all: a sequence, or a type
/// nothing has settled where nothing can require `Iterable` of it (see `readsThroughIterable`), as in a sequence's
/// step. Anything else is read through its `Iterable`. The inference is set aside: the iterable is inferred again as
/// the argument of the call it is read as.
let walksAsSequence
    (inferExpr: TypeEnv -> InferState -> Expression -> Result<TypedExpr * InferState, Diagnostic list>)
    (env: TypeEnv) (state: InferState) (iterable: Expression) =
    match inferExpr env state iterable with
    | Ok (typedIterable, afterIterable) ->
        match Unifier.unalias (resolveSoFar afterIterable typedIterable.Type) with
        | Seqs.SeqType _ -> true
        | TyVar var -> not (readsThroughIterable env afterIterable var)
        | _ -> false
    | Error _ -> true
