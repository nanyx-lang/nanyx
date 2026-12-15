namespace NyxCompiler

open Parser.Program

/// Rewrites of a module's expressions, node by node: the walk itself, and the rewrites that write what inference
/// resolved into the syntax the backend reads.
module internal ExpressionRewrites =
    /// An expression with `visit` applied to every node, inner nodes first: `visit` is given the node as it was
    /// (for its id) and its kind with the children already visited, and returns the node's new kind.
    let mapExpressionKinds (visit: Expression -> ExpressionKind -> ExpressionKind) (expr: Expression) : Expression =
        let rec mapExpr (current: Expression) : Expression =
            { current with Kind = visit current (SyntaxTree.mapChildren mapExpr current).Kind }
        mapExpr expr

    /// Every pipe in an expression that inference resolved to an attached definition (`targets`, by the pipe's
    /// node) written with that definition's name, so the backend calls it: `x \trim` becomes `x \string.trim`. A
    /// hole that calls a derived definition (see `StructuralInstances.callTargets`) is written as a call to it.
    let retargetPipes (targets: Map<NodeId, Identifier>) (expr: Expression) : Expression =
        if targets.IsEmpty then
            expr
        else
            expr
            |> mapExpressionKinds (fun current kind ->
                match kind, targets |> Map.tryFind current.Id with
                | Pipe(value, _, rangeOpt, args), Some target -> Pipe(value, target, rangeOpt, args)
                | FunctionCall(_, rangeOpt, args), Some target -> FunctionCall(target, rangeOpt, args)
                | other, _ -> other)

    /// Every operator in an expression that inference found calls a definition (`calls`, by the operator's node, with
    /// the name it calls) written as that call, so the backend calls it: `x + y` becomes `` `+`(x, y) ``, or
    /// `` Vector.`+`(x, y) ``, and `-x` becomes `negate(x)`. `x != y` calls what `==` does, and becomes
    /// `` not `==`(x, y) ``; the call keeps the operator's node, which is what its types are recorded by, and the
    /// operator's span as its name's. An operator that calls the member of an instance in scope (`instances`, by the
    /// operator's node) calls it through that instance, `` Add(a).`+`(x, y) ``, so that a function that requires
    /// `[Add(a), Add(b)]` calls the right one.
    let callOperators (calls: Map<NodeId, Identifier>) (instances: Map<NodeId, TypeExpr>) (expr: Expression) : Expression =
        if calls.IsEmpty then
            expr
        else
            expr
            |> mapExpressionKinds (fun current kind ->
                let call (callee: Identifier) (opSpan: SourceSpan option) (args: Expression list) =
                    match instances |> Map.tryFind current.Id with
                    | Some instance -> ContextMemberCall(instance, callee, args)
                    | None -> FunctionCall(callee, opSpan, args)
                match kind, calls |> Map.tryFind current.Id with
                | BinaryOp(op, opSpan, left, right), Some callee when op = EqualityOperators.notEquals ->
                    FunctionCall(NotSyntax.builtIn, None, [ { current with Kind = call callee opSpan [ left; right ] } ])
                | BinaryOp(_, opSpan, left, right), Some callee -> call callee opSpan [ left; right ]
                | FunctionCall(_, span, [ operand ]), Some callee -> call callee span [ operand ]
                | other, _ -> other)

    /// Every expression that inference read as another (`readAs`, by the node of the one written) written as that
    /// one: `0` in `x + 0` becomes `zero`, `x ** n` becomes `__pow(x, n)` (see `ArithmeticOperators`), and a call of a
    /// map, `m(k)`, becomes `Map.at(m, k)` (see `Maps`). A call an operator is read as takes the operands as they are
    /// rewritten, since one may be read as another too, and so does a call that a call is read as with the callee
    /// first: the map's lookup takes the call's arguments as they are rewritten. A call that is already what it is read as
    /// keeps its arguments as they are rewritten: `(x ** 2) ** 3`.
    let writeAsRead (readAs: Map<NodeId, Expression>) (expr: Expression) : Expression =
        // Whether `read`, an argument as read, is `arg` as written passed through a call of one argument.
        let wraps (arg: Expression) (read: Expression) =
            match read.Kind with
            | FunctionCall(_, _, [ inner ]) -> inner.Id = arg.Id
            | _ -> false
        // Whether a call's arguments as read are those written, but for at least one passed through a call.
        let wrapsAnArgument (args: Expression list) (readArgs: Expression list) =
            args.Length = readArgs.Length
            && List.exists2 wraps args readArgs
            && List.forall2 (fun (arg: Expression) (read: Expression) -> arg.Id = read.Id || wraps arg read) args readArgs
        // `arg`, rewritten, as it is read: passed through the call it is read as passed through, if it is.
        let rewrapped (arg: Expression) (read: Expression) =
            match read.Kind with
            | FunctionCall(callee, span, [ inner ]) when inner.Id = arg.Id -> { read with Kind = FunctionCall(callee, span, [ arg ]) }
            | _ -> arg
        // A spread in a collection literal (see `CollectionSyntax`) is read as the call that makes a list of it, which
        // takes the operand as it is rewritten.
        let spreadAsRead (spread: Expression) (operand: Expression) =
            match readAs |> Map.tryFind spread.Id with
            | Some { Kind = FunctionCall(callee, span, [ _ ]) } -> FunctionCall(callee, span, [ operand ])
            | _ -> FunctionCall(CollectionSyntax.spread, None, [ operand ])
        // `written`, a literal's items as a list, with each spread in it read.
        let spreadsAsRead (written: Expression) =
            written
            |> mapExpressionKinds (fun node kind ->
                match kind with
                | FunctionCall(name, _, [ operand ]) when name = CollectionSyntax.spread -> spreadAsRead node operand
                | other -> other)
        // The items of `current`, a literal, whose items are rewritten as `kind`: `[a..b]` is a spread of its range as
        // written, though its range is rewritten as the call it is read as (see `CollectionSyntax.LoneRange`).
        let segmentsOf (current: Expression) (kind: ExpressionKind) =
            match current.Kind, kind with
            | CollectionSyntax.LoneRange _, ListExpr [ range ] -> Some [ Choice1Of2 []; Choice2Of2 range ]
            | _ -> CollectionSyntax.segments { current with Kind = kind }
        if readAs.IsEmpty then
            expr
        else
            expr
            |> mapExpressionKinds (fun current kind ->
                match kind, readAs |> Map.tryFind current.Id with
                | FunctionCall(name, _, [ operand ]), _ when name = CollectionSyntax.spread -> spreadAsRead current operand
                // `seq[a..b]` read as the sequence of the range's values (see `InferCalls.inferCall`) takes the range as
                // it is rewritten.
                | CollectionSyntax.Construct(_, _, { Kind = ListExpr [ range ] }), Some { Kind = FunctionCall(callee, span, [ _ ]) } when
                    callee = ForSyntax.sequenceItself ->
                    FunctionCall(callee, span, [ range ])
                // A literal read as the call that builds the type expected of it, or a type variable's through `FromArray`
                // (see `CollectionLiterals.targeted`), takes its items as they are rewritten, in the list of them the call is given, whose spreads are read too.
                | _, Some { Kind = (CollectionSyntax.Construct _ | CollectionSyntax.ThroughFromArray _) & FunctionCall(callee, span, [ { Kind = FunctionCall(arrayOf, arraySpan, [ items ]) } as array ]) }
                    when (segmentsOf current kind).IsSome ->
                    let written = CollectionSyntax.withSegments items (segmentsOf current kind).Value |> spreadsAsRead
                    FunctionCall(callee, span, [ { array with Kind = FunctionCall(arrayOf, arraySpan, [ written ]) } ])
                // A list literal read as the list of its items with its spreads read (see `CollectionLiterals.spreading`)
                // takes its items as they are rewritten, and its spreads are read too. The typed tree can hold that list
                // already, as it does in a top-level def's value, whose spreads are rewritten as they are.
                | BinaryOp(_, _, left, right), Some { Kind = BinaryOp(_, _, readLeft, readRight) } when left.Id = readLeft.Id && right.Id = readRight.Id -> kind
                | _, Some ({ Kind = BinaryOp _ } as read) when (segmentsOf current kind).IsSome ->
                    (CollectionSyntax.withSegments read (segmentsOf current kind).Value |> spreadsAsRead).Kind
                // `a ?? b` is read as a call that takes `b` in a lambda (see `CoalesceOperator`), which keeps its node.
                | CoalesceOperator.Call(left, right), Some { Kind = FunctionCall(callee, span, [ _; Kind (Lambda(parameters, _, takesUnit)) as fallback ]) } ->
                    FunctionCall(callee, span, [ left; { fallback with Kind = Lambda(parameters, right, takesUnit) } ])
                | BinaryOp(_, _, left, right), Some { Kind = FunctionCall(callee, span, [ _; _ ]) } -> FunctionCall(callee, span, [ left; right ])
                // A call read with an argument passed through a call, as a builder's `for` over a map is given the list
                // `Map.toList` makes of it (see `WorkflowMembers.loopOverStore`), keeps its arguments as they are
                // rewritten, the one passed through the call as read.
                | FunctionCall(_, _, args), Some { Kind = FunctionCall(callee, span, readArgs) } when wrapsAnArgument args readArgs ->
                    FunctionCall(callee, span, List.map2 rewrapped args readArgs)
                // So does a pipe read as such a call, as `t \toFloat` of a measured value is read with the value's number
                // (see `MeasuredConversions`): the value piped, and the arguments after it, as they are rewritten.
                | Pipe(value, _, _, args), Some { Kind = FunctionCall(callee, span, readArgs) } when wrapsAnArgument (value :: args) readArgs ->
                    FunctionCall(callee, span, List.map2 rewrapped (value :: args) readArgs)
                // The typed tree can hold the call already, as it does in a top-level def's value: it keeps its arguments
                // as they are rewritten, rather than becoming the call as first read, whose operands are not.
                | FunctionCall(name, _, args), Some { Kind = FunctionCall(callee, _, readArgs) } when name = callee && args.Length = readArgs.Length -> kind
                | FunctionCall(_, _, args), Some { Kind = FunctionCall(callee, span, receiver :: readArgs) } when readArgs.Length = args.Length ->
                    FunctionCall(callee, span, receiver :: args)
                // A call read as one of another callee with the same arguments, as a range of `int`s is read as the
                // counting function's (see `InferCalls.inferRange`), keeps its arguments as they are rewritten.
                | FunctionCall(_, _, args), Some { Kind = FunctionCall(callee, span, readArgs) } when
                    readArgs.Length = args.Length && List.forall2 (fun (arg: Expression) (read: Expression) -> arg.Id = read.Id) args readArgs ->
                    FunctionCall(callee, span, args)
                // A `use` of an instance with a capturing member is read as its code handled (see `ResumingUses`), which
                // is that code as it is rewritten.
                | (UseIn _ | Block _), Some read when ResumingUses.isHandled read -> ResumingUses.rewritten readAs read current kind
                // A call of a record's function field is read as a block that calls it (see `FieldCalls`).
                | FunctionCall(_, _, args), Some read ->
                    match read with
                    | FieldCalls.WithArguments args withArgs -> withArgs
                    | _ -> read.Kind
                | _, Some read -> read.Kind
                | _, None -> kind)

    /// The function that reads a built-in property: the string-length intrinsic, which needs no import, and the
    /// prelude's `list.length`, which every module imports.
    let builtInPropertyFunction (property: BuiltInProperty) : Identifier =
        match property with
        | StringLength -> Intrinsics.stringLength
        | ListLength -> "list.length"

    /// `expr` with each read of a built-in property (`properties`, by the member access's node) written as a call to
    /// the function that reads it, for the backend, which knows only records' fields: `s.length` is
    /// `__nanyx_string_length(s)`.
    let callBuiltInProperties (properties: Map<NodeId, BuiltInProperty>) (expr: Expression) : Expression =
        if properties.IsEmpty then
            expr
        else
            expr
            |> mapExpressionKinds (fun current kind ->
                match kind, properties |> Map.tryFind current.Id with
                | MemberAccess(target, _, rangeOpt), Some property -> FunctionCall(builtInPropertyFunction property, rangeOpt, [ target ])
                | other, _ -> other)

    /// The definitions that the instances synthesized for the calls in `expr` are made of (`instances`, by the call's
    /// node): `float.zero`, `` float.`+` ``, ... for a call in it that is passed a `Num(float)`. A derived instance is
    /// made of its definition and what the instances it is passed are made of.
    let synthesizedMembersIn (instances: Map<NodeId, ContextInstance option list>) (expr: Expression) : string list =
        let found = ResizeArray<string>()
        let rec add (node: NodeId) =
            for instance in instances |> Map.tryFind node |> Option.defaultValue [] do
                match instance |> Option.map ContextInstance.unwrapped with
                | Some (InstanceSynthesized members) -> found.AddRange(List.map snd members)
                | Some (InstanceDerived members) ->
                    for _, definition, at in members do
                        found.Add definition
                        at |> Option.iter add
                | _ -> ()
        expr
        |> mapExpressionKinds (fun current kind ->
            add current.Id
            kind)
        |> ignore
        List.ofSeq found

    /// `expr` with its cells written as the backend reads them (see `CellSyntax`), by what inference found: `state`'s
    /// cells, the names that resolved to them, and the def each `mut` makes. A cell is captured when a lambda other than
    /// a `for` loop's body names it and does not declare it, or the code a `use` of a capturing member handles names it.
    let private writeCellsIn (state: InferState.InferState) (expr: Expression) : Expression =
        let within = SyntaxTree.expressionsWithin expr
        let cellOf (node: Expression) = state.References |> Map.tryFind node.Id |> Option.filter state.Cells.ContainsKey
        let loopBodies = within |> List.choose (fun node -> match node.Kind with ForSyntax.Call(_, loop, _, _) -> Some loop.Id | _ -> None) |> Set.ofList
        let lambdas = within |> List.filter (fun node -> match node.Kind with Lambda _ -> not (loopBodies.Contains node.Id) | _ -> false)
        // A cell passed with `mut x` is a box too, and so is a `mut` parameter, which is given one (see
        // `CellPassingSyntax`).
        let passed =
            within |> List.choose (fun node -> match node.Kind with CellPassingSyntax.Argument cell -> cellOf cell | _ -> None)
        let parameters =
            within |> List.choose cellOf |> List.filter (fun cell -> state.Symbols.[cell].Kind = Parameter)
        // The code a `use` of a capturing member handles is in a function the compiler made (see `ResumingUses`), which
        // may be resumed more than once: a cell it names is a box wherever it is declared, so that each resumption
        // changes the one cell, as it would a reference.
        let handled =
            within |> List.filter ResumingUses.isTying |> List.collect SyntaxTree.expressionsWithin |> List.map _.Id |> Set.ofList
        let captured =
            within
            |> List.choose (fun node -> cellOf node |> Option.map (fun cell -> node, state.Symbols.[cell].Declaration, cell))
            |> List.filter (fun (node, declared, _) ->
                lambdas |> List.exists (fun lambda -> SourceSpan.contains lambda.Span node.Span && not (SourceSpan.contains lambda.Span declared))
                || handled.Contains node.Id)
            |> List.map (fun (_, _, cell) -> cell)
            |> List.append (passed @ parameters)
            |> Set.ofList
        let boxedValues =
            state.DeclarationSymbols
            |> Map.toSeq
            |> Seq.choose (fun ((node, declarer, _), symbol) -> if declarer = DefValue && captured.Contains symbol then Some node else None)
            |> Set.ofSeq
        expr
        |> mapExpressionKinds (fun current kind ->
            match kind with
            | IdentifierExpr _ ->
                match cellOf current with
                | Some cell -> FunctionCall((if captured.Contains cell then CellSyntax.unbox else CellSyntax.read), None, [ Expression.from current kind ])
                | None -> kind
            | AssignSyntax.Call(Kind (FunctionCall(form, _, [ cell ])), value) when form = CellSyntax.unbox -> FunctionCall(CellSyntax.setBox, None, [ cell; value ])
            | AssignSyntax.Call(Kind (FunctionCall(form, _, [ cell ])), value) when form = CellSyntax.read -> FunctionCall(AssignSyntax.builtIn, None, [ cell; value ])
            | MutSyntax.Call value when boxedValues.Contains current.Id -> FunctionCall(CellSyntax.box, None, [ value ])
            // A `mut` a deferred error made a trap, as one outside a `memory` block is, is still boxed, of the cell's type
            // (the node's), so that a lambda that captures the cell is compiled as usual and stops where it is made (#3915).
            | CrashSyntax.Call _ when boxedValues.Contains current.Id -> FunctionCall(CellSyntax.box, None, [ { current with Kind = kind } ])
            // Passing a cell passes its box.
            | CellPassingSyntax.Argument(Kind (FunctionCall(form, _, [ cell ]))) when form = CellSyntax.unbox -> cell.Kind
            | other -> other)

    /// The parameter given to a lambda written without parameters whose type takes one (see `nameIgnoredParameters`).
    let ignoredParameter = "__ignored"

    /// `module'` with each lambda written without parameters, `{ ... }`, that was checked against a type taking an input
    /// other than unit given a parameter it ignores, so that the backend compiles it as taking one: in
    /// `apply { "x" }`, where `apply` takes an `int -> string`, the lambda takes the int. `types` are the types of
    /// `module'`'s expressions as inference left them, and `subst` solves them.
    let nameIgnoredParameters (types: Map<NodeId, Ty>) (subst: Subst) (module': Module) : Module =
        let takesInput (lambda: Expression) =
            match types |> Map.tryFind lambda.Id |> Option.map (Unifier.apply subst >> Unifier.unalias) with
            | Some (TyFunc(input, _, _)) -> Unifier.unalias input <> TyPrimitive "unit"
            | _ -> false
        let rewrite =
            mapExpressionKinds (fun current kind ->
                match kind with
                | Lambda([], body, false) when takesInput current -> Lambda([ (ignoredParameter, None) ], body, false)
                | other -> other)
        module'
        |> List.map (fun item ->
            match item.Kind with
            | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, typeOpt, rewrite value)) }
            | Expr value -> { item with Kind = Expr (rewrite value) }
            | _ -> item)

    /// `module'` with the names lambdas give their contexts written as the backend reads them (see `ContextNames`): a
    /// lambda's body under `context l` starts by keeping each member of `l`'s context in a local, and `use l` loads
    /// those locals as a `use` of a record written out does, `use (log = <the local>)`, or, for an instance of a
    /// parameterised context, as `use Show(show = <the local>)` does. A `use` of a name for a context without members,
    /// such as a `memory` block's `Memory`, loads nothing, so it goes: the type checker has settled whose cells a `mut`
    /// after it makes. So does one that changes nothing (see `InferState.UnchangedLoads`), so that a lambda that loads the
    /// instance its def was given calls the def's members as one that captures them does, known where they are known.
    let writeContextNames (state: InferState.InferState) (module': Module) : Module =
        if state.ContextNames.IsEmpty then
            module'
        else
            let indexed = state.ContextNames |> Map.toList |> List.mapi (fun index (symbol, instance) -> symbol, (index, instance)) |> Map.ofList
            let local index (memberName: Identifier) = $"__context_{index}_{memberName}"
            // The instance `value` loads, where it is a name a lambda gives a context, with that name's members as a
            // record: `Some None` for one without members.
            let loaded (value: Expression) =
                match value.Kind with
                | IdentifierExpr _ ->
                    state.References
                    |> Map.tryFind value.Id
                    |> Option.bind (fun symbol -> indexed |> Map.tryFind symbol)
                    |> Option.map (fun (index, instance) ->
                        match instance.Members with
                        | [] -> None
                        | members ->
                            let fields = members |> List.map (fun (memberName, _) -> NamedField(memberName, Expression.synthetic (IdentifierExpr (local index memberName))))
                            match instance.Instance with
                            // A parameterised context's instance is loaded as `use Show(show = ...)` is, on the name's
                            // node, which the instance is recorded by (see `ContextNames.recordLoad`).
                            | Some _ -> Some { value with Kind = FunctionCall(instance.Context, None, [ Expression.synthetic (RecordExpr fields) ]) }
                            // A context without parameters' instance is loaded as `use Log(log = ...)` is, so that the
                            // backend keys its members by the context, as it does the def's own (#3480). Nodes of their
                            // own: the name's node has the name's type.
                            | None -> Some (Expression.synthetic (FunctionCall(instance.Context, None, [ Expression.synthetic (RecordExpr fields) ]))))
                | _ -> None
            let rewrite =
                mapExpressionKinds (fun current kind ->
                    match kind with
                    | ContextNames(_, body) ->
                        let kept =
                            indexed
                            |> Map.values
                            |> Seq.filter (fun (_, instance) -> instance.Body = current.Id)
                            |> Seq.collect (fun (index, instance) ->
                                instance.Members
                                |> List.map (fun (memberName, _) ->
                                    Statement.synthetic (DefStatement(false, local index memberName, None, Expression.synthetic (IdentifierExpr memberName)))))
                            |> List.ofSeq
                        match body.Kind with
                        | Block statements -> Block(kept @ statements)
                        | _ -> Block(kept @ [ Statement.from body (ExprStatement body) ])
                    | Block statements ->
                        statements
                        |> List.choose (fun statement ->
                            match statement.Kind with
                            | UseStatement value when state.UnchangedLoads.Contains value.Id -> None
                            | UseStatement value ->
                                match loaded value with
                                | Some (Some record) -> Some { statement with Kind = UseStatement record }
                                | Some None -> None
                                | None -> Some statement
                            | _ -> Some statement)
                        |> Block
                    | UseIn(value, body) when state.UnchangedLoads.Contains value.Id -> body.Kind
                    | UseIn(value, body) ->
                        match loaded value with
                        | Some (Some record) -> UseIn(record, body)
                        | Some None -> body.Kind
                        | None -> kind
                    | other -> other)
            module'
            |> List.map (fun item ->
                match item.Kind with
                | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, typeOpt, rewrite value)) }
                | Expr value -> { item with Kind = Expr (rewrite value) }
                | _ -> item)

    /// `module'` with the cells of its definitions written as the backend reads them (see `writeCellsIn`).
    let writeCells (state: InferState.InferState) (module': Module) : Module =
        if state.Cells.IsEmpty then
            module'
        else
            module'
            |> List.map (fun item ->
                match item.Kind with
                | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, typeOpt, writeCellsIn state value)) }
                | Expr value -> { item with Kind = Expr (writeCellsIn state value) }
                | _ -> item)
