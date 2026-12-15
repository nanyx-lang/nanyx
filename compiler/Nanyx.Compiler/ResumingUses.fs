namespace NyxCompiler

open Parser.Program

/// How a `use` of an instance with a capturing member is read (see `Resumes` and the Resuming handlers page of the
/// docs' Deep dives): as the prelude's `__handle` given the handled code in a function of the prompt it runs under,
/// with each capturing member made of its handler by `__resuming`, as the member is called. `use Dice(roll = h) in
/// body` is
///
///     __tying({ __tied ->
///       def __handler_roll = __handler1(__tied, __continuation, h)
///       __handle(__tied, { __prompt -> __handled({ def __member_roll = __resuming1(__prompt, 1, __handler_roll)
///                                                  use Dice(roll = __member_roll) in body }) }) })
///
/// and the statements after a `use` statement are the handled code, so a block with one ends in that call. The handler
/// is closed over what it requires outside the handled code, since it runs there, and the tie makes the continuation
/// it is given require what the handled code does. The type checker is given the
/// instance's member as a function that calls the one made, `{ __a0, __k -> __member_roll(__a0, __retied(__k)) }`, which
/// it checks against the member's declared type: that gives the handler its parameters' types and the answer. The
/// context variable a declaration writes on its continuation stands for what the handled code requires, which only
/// the `use` knows, so the continuation is passed on as one that requires that (`__retied`). Only an instance written out in its `use` is
/// read so, and compiled.
module ResumingUses =
    /// The name of the prompt in the handled code's function, and of the local that holds a `use`'s tie.
    let private prompt = "__prompt"
    let private tied = "__tied"

    /// How many arguments a call of the member `memberName` of `info` passes.
    let private arity (info: TypeDefInfo) (memberName: Identifier) : int option =
        match Unifier.unalias info.Underlying with
        | TyRecord(members, _) ->
            members
            |> Map.tryFind memberName
            |> Option.bind Resumes.calledAs
            |> Option.map (function
                | TyFunc(input, _, _) -> (Resumes.parameters input).Length
                | _ -> 0)
        | _ -> None

    /// The prelude's functions that make the member `memberName` of `info` of its handler and that close the handler,
    /// and how the member resumes: none for a member that isn't a capturing one, or that takes more arguments than
    /// the prelude has functions for.
    let private memberOfHandler (info: TypeDefInfo) (memberName: Identifier) : (Identifier * Identifier * Resumption) option =
        match Resumes.resumption info memberName with
        | Some resumption ->
            match arity info memberName |> Option.bind ResumesSyntax.memberOfHandler, arity info memberName |> Option.bind ResumesSyntax.handlerOf with
            | Some made, Some closed -> Some (made, closed, resumption)
            | _ -> None
        | None -> None

    /// Whether the backend compiles calls of the capturing member `memberName` of `info`, and a `use` that handles
    /// them: it takes no more arguments than the prelude has functions for.
    let isCompiled (info: TypeDefInfo) (memberName: Identifier) : bool = (memberOfHandler info memberName).IsSome

    /// The names of the locals that hold the handler of the member `memberName`, closed, and the member made of it.
    let private handlerOf (memberName: Identifier) = $"__handler_{memberName}"
    let private madeMember (memberName: Identifier) = $"__member_{memberName}"

    /// Whether `value`, the value of the field `memberName` of an instance, is what a capturing member's is read or
    /// compiled as: a function that calls the member made of its handler, or that member.
    let private isMade (memberName: Identifier) (value: Expression) : bool =
        match value.Kind with
        | Lambda(_, { Kind = FunctionCall(called, _, _) }, _) -> called = madeMember memberName
        | IdentifierExpr local -> local = madeMember memberName
        | _ -> false

    /// The call of `callee` with `args` at `origin`, as the parser gives one: several arguments are one tuple, which
    /// the type checker fits to the callee's input as a whole, so that a variable two parameters share is one.
    let private callOf (origin: Expression) (callee: Identifier) (args: Expression list) : Expression =
        let node = Expression.from origin
        match args with
        | [ single ] -> node (FunctionCall(callee, None, [ single ]))
        | several -> node (FunctionCall(callee, None, [ node (TupleExpr several) ]))

    /// `value`, an instance written out, `Dice(roll = h)`, as the type checker reads it where it has a capturing
    /// member: the statements that close each such member's handler, `def __handler_roll = __handler1(__tied, __continuation, h)`, those that
    /// make the member of it under the prompt, `def __member_roll = __resuming1(__prompt, 1, __handler_roll)`, and the
    /// instance with a function that calls it for the member, `{ __a0, __k -> __member_roll(__a0, __retied(__k)) }`. None for
    /// anything else, for an instance with no capturing member, for one read so already, and for one with a capturing
    /// member the backend doesn't compile yet.
    let private made (state: InferState.InferState) (value: Expression) : (Statement list * Statement list * Expression) option =
        match value.Kind with
        | FunctionCall(contextName, span, [ { Kind = RecordExpr fields } as record ]) ->
            state.TypeDefs
            |> Map.tryFind contextName
            |> Option.filter _.IsContext
            |> Option.bind (fun info ->
                let capturing =
                    fields |> List.choose (function NamedField(name, given) when (Resumes.resumption info name).IsSome -> Some (name, given) | _ -> None)
                if capturing.IsEmpty
                   || capturing |> List.exists (fun (name, given) -> isMade name given)
                   || capturing |> List.exists (fun (name, _) -> (memberOfHandler info name).IsNone) then
                    None
                else
                    let through (name: Identifier) (given: Expression) =
                        match memberOfHandler info name, arity info name with
                        | Some (helper, closing, resumption), Some arity ->
                            let node = Expression.from given
                            let closed = callOf given closing [ node (IdentifierExpr tied); node (IdentifierExpr(ResumesSyntax.continuationOf resumption)); given ]
                            let flag = node (LiteralExpr(IntLit(if resumption = Resumption.Never then 0I else 1I)))
                            let call = callOf given helper [ node (IdentifierExpr prompt); flag; node (IdentifierExpr(handlerOf name)) ]
                            let parameters = List.init arity (fun index -> $"__a{index}") @ [ "__k" ]
                            let passed = (List.init arity (fun index -> node (IdentifierExpr $"__a{index}"))) @ [ node (FunctionCall(ResumesSyntax.retied, None, [ node (IdentifierExpr "__k") ])) ]
                            let called = callOf given (madeMember name) passed
                            [ Statement.from closed (DefStatement(false, handlerOf name, None, closed)) ],
                            [ Statement.from call (DefStatement(false, madeMember name, None, call)) ],
                            node (Lambda(parameters |> List.map (fun parameter -> parameter, None), called, false))
                        | _ -> [], [], given
                    let read =
                        fields
                        |> List.map (function
                            | NamedField(name, given) -> (let handlers, members, value = through name given in handlers, members, NamedField(name, value))
                            | field -> [], [], field)
                    Some (
                        read |> List.collect (fun (handlers, _, _) -> handlers),
                        read |> List.collect (fun (_, members, _) -> members),
                        { value with Kind = FunctionCall(contextName, span, [ { record with Kind = RecordExpr(read |> List.map (fun (_, _, field) -> field)) } ]) }
                    ))
        | _ -> None

    /// The call of `__handle` at `origin` with, as the function of its prompt, a block of `members`, the statements
    /// that make each member of its handler, and then `handled` passed through `__handled`.
    let private handle (origin: Expression) (members: Statement list) (handled: Expression) : Statement =
        let node = Expression.from origin
        let passed = node (FunctionCall(ResumesSyntax.handled, None, [ handled ]))
        let block = node (Block(members @ [ Statement.from passed (ExprStatement passed) ]))
        let call = callOf origin ResumesSyntax.handle [ node (IdentifierExpr tied); node (Lambda([ prompt, None ], block, false)) ]
        Statement.from call (ExprStatement call)

    /// The call of `__tying` at `origin` with `statements`, the handlers closed and the call of `__handle`, as the
    /// body of the function of the tie.
    let private tying (origin: Expression) (statements: Statement list) : Expression =
        let node = Expression.from origin
        node (FunctionCall(ResumesSyntax.tying, None, [ node (Lambda([ tied, None ], node (Block statements), false)) ]))

    /// What `expr`, `use value in body`, is read as, if its instance has a capturing member.
    let ofUseIn (state: InferState.InferState) (expr: Expression) (value: Expression) (body: Expression) : Expression option =
        made state value
        |> Option.map (fun (handlers, members, value) ->
            let handled = Expression.from expr (UseIn(value, body))
            { expr with Kind = (tying expr (handlers @ [ handle expr members handled ])).Kind })

    /// What `expr`, a block of `statements`, is read as, if one of them is a `use` of an instance with a capturing
    /// member: the statements before it, then the call that handles those from it on. The handled code is a `use ...
    /// in` of the statements after the `use`: the backend can't yet compile every function written under a `use`
    /// statement (#4123), and this makes some of its own.
    let ofBlock (state: InferState.InferState) (expr: Expression) (statements: Statement list) : Expression option =
        let madeOf (statement: Statement) =
            match statement.Kind with
            | UseStatement value -> made state value
            | _ -> None
        statements
        |> List.tryFindIndex (madeOf >> Option.isSome)
        |> Option.map (fun index ->
            let before, from = List.splitAt index statements
            let handlers, members, value = (madeOf from.Head).Value
            let rest = if from.Tail.IsEmpty then Expression.from expr (TupleExpr []) else Expression.from expr (Block from.Tail)
            let call = tying expr (handlers @ [ handle expr members (Expression.from expr (UseIn(value, rest))) ])
            { expr with Kind = Block(before @ [ Statement.from call (ExprStatement call) ]) })

    /// Whether `expr` is the call of `__tying` that `ofUseIn` and `ofBlock` make, which has a handler and the code it
    /// handles within it.
    let isTying (expr: Expression) : bool =
        match expr.Kind with
        | FunctionCall(name, _, [ { Kind = Lambda _ } ]) -> name = ResumesSyntax.tying
        | _ -> false

    /// Whether `read`, what an expression was read as, is what `ofUseIn` or `ofBlock` gives: a call of `__tying`, or
    /// a block that ends in one.
    let isHandled (read: Expression) : bool =
        match read.Kind with
        | Block statements when not statements.IsEmpty ->
            match (List.last statements).Kind with
            | ExprStatement call -> isTying call
            | _ -> false
        | _ -> isTying read

    /// `written`, a `use ... in` or a block, whose parts have been rewritten since as `kind`, as the backend compiles
    /// what `ofUseIn` or `ofBlock` read it as, `read`: `read` with each part of `kind` in place of what it was, and
    /// each capturing member the local that holds the member made of its handler, which is the member as it is
    /// called, where the type checker was given a function that calls it. The handled code of a `use` statement is a
    /// block made here, which is read as another in turn where it has such a `use` of its own (`readAs`). Rewriting
    /// what this gives gives the same.
    let rec rewritten (readAs: Map<NodeId, Expression>) (read: Expression) (written: Expression) (kind: ExpressionKind) : ExpressionKind =
        let parts = System.Collections.Generic.Dictionary<NodeId, Expression>()
        let rec note (depth: int) (part: Expression) : Expression =
            parts.[part.Id] <- part
            // The fields of an instance are parts too: the instance itself is read as another.
            match part.Kind with
            | FunctionCall(_, _, [ { Kind = RecordExpr _ } as record ]) when depth = 0 -> SyntaxTree.mapChildren (note 1) record |> ignore
            | _ -> ()
            part
        SyntaxTree.mapChildren (note 0) { written with Kind = kind } |> ignore
        let isCompiled (kind: ExpressionKind) =
            match kind with
            | FunctionCall(_, _, [ { Kind = RecordExpr fields } ]) ->
                fields |> List.exists (function NamedField(name, { Kind = IdentifierExpr local }) -> local = madeMember name | _ -> false)
            | _ -> false
        let compiled (node: Expression) (kind: ExpressionKind) =
            match kind, parts.TryGetValue node.Id, readAs |> Map.tryFind node.Id with
            | instance, _, _ when isCompiled instance -> instance
            | _, (true, part), _ -> part.Kind
            | _, _, Some inner when node.Id <> read.Id && isHandled inner -> rewritten readAs inner node kind
            | Lambda(_, { Kind = FunctionCall(called, _, _) }, _), _, _ when called.StartsWith(madeMember "") -> IdentifierExpr called
            | other, _, _ -> other
        let rec map (node: Expression) : Expression = { node with Kind = compiled node (SyntaxTree.mapChildren map node).Kind }
        (map read).Kind
