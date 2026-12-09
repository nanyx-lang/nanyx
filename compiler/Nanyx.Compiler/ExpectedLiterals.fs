/// The types literals are checked against where what they are written in says what it expects of them (#1798): the
/// value of a def declared at a type, an argument of a function whose parameter's type is known, and, inside those, an
/// element of a list literal expected to be a `list(a)`, the payload of a tag expected to be one of a union's, and the
/// value of an entry of a map literal expected to be a `Map(k, v)`. A literal checked alone is inferred from its items,
/// so `[#n(1)]` is a `list(#n(int))`, which no other list of tags is, lists being invariant: checked against `list(T)`,
/// its items are `T`s, and `#arr([#arr([#n(1)]), #arr([#b(true)])])` is a `T` as declared.
module internal NyxCompiler.ExpectedLiterals

open Parser.Program
open NyxCompiler.InferState

/// `state` with `expected` the type `expr` is checked against.
let expect (expected: Ty) (state: InferState) (expr: Expression) : InferState =
    { state with ExpectedTypes = state.ExpectedTypes |> Map.add expr.Id expected }

/// `state` with `expected`, a function type, the type the lambda `lambda` is checked against: it takes the input that
/// type says, and its result is checked against the type's result (see `InferState.ExpectedLambdaTypes`).
let expectLambda (expected: Ty) (state: InferState) (lambda: Expression) : InferState =
    { state with ExpectedLambdaTypes = state.ExpectedLambdaTypes |> Map.add lambda.Id expected }

/// The function type the lambda `lambda` is checked against, as it was written down, if one is (see `expectLambda`).
let lambdaTypeOf (state: InferState) (lambda: Expression) : Ty option =
    state.ExpectedLambdaTypes |> Map.tryFind lambda.Id

/// `state` with `declared` the type the statement `last`, the last of the block that is a typed def's value, builds
/// (see `InferState.ExpectedBlockResults`).
let expectBlockResult (declared: Ty) (state: InferState) (last: Expression) : InferState =
    { state with ExpectedBlockResults = state.ExpectedBlockResults |> Map.add last.Id declared }

/// The type the statement `expr` builds, if it is the last of the block that is a typed def's value (see
/// `expectBlockResult`).
let blockResultOf (state: InferState) (expr: Expression) : Ty option =
    state.ExpectedBlockResults |> Map.tryFind expr.Id

/// The type `expr` is checked against, as it was written down: the one what it is written in expects of it (see
/// `expect`), or else the one it builds as the last statement of a typed def's block (see `expectBlockResult`).
let expectedOrBlockResultOf (state: InferState) (expr: Expression) : Ty option =
    state.ExpectedTypes |> Map.tryFind expr.Id |> Option.orElse (blockResultOf state expr)

/// `state` with the square-bracket literal that ends `body`, a lambda's, checked against `expected`, the lambda's
/// result: it builds that type, if it is one with a `fromArray` (see `CollectionLiterals`, #1868).
let rec expectLiteralResult (body: Expression) (expected: Ty) (state: InferState) : InferState =
    match body.Kind with
    | Block statements ->
        match SyntaxTree.blockValue statements with
        | Some last -> expectLiteralResult last expected state
        | None -> state
    | _ when (CollectionSyntax.segments body).IsSome -> expect expected state body
    | _ -> state

/// The type `expr` is checked against, as far as `state` has settled it, aliases looked through, if what it is written in
/// expects one, or if it is the last statement of a typed def's block: a literal on the lines under a def's `=` is
/// checked as one on its line is.
let private expectedOf (state: InferState) (expr: Expression) : Ty option =
    expectedOrBlockResultOf state expr |> Option.map (resolveSoFar state >> Unifier.unalias)

/// Whether what `expr` is written in expects a `char` of it (see `CharLiterals`).
let expectsChar (state: InferState) (expr: Expression) : bool =
    match expectedOf state expr with
    | Some Chars.CharType -> true
    | _ -> false

/// Whether what `expr` is written in expects a sequence or an interval of `char`s of it, as of a range (see
/// `InferCalls.inferRange`). `Interval` is an alias, so it is read before aliases are looked through.
let expectsChars (state: InferState) (expr: Expression) : bool =
    let isChar (element: Ty) = match resolveSoFar state element |> Unifier.unalias with Chars.CharType -> true | _ -> false
    match expectedOrBlockResultOf state expr |> Option.map (resolveSoFar state) with
    | Some (TyAlias(name, [ element ], _)) when name = Seqs.intervalTypeName -> isChar element
    | Some expected ->
        match Unifier.unalias expected with
        | Seqs.SeqType element -> isChar element
        | _ -> false
    | None -> false

/// The list expected of `expr`, if one is: as it is written where it is written a list, not as far as `state` has
/// settled it, so that a variable in it that an argument before has bound to that argument's own tags, as `[#start]` binds
/// `a` in `node([#start], [child])` for a `list(a), list(Node(a)) -> Node(a)`, still takes the type of an item given for
/// it, `Node(Msg)` (#3827); else as far as `state` has settled it.
let private expectedList (state: InferState) (expr: Expression) : Ty option =
    match expectedOrBlockResultOf state expr |> Option.map Unifier.unalias with
    | Some (Lists.ListType _ as written) -> Some written
    | _ ->
        match expectedOf state expr with
        | Some (Lists.ListType _ as settled) -> Some settled
        | _ -> None

/// The type the items of the list literal `expr` are checked against: the element type of the list expected of it (see
/// `expectedList`).
let elementOf (state: InferState) (expr: Expression) : Ty option =
    match expectedList state expr with
    | Some (Lists.ListType element) -> Some element
    | _ -> None

/// The type the payload of the tag `name`, at `expr`, is checked against: that of the tag of the union expected there.
let payloadOf (state: InferState) (expr: Expression) (name: string) : Ty option =
    expectedOf state expr |> Option.bind (Unifier.payloadOfTag name)

/// `state` with both sides of the `++` the list literal `expr` that spreads is written as (see
/// `CollectionSyntax.segments`) checked against the list expected of it, if one is: so that a run of items before a
/// spread, `[#d(n), ...hs]`, is a list of the union expected, not of its own tags (#3692).
let intoSpreadRuns (state: InferState) (expr: Expression) : InferState =
    match expr.Kind, expectedList state expr with
    | BinaryOp(_, None, left, right), Some expected when (CollectionSyntax.segments expr).IsSome ->
        expect expected (expect expected state left) right
    | _ -> state

/// `state` with each value of the map literal `expr` checked against the value type of the map expected of it, if
/// `expr` is a map literal and one is.
let intoMapEntries (state: InferState) (expr: Expression) : InferState =
    match expr.Kind, expectedOf state expr with
    | MapSyntax.Call entries, Some (Maps.MapType(_, value)) -> entries |> List.map snd |> List.fold (expect value) state
    | _ -> state

/// The record type expected of the record or tuple literal `expr`, if one is, with its fields.
let expectedRecord (state: InferState) (expr: Expression) : (Ty * Map<string, Ty>) option =
    match expectedOf state expr with
    | Some (TyRecord(fields, _) as ty) -> Some (ty, fields)
    | _ -> None

/// `state` with the value of each field of the record or tuple literal `expr`, `fields`, checked against the type of the field of
/// that name in the record expected of it, if one is: a lambda given for a field of type `[C] a -> b` can call `C`'s
/// members, as one given for a parameter of that type can (see `Contexts.extendEnvForLambdaArgument`).
let intoRecordFields (state: InferState) (expr: Expression) (fields: RecordField list) : InferState =
    match expectedOf state expr with
    | Some (TyRecord(expectedFields, _)) ->
        let positional = fields |> List.choose (function PositionalField value -> Some value | NamedField _ -> None)
        let named = fields |> List.choose (function NamedField(name, value) -> Some (name, value) | PositionalField _ -> None)
        (positional |> List.mapi (fun index value -> TypeResolution.tupleFieldName index, value)) @ named
        |> List.fold (fun state (name, value) ->
            match expectedFields |> Map.tryFind name with
            // What the value is written in may expect a type of it already, as a map literal does of the value of each
            // of its entries, which are pairs: that one is the more exact.
            | Some ty when not (state.ExpectedTypes.ContainsKey value.Id) -> expect ty state value
            | _ -> state) state
    | _ -> state

/// `state` with each of `exprs` that is a lambda checked against `expected`, if that is a function type, as a lambda
/// argument is: it takes the input that type says, and uses its contexts, but its result is only checked where the
/// lambda is, so a result of the wrong type is reported once (see `InferState.ExpectedLambdaTypes`).
let intoLambdas (expected: Ty) (state: InferState) (exprs: Expression list) : InferState =
    match resolveSoFar state expected |> Unifier.unalias with
    | TyFunc(input, _, contexts) ->
        exprs
        |> List.fold (fun state expr ->
            match expr.Kind with
            | Lambda _ ->
                let result, state = freshVar state
                expectLambda (TyFunc(input, result, contexts)) state expr
            | _ -> state) state
    | _ -> state

/// The function type the lambda `expr` is checked against, if what it is written in expects one: a record field's, or the
/// result of a lambda around it (see `InferState.ExpectedLambdaTypes`).
let functionOf (state: InferState) (expr: Expression) : Ty option =
    match lambdaTypeOf state expr |> Option.map (resolveSoFar state >> Unifier.unalias) |> Option.orElse (expectedOf state expr) with
    | Some (TyFunc _ as ty) -> Some ty
    | _ -> None
