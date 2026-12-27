/// Lambda lifting. A lambda that appears as a value, with parameters or none, (a call or pipe argument, the right-hand
/// side of a local `def`, ...) becomes a top-level function `<owner>$lambdaN` (see `Nanyx.MadeFunctions`), numbered within the definition it is written in, and the expression becomes a reference
/// to that name, so the rest of the backend only ever meets lambdas as definitions. A lambda that captures
/// variables of its enclosing function is lifted too: what it captures travels in its closure block (see `lift`).
module internal Transpiler.Wasm.LambdaLifting

open NyxCompiler
open Parser.Program
open Transpiler.Wasm.Identifiers

/// `expr` with every reference to the local function `from` redirected to its lifted form `to'`: a call
/// becomes a direct call that passes the environment on, and a use as a value is the environment itself
/// (the closure block). It is given a body already lifted, so it meets no `except` and no `use ... in`, and the
/// `use`s it meets load only locals.
let rec private redirectSelfReferences (from: string) (to': string) (expr: Expression) : Expression =
    let recur = redirectSelfReferences from to'
    let rebuild kind = { expr with Kind = kind }
    match expr.Kind with
    | IdentifierExpr name when name = from -> rebuild (IdentifierExpr ClosureSyntax.envParameter)
    | FunctionCall(name, range, args) when name = from ->
        rebuild (FunctionCall(to', range, [ Expression.from expr (TupleExpr (Expression.from expr (IdentifierExpr ClosureSyntax.envParameter) :: (SyntaxTree.flattenCallArgs args |> List.map recur))) ]))
    | Pipe(value, name, range, args) when name = from ->
        recur (rebuild (FunctionCall(name, range, pipeCallArguments value args)))
    | _ -> SyntaxTree.mapChildren recur expr

/// Where a lifted function came from: the top-level def it was written in, its local name there if it
/// was a `rec` def, and the names of the variables it captures, in the order they sit in its environment.
/// A lambda lifted from a call's argument also keeps the lambda as written, to find its type in the owner's. `Lambda`
/// is the lambda as written for any lifted function, whose node the type checker typed. `Local` is the local def it is
/// the value of, if it is one.
type LiftedOrigin =
    { Owner: string; LocalName: string option; Captured: string list; Source: Expression option; Lambda: Expression; Local: LocalDefinition option }

/// A local def whose value is a lambda: its name, and where its `def` statement is written.
and LocalDefinition = { Name: string; Statement: SourceSpan }

/// The lambdas, as written, that lifting took out of the definition `owner`, of those `origins` gives.
let liftedFrom (origins: Map<string, LiftedOrigin>) (owner: string) : Expression list =
    origins |> Map.values |> Seq.filter (fun origin -> origin.Owner = owner) |> Seq.map _.Lambda |> List.ofSeq

/// `ty` with the type parameters of a context replaced by the arguments of one of its instances.
let rec private substituteTypeParameters (arguments: Map<string, TypeExpr>) (ty: TypeExpr) : TypeExpr =
    let recur = substituteTypeParameters arguments
    match ty.Kind with
    | TypeName name
    | TypeVar name when arguments.ContainsKey name -> arguments.[name]
    | TypeFunc(input, output) -> { ty with Kind = TypeFunc(recur input, recur output) }
    | TypeTuple items -> { ty with Kind = TypeTuple(items |> List.map recur) }
    | TypeApply(name, items) -> { ty with Kind = TypeApply(name, items |> List.map recur) }
    | _ -> ty

/// A lambda bound to a context member, with each parameter it leaves unannotated given the type the member
/// declares for it, so the lifted function knows its parameters' types (a string to interpolate, say).
let private annotateFromMemberType (memberType: TypeExpr option) (args: (string * TypeExpr option) list) =
    let declared =
        match memberType with
        | Some (Kind (TypeFunc(Kind (TypeTuple items), _))) when items.Length = args.Length -> items
        | Some (Kind (TypeFunc(input, _))) when args.Length = 1 -> [ input ]
        | _ -> []
    if declared.IsEmpty then args
    else List.map2 (fun (name, annotation) ty -> name, Some (annotation |> Option.defaultValue ty)) args declared

/// What lifting a definition reads of the rest of the program, each read with its answer kept (see `LiftedBefore`).
type private LiftRead =
    /// How many names the definition's owner had made before it.
    | NamesMade of owner: string
    /// The number of parameters of the top-level function of this name.
    | Arity of string
    /// Whether a top-level definition has this name.
    | Named of string
    /// The fields of the top-level record value of this name.
    | RecordValue of string
    /// The type parameters and members of the record type of this name.
    | RecordType of string
    /// The type of the member of this name of any record type that has one.
    | MemberOfAny of string
    | UseContext of NodeId
    /// The members of the plain context of this name that have a version that waits.
    | WaitingMembers of string
    | MemberCaptures of string
    | RequiresContexts of string
    | PassedMembers of LocalDefinition option * Expression

/// What lifting a definition did, in order: a function it lifted out, or a wrapper it asked for, which may be made
/// already.
type private LiftEvent =
    | LiftedOut of name: string * TopLevelItem * LiftedOrigin
    | WrapperAsked of string

/// A definition as it was last lifted, kept with the definition for as long as its module's check is: what lifting it
/// read, the definition lifted, what it did, the names it made, and what it noted of the `use`s it left behind. A build
/// that lifts the same definition, the same object, reads the same again, and where each answer is the same takes the
/// rest as it is, so the definitions of a module no build checked again are the same objects from build to build, with
/// the ids their nodes had (see Step 4.3.2, in The compiler's architecture).
type private LiftedBefore =
    { Reads: (LiftRead * obj) list
      Item: TopLevelItem
      Events: LiftEvent list
      Made: string list
      NamesMade: int
      UseKeys: (string * ContextMemberKey) list
      BindingContexts: (string * string) list
      PassesMembers: bool }

let private liftedBefore = System.Runtime.CompilerServices.ConditionalWeakTable<TopLevelItem, LiftedBefore>()

/// The wrapper of each top-level function made so far, by its name and number of parameters, which are all it is made
/// of: the same object at each build.
let private wrapperItems = System.Collections.Concurrent.ConcurrentDictionary<struct (string * int), TopLevelItem>()

/// How many definitions this thread's lifting took as they were last lifted, and how many it lifted, for the tests.
[<Sealed; AbstractClass>]
type internal LiftCounts private () =
    [<System.ThreadStatic; DefaultValue>]
    static val mutable private kept: int
    [<System.ThreadStatic; DefaultValue>]
    static val mutable private afresh: int
    static member Kept with get () = LiftCounts.kept and set (value: int) = LiftCounts.kept <- value
    static member Afresh with get () = LiftCounts.afresh and set (value: int) = LiftCounts.afresh <- value

/// Closure conversion. Every function value is a closure block: a tuple of the function's table slot
/// followed by the values it captures. A lifted function takes that block as its first parameter,
/// `__env`, and starts by binding each captured name to the matching field; a call through a value
/// passes the block as the environment and calls the slot it holds. A top-level function used as a
/// value gets a wrapper that takes and ignores an environment, and so does a foreign function, whose number of
/// parameters `externArities` gives, as it is not among the module's definitions. Lifts the lambdas of a module into
/// top-level definitions appended at the end, and returns where each came from (lifting runs after
/// type checking, so the backend uses that to find the types of parameters and captures) and the
/// wrapper made for each top-level function used as a value.
///
/// A context member is a function value too. Each binding of a `use` is evaluated into a local of its
/// own, `__use_<key>_N`, and the statement is left as `use (<key> = __use_<key>_N, ...)`, so a binding
/// can be any function-valued expression: a lambda (which may capture), a top-level function, a
/// parameter or local. The top-level functions that can stand in for a context member when nothing in
/// scope supplies one (the ambient instance, like the runtime's `Console`) get wrappers up front, as do
/// `synthesized`, the top-level functions an instance the compiler builds from attached definitions is made of.
///
/// `memberCaptures` gives, for each definition that requires contexts, the keys of its context members, which come in
/// parameters of their own. A lambda lifted out of it captures those it may call, as it captures a local, so that it
/// can call the members and pass them on to what it calls (see `withMembers`); `requiresContexts` says which functions
/// are passed members. It captures the locals the members of each `use` in scope are evaluated into as well, those it
/// may call, and loads them again with a `use` of its own, and so the members of the parameterised contexts a lambda
/// around it is passed. But it captures none of the members `passedMembers` gives for it, by key: those of the
/// contexts its type requires, and of those a local function requires, which each call passes it instead.
///
/// `useContexts` is the instance of a parameterised context each `use` loads, by the node of its value (see
/// `TypedModule.UseContexts`): its members are keyed by it, and read from the value one by one. A `use` left behind
/// binds such a member by its key's text, and the key of each such name is returned too. So is the plain context each
/// local a `use` binding is evaluated into binds a member of, where the `use` names it (`use Proc(...)`), by the local's
/// name: two plain contexts may have members of the same name. A member that `waitingMembers` says has a version that
/// waits (see `WaitingMember`), by its plain context's name, is bound by that key too, to a local of its own whose value
/// is the binding's marked to be lowered as that version (`ClosureSyntax.waitingOf`).
let lift (waitingMembers: Map<string, Set<string>>) (externArities: Map<string, int>) (synthesized: Set<string>) (memberCaptures: Map<string, ContextMemberKey list>) (requiresContexts: string -> bool) (passedMembers: LocalDefinition option -> Expression -> Set<ContextMemberKey>) (useContexts: Map<NodeId, TypeExpr>) (ambientDefinitions: string list) (module': Module) : Module * Map<string, LiftedOrigin> * Map<string, string> * Map<string, ContextMemberKey> * Map<string, string> =
    let lifted = System.Collections.Generic.List<TopLevelItem>()
    let origins = System.Collections.Generic.Dictionary<string, LiftedOrigin>()
    let wrappers = System.Collections.Generic.Dictionary<string, string>()
    let useKeys = System.Collections.Generic.Dictionary<string, ContextMemberKey>()
    // The plain context each local a `use` binding is evaluated into binds a member of, where the `use` names it.
    let bindingContexts = System.Collections.Generic.Dictionary<string, string>()
    let mutable owner = ""
    // The context members of `owner`: the name each is captured by, and its key.
    let mutable ownerMembers: (string * ContextMemberKey) list = []
    // The context members the `use`s in scope load: each local a binding is evaluated into, with the keys the
    // member is in scope by (its own, and its name), oldest first.
    let mutable useMembers: (string * ContextMemberKey list) list = []
    // What lifting the definition in hand has read, done, made and noted so far (see `LiftedBefore`).
    let reads = ResizeArray<LiftRead * obj>()
    let events = ResizeArray<LiftEvent>()
    let madeHere = ResizeArray<string>()
    let useKeysHere = ResizeArray<string * ContextMemberKey>()
    let bindingContextsHere = ResizeArray<string * string>()
    // How many names each owner has made so far: what lifting names (`<owner>$lambda0`, `<owner>$rec0_go`) and
    // the locals it binds are numbered within the definition they come from, so that a name doesn't depend on the rest of
    // the program and an edit elsewhere renames nothing here (see `EmitCache`).
    let counters = System.Collections.Generic.Dictionary<string, int>()
    let next () =
        let number =
            match counters.TryGetValue owner with
            | true, number -> number
            | false, _ -> 0
        counters[owner] <- number + 1
        number
    // A top-level name made with the owner's next number. Two owners' names could still spell the same as WebAssembly
    // identifiers (`a_b$lambda0` is owner `a_b`'s and, by sanitizing, owner `a.b`'s), so a name already made takes the
    // number after.
    let made = System.Collections.Generic.HashSet<string>()
    let rec fresh (name: int -> string) =
        let candidate = name (next ())
        if made.Add(sanitizeIdentifier candidate) then
            madeHere.Add(sanitizeIdentifier candidate)
            candidate
        else fresh name
    // Whether some lambda is passed the members of contexts where it is called, which may be the ambient instance's.
    let mutable passesMembers = false

    // Every top-level function, with its number of parameters, the foreign functions (`externArities`) among them. One of
    // none (`{ ... }`) is a function too: its name, written on its own, is the function as a value, never a call (#182).
    let topLevelArities =
        module'
        |> List.choose (function
            | Kind (Def (ValueDef(_, name, _, Kind (Lambda(args, _, _))))) -> Some (name, args.Length)
            | _ -> None)
        |> Map.ofList
        |> Map.fold (fun arities name arity -> arities |> Map.add name arity) externArities
    let topLevelFunctions = topLevelArities |> Map.filter (fun _ arity -> arity > 0)

    // The name of every top-level definition.
    let topLevelNames =
        module'
        |> List.choose (function
            | Kind (Def (ValueDef(_, name, _, _))) -> Some name
            | _ -> None)
        |> Set.ofList

    // Every top-level record value, by name, for `use ctx` where `ctx` is one of them.
    let topLevelRecords =
        module'
        |> List.choose (function
            | Kind (Def (ValueDef(_, name, _, Kind (RecordExpr fields)))) -> Some (name, fields)
            | _ -> None)
        |> Map.ofList

    /// The type parameters and member types of every record type, by name: contexts are declared as
    /// records, with or without the `context` modifier.
    let recordTypes =
        module'
        |> List.choose (function
            | Kind (Def (TypeDef(name, _, parameters, Kind (TypeRecord fields)))) ->
                let members =
                    fields
                    |> List.choose (function
                        | TypeField(fieldName, _, typeOpt, _) -> typeOpt |> Option.map (fun ty -> fieldName, ty)
                        | TypeFieldAttribute _ -> None)
                    |> Map.ofList
                Some (name, (parameters |> List.map fst, members))
            | _ -> None)
        |> Map.ofList

    /// What `read` reads now.
    let answer (read: LiftRead) : obj =
        match read with
        | NamesMade owner -> box (match counters.TryGetValue owner with | true, number -> number | false, _ -> 0)
        | Arity name -> box (topLevelArities |> Map.tryFind name)
        | Named name -> box (topLevelNames.Contains name)
        | RecordValue name -> box (topLevelRecords |> Map.tryFind name)
        | RecordType name -> box (recordTypes |> Map.tryFind name)
        | MemberOfAny memberName -> box (recordTypes |> Map.toSeq |> Seq.tryPick (fun (_, (_, members)) -> members |> Map.tryFind memberName))
        | UseContext node -> box (useContexts |> Map.tryFind node)
        | WaitingMembers context -> box (waitingMembers |> Map.tryFind context)
        | MemberCaptures name -> box (memberCaptures |> Map.tryFind name)
        | RequiresContexts name -> box (requiresContexts name)
        | PassedMembers(local, lambda) -> box (passedMembers local lambda)
    /// `read`, written down with its answer.
    let ask (read: LiftRead) : 'answer =
        let answer = answer read
        reads.Add((read, answer))
        unbox<'answer> answer
    let arityOf (name: string) : int option = ask (Arity name)
    let recordValue (name: string) : RecordField list option = ask (RecordValue name)
    let recordType (name: string) : (string list * Map<string, TypeExpr>) option = ask (RecordType name)
    let useContext (node: NodeId) : TypeExpr option = ask (UseContext node)
    let requiresContexts (name: string) : bool = ask (RequiresContexts name)
    let passedMembers (local: LocalDefinition option) (lambda: Expression) : Set<ContextMemberKey> = ask (PassedMembers(local, lambda))

    /// The type a context declares for a member: of the named context (with its type parameters bound
    /// to the instance's arguments), or of any record type with such a member when the context is not named.
    let memberType (contextType: TypeExpr option) (memberName: string) : TypeExpr option =
        match contextType with
        | Some (Kind (TypeName name)) ->
            recordType name |> Option.bind (fun (_, members) -> members |> Map.tryFind memberName)
        | Some (Kind (TypeApply(name, arguments))) ->
            recordType name
            |> Option.bind (fun (parameters, members) ->
                members
                |> Map.tryFind memberName
                |> Option.map (fun ty ->
                    if parameters.Length = arguments.Length then
                        substituteTypeParameters (List.zip parameters arguments |> Map.ofList) ty
                    else ty))
        | _ -> ask (MemberOfAny memberName)

    /// The wrapper that lets the top-level function `name` be called as a function value.
    let wrapperOf (name: string) =
        events.Add(WrapperAsked name)
        match wrappers.TryGetValue name with
        | true, existing -> existing
        | _ ->
            let wrapperName = Nanyx.MadeFunctions.wrapper name
            let wrapper =
                wrapperItems.GetOrAdd(struct (name, topLevelArities.[name]), fun (struct (name, arity)) ->
                    let parameters = [ for index in 1 .. arity -> $"__arg{index}" ]
                    let arguments =
                        match parameters with
                        | [] -> []
                        | _ -> [ Expression.synthetic (TupleExpr (parameters |> List.map (fun p -> Expression.synthetic (IdentifierExpr p)))) ]
                    let call = Expression.synthetic (FunctionCall(name, None, arguments))
                    TopLevelItem.synthetic (Def (ValueDef(false, wrapperName, None, Expression.synthetic (Lambda((ClosureSyntax.envParameter, None) :: (parameters |> List.map (fun p -> p, None)), call, false))))))
            lifted.Add wrapper
            wrappers.[name] <- wrapperName
            wrapperName

    /// The name a `use` left behind binds the member of `key` by: a named member's name, or a context's member's key's
    /// text, noted in `useKeys`.
    let fieldName (key: ContextMemberKey) =
        match key with
        | NamedMember name -> name
        | PlainMember _
        | InstanceMember _
        | WaitingMember _ ->
            let name = ContextMemberKey.text key
            useKeys.[name] <- key
            useKeysHere.Add((name, key))
            name

    /// The function `lambda` lifted out under `name`, with where it came from.
    let liftedOut (name: string) (lambda: Expression) (origin: LiftedOrigin) =
        let item = TopLevelItem.synthetic (Def (ValueDef(false, name, None, lambda)))
        lifted.Add item
        origins.[name] <- origin
        events.Add(LiftedOut(name, item, origin))

    /// Notes that `local`, which a `use` binding is evaluated into, binds a member of the plain context `context`.
    let bindsContext (local: string) (context: string) =
        bindingContexts.[local] <- context
        bindingContextsHere.Add((local, context))

    /// `captured` with the context members of `owner` and of the `use`s in scope that `body` may call after it, those it
    /// does not capture already. `body` may call a member when it names it (as a call, a value or an operator, by its
    /// key or its own name), names a function that requires contexts, or makes a closure that captures it. The names are
    /// read from `written`, the body as written, with the lambdas in it, so that a member one of them is passed where it
    /// is called is among them, and from `body`, the body lifted. The members of the keys in `passed`, which each call
    /// passes the lambda (see `passedMembers`), are not among them.
    let withMembers (passed: Set<ContextMemberKey>) (written: Expression) (body: Expression) (captured: string list) =
        let memberName = ContextMemberKey.memberName
        let mentioned =
            SyntaxTree.expressionsWithin written @ SyntaxTree.expressionsWithin body
            |> List.choose (fun expr ->
                match expr.Kind with
                | IdentifierExpr name
                | FunctionCall(name, _, _)
                | Pipe(_, name, _, _)
                | BinaryOp(name, _, _, _)
                | ContextMemberCall(_, name, _)
                | ContextMemberAccess(_, name) -> Some name
                | _ -> None)
            |> Set.ofList
        let callsContexts = mentioned |> Set.exists requiresContexts
        let usedMembers =
            useMembers
            |> List.filter (fun (local, keys) ->
                callsContexts
                || mentioned.Contains local
                || keys
                   |> List.exists (function
                       | NamedMember name
                       | PlainMember(_, name)
                       | WaitingMember(_, name) -> mentioned.Contains name
                       | InstanceMember _ -> false))
            |> List.filter (fun (_, keys) -> not (keys |> List.exists passed.Contains))
            |> List.map fst
        let ownerMembers =
            ownerMembers
            |> List.filter (fun (_, key) -> not (passed.Contains key) && (callsContexts || mentioned.Contains (memberName key)))
            |> List.map fst
        captured @ (ownerMembers @ usedMembers |> List.filter (fun name -> not (List.contains name captured)))

    /// The closure block for the lifted function `liftedName` over the given captured names, standing in for `origin`.
    let closureOf (origin: Expression) (liftedName: string) (captured: string list) =
        ClosureSyntax.make origin liftedName (captured |> List.map (fun name -> Expression.synthetic (IdentifierExpr name)))

    /// The lifted function's lambda: the environment parameter first, then the captured names bound
    /// from the environment's fields ahead of the original body, and the members of the `use`s in scope loaded
    /// again from their captured locals. It is reported where `lambda` was written.
    let liftedLambda (local: LocalDefinition option) (lambda: Expression) (args: (string * TypeExpr option) list) (captured: string list) (body: Expression) =
        let passed = passedMembers local lambda
        // A member the lambda is passed is found by its name too, so a `use` around it of the same context at other
        // type arguments doesn't bind that name over it (#2570).
        let passedNames =
            passed |> Seq.choose (function InstanceMember(_, memberName) -> Some memberName | NamedMember _ | PlainMember _ | WaitingMember _ -> None) |> Set.ofSeq
        let rebound (key: ContextMemberKey) =
            not (passed.Contains key)
            && (match key with NamedMember name -> not (passedNames.Contains name) | PlainMember _ | WaitingMember _ | InstanceMember _ -> true)
        let useBinding =
            useMembers
            |> List.filter (fun (local, _) -> List.contains local captured)
            |> List.collect (fun (local, keys) ->
                keys |> List.filter rebound |> List.map (fun key -> NamedField(fieldName key, Expression.synthetic (IdentifierExpr local))))
            |> function
                | [] -> []
                | fields -> [ Statement.synthetic (UseStatement(Expression.synthetic (RecordExpr fields))) ]
        let captureBindings =
            (captured
             |> List.mapi (fun index name ->
                 Statement.synthetic (DefStatement(false, name, None, Expression.synthetic (MemberAccess(Expression.synthetic (IdentifierExpr ClosureSyntax.envParameter), string (index + 1), None))))))
            @ useBinding
        let bodyWithCaptures =
            match captureBindings, body.Kind with
            | [], _ -> body
            | _, Block statements -> { body with Kind = Block (captureBindings @ statements) }
            | _, _ -> Expression.from body (Block (captureBindings @ [ Statement.from body (ExprStatement body) ]))
        Expression.from lambda (Lambda((ClosureSyntax.envParameter, None) :: args, bodyWithCaptures, false))

    // `scope` is every name the enclosing function binds; a lambda referring to one of them captures it.
    let rec liftExpr (scope: Set<string>) (expr: Expression) : Expression =
        let recur = liftExpr scope
        let rebuild kind = { expr with Kind = kind }
        match expr.Kind with
        // A `for` loop's lambda is inlined as the loop body by the backend, never lifted; lift inside it.
        | ForSyntax.Call(iterables, lambda, args, body) ->
            let innerScope = Set.union (args |> List.map fst |> Set.ofList) (LambdaCaptures.boundNames body |> Set.ofList)
            rebuild (FunctionCall(ForSyntax.builtIn, None, List.map recur iterables @ [ { lambda with Kind = Lambda(args, liftExpr (Set.union scope innerScope) body, false) } ]))
        | Lambda(args, body, _) -> liftLambda scope None expr args body
        // A top-level function used as a value: a closure over a wrapper that takes an environment.
        | IdentifierExpr name when not (scope.Contains name) && (arityOf name).IsSome ->
            closureOf expr (wrapperOf name) []
        | Block statements ->
            // The records defined in this block, for `use ctx` where `ctx` is one of them.
            let localRecords =
                statements
                |> List.choose (function
                    | Kind (DefStatement(_, name, _, Kind (RecordExpr fields))) -> Some (name, fields)
                    | _ -> None)
                |> Map.ofList
            // Each of them a `use` below loads, with the instance it is if it is one of a parameterised context.
            let usedRecords =
                statements
                |> List.choose (function
                    | Kind (UseStatement(Kind (IdentifierExpr name) as value)) when localRecords.ContainsKey name ->
                        Some (name, useContext value.Id)
                    | _ -> None)
                |> Map.ofList
            // A lambda bound to a context member takes the types of its parameters from the member's declared type.
            let liftMember contextType memberName (value: Expression) =
                match value.Kind with
                | Lambda(args, body, _) -> liftLambda scope None value (annotateFromMemberType (memberType contextType memberName) args) body
                | _ -> recur value
            // What a `use` in the block loads is in scope until the block ends.
            let outerUseMembers = useMembers
            let leavingScope statements =
                useMembers <- outerUseMembers
                statements
            statements
            |> List.collect (fun statement ->
                let keep kind = { statement with Kind = kind }
                match statement.Kind with
                // `rec name = { ... }`: a local function that calls itself. It is lifted under a fresh
                // name with its self-references redirected there (a self-call passes the environment on),
                // and the local is bound to its closure.
                | DefStatement(isExport, name, _, Kind (RecSyntax.Call (Kind (Lambda(args, body, _)) as lambda))) when not args.IsEmpty ->
                    let liftedName = fresh (fun number -> Nanyx.MadeFunctions.recursive owner number name)
                    let parameterNames = args |> List.map fst |> Set.ofList
                    let innerScope = Set.union parameterNames (LambdaCaptures.boundNames body |> Set.ofList) |> Set.add name
                    let liftedBody = liftExpr (Set.union scope innerScope) body |> redirectSelfReferences name liftedName
                    let local = Some { Name = name; Statement = statement.Span }
                    let captured =
                        LambdaCaptures.capturedFrom scope (parameterNames |> Set.add name |> Set.add liftedName) (innerScope |> Set.add liftedName |> Set.add ClosureSyntax.envParameter) liftedBody
                        |> withMembers (passedMembers local lambda) body liftedBody
                    liftedOut liftedName (liftedLambda local lambda args captured liftedBody) { Owner = owner; LocalName = Some name; Captured = captured; Source = None; Lambda = lambda; Local = local }
                    [ keep (DefStatement(isExport, name, None, closureOf lambda liftedName captured)) ]
                | DefStatement(isExport, name, typeOpt, Kind (RecSyntax.Call rhs)) ->
                    [ keep (DefStatement(isExport, name, typeOpt, recur rhs)) ]
                // A record a `use` binds below: its fields are context members.
                | DefStatement(isExport, name, typeOpt, (Kind (RecordExpr fields) as record)) when usedRecords.ContainsKey name ->
                    let fields =
                        fields
                        |> List.map (function
                            | NamedField(memberName, value) -> NamedField(memberName, liftMember usedRecords.[name] memberName value)
                            | PositionalField value -> PositionalField(recur value))
                    [ keep (DefStatement(isExport, name, typeOpt, { record with Kind = RecordExpr fields })) ]
                // A local function: the lifted function knows which (see `LiftedOrigin.Local`).
                | DefStatement(isExport, name, typeOpt, (Kind (Lambda(args, body, _)) as lambda)) ->
                    [ keep (DefStatement(isExport, name, typeOpt, liftLambda scope (Some { Name = name; Statement = statement.Span }) lambda args body)) ]
                | DefStatement(isExport, name, typeOpt, rhs) -> [ keep (DefStatement(isExport, name, typeOpt, recur rhs)) ]
                | ExprStatement value -> [ keep (ExprStatement(recur value)) ]
                | UseStatement value ->
                    let namedFields (fields: RecordField list) =
                        fields |> List.choose (function NamedField(name, value) -> Some (name, value) | PositionalField _ -> None)
                    let instance = useContext value.Id
                    // Each member of `instance`, read from `instanceValue`.
                    let membersOf (instanceValue: Expression) =
                        match instance with
                        | Some (Kind (TypeApply(contextName, _))) ->
                            recordType contextName
                            |> Option.map (fun (_, members) -> members.Keys |> List.ofSeq)
                            |> Option.defaultValue []
                            |> List.map (fun name -> name, Expression.from value (MemberAccess(instanceValue, name, None)))
                        | _ -> []
                    // Each of `fields`, read from `record`.
                    let fieldsOf (record: Expression) (fields: RecordField list) =
                        namedFields fields
                        |> List.map (fun (name, _) -> name, Expression.from value (MemberAccess(record, name, None)))
                    let evaluated, contextType, bindings =
                        match value.Kind with
                        | RecordExpr fields -> [], None, namedFields fields
                        // A parameterised context's instance is the one the type checker settled, `Emit(int)` for
                        // `use Emit(emit = ...)`, whose type arguments the `use` leaves to the rest of the def (#2550).
                        // One still open, `Emit(b)` in a def generic in `b`, is evaluated as any other instance is, below,
                        // but for one whose members are all names, as `use o` of an instance a lambda names is written
                        // (see `ExpressionRewrites.writeContextNames`): its members are bound to them as they are.
                        | FunctionCall(contextName, _, [ Kind (RecordExpr fields) ]) when
                            instance |> Option.forall (TypeExpr.variablesOf >> List.isEmpty)
                            || fields |> List.forall (function NamedField(_, Kind (IdentifierExpr _)) -> true | _ -> false) ->
                            [], instance |> Option.orElse (Some (TypeExpr.synthetic (TypeName contextName))), namedFields fields
                        | IdentifierExpr recordName when localRecords.ContainsKey recordName ->
                            [], instance, fieldsOf (Expression.from value (IdentifierExpr recordName)) localRecords.[recordName]
                        // A top-level record of a plain context (one of a parameterised context is read below): read
                        // from `value` itself, which has the record's type, as a top-level value is evaluated by it.
                        | IdentifierExpr recordName when instance.IsNone && not (scope.Contains recordName) && (recordValue recordName).IsSome ->
                            [], None, fieldsOf value (recordValue recordName).Value
                        | IdentifierExpr _ -> [], instance, membersOf value
                        // Any other instance is evaluated once, into a local its members are read from.
                        | _ when instance.IsSome ->
                            let local = $"__use_instance_{next ()}"
                            [ Statement.from value (DefStatement(false, local, None, recur value)) ], instance, membersOf (Expression.from value (IdentifierExpr local))
                        | _ -> [], None, []
                    // An instance with no members, such as the prelude's `use Memory()` or a capability's `use Tx(())`,
                    // binds nothing at run time (#3132).
                    let noMembers =
                        match value.Kind with
                        | RecordExpr []
                        | FunctionCall(_, _, [])
                        | FunctionCall(_, _, [ Kind (RecordExpr []) ])
                        | FunctionCall(_, _, [ Kind UnitExpr ]) -> true
                        | _ -> false
                    if bindings.IsEmpty && noMembers then []
                    elif bindings.IsEmpty then [ statement ]
                    else
                        let locals =
                            bindings
                            |> List.map (fun (memberName, value) ->
                                let key = contextMemberKey contextType memberName
                                let local = $"__use_{sanitizeIdentifier (ContextMemberKey.text key)}_{next ()}"
                                match contextType with
                                | Some (Kind (TypeName contextName)) -> bindsContext local contextName
                                | _ -> ()
                                memberName, key, local, liftMember contextType memberName value)
                        // A member of a plain context with a version that waits is bound to that version too.
                        let locals =
                            locals
                            |> List.collect (fun (memberName, key, local, value) ->
                                match contextType with
                                | Some (Kind (TypeName contextName)) when (ask (WaitingMembers contextName): Set<string> option) |> Option.exists (Set.contains memberName) ->
                                    let waitingKey = ContextMemberKey.waiting key |> Option.defaultValue (WaitingMember(contextName, memberName))
                                    let waitingLocal = $"__use_{sanitizeIdentifier (ContextMemberKey.text waitingKey)}_{next ()}"
                                    bindsContext waitingLocal contextName
                                    [ memberName, key, local, value; memberName, waitingKey, waitingLocal, ClosureSyntax.waitingOf value ]
                                | _ -> [ memberName, key, local, value ])
                        // Each member by its key, and a parameterised context's by its own name too, as the block can
                        // call it by that (`a == b` after `use Eq(Word)(...)` calls its `==`). A context without
                        // parameters' member is found by the context the type checker found a call of it to name (see
                        // `CoreIrLowerScope.memberNamed`), and one a `use` of a record binds is keyed by its name.
                        let names =
                            locals
                            |> List.map (fun (memberName, key, local, _) ->
                                local, (match key with InstanceMember _ -> [ key; NamedMember memberName ] | NamedMember _ | PlainMember _ | WaitingMember _ -> [ key ]))
                        let fields =
                            names
                            |> List.collect (fun (local, keys) -> keys |> List.map (fun key -> NamedField(fieldName key, Expression.synthetic (IdentifierExpr local))))
                        // A lambda below captures the members, to load them again (see `liftedLambda`).
                        useMembers <- useMembers @ names
                        [ yield! evaluated
                          yield! locals |> List.map (fun (_, _, local, value) -> Statement.from value (DefStatement(false, local, None, value)))
                          keep (UseStatement(Expression.synthetic (RecordExpr fields))) ]
                | ImportStatement _ | TypeDefStatement _ -> [ statement ]
                // An attribute is for the linters: the backend has nothing to do with it.
                | AttributeStatement _ -> [])
            |> leavingScope
            |> Block
            |> rebuild
        | Except(value, arms) -> recur { expr with Kind = Match([ value ], arms) }
        | IsSyntax.BindingIf asMatch -> recur { expr with Kind = asMatch }
        | IsSyntax.BindingWhile loop -> recur { expr with Kind = loop }
        | Match(values, arms) ->
            // A guard's predicate is inlined by the backend where its arm is tested, as a `for` loop's lambda is,
            // never lifted; lift inside it.
            let liftGuard (predicate: Expression) =
                match predicate.Kind with
                | Lambda(args, body, takesUnit) ->
                    let innerScope = Set.union (args |> List.map fst |> Set.ofList) (LambdaCaptures.boundNames body |> Set.ofList)
                    { predicate with Kind = Lambda(args, liftExpr (Set.union scope innerScope) body, takesUnit) }
                | _ -> recur predicate
            let liftArm (patterns, body) = patterns |> List.map (Pattern.mapExpressions liftGuard), recur body
            rebuild (Match(values |> List.map recur, arms |> List.map liftArm))
        // An attached function used as a value, `int.toString`: the parser reads it as a member access.
        | MemberAccess(Kind (IdentifierExpr qualifier), field, _) when
            not (scope.Contains qualifier) && (arityOf $"{qualifier}.{field}").IsSome ->
            closureOf expr (wrapperOf $"{qualifier}.{field}") []
        // A value attached to a type, `Map.empty`, has nothing to lift, though a top-level function bears the type's
        // name: the `map` in it is the type's, not that function (#1841).
        | MemberAccess(Kind (IdentifierExpr qualifier), field, _) when
            not (scope.Contains qualifier) && (ask (Named $"{qualifier}.{field}"): bool) ->
            expr
        // `use value in body` is the block `{ use value; body }`: what it loads is in scope for `body` only.
        | UseIn(value, body) ->
            recur { expr with Kind = Block [ Statement.from value (UseStatement value); Statement.from body (ExprStatement body) ] }
        | _ -> SyntaxTree.mapChildren recur expr

    /// Lifts `{ args -> body }` to a fresh top-level function and returns its closure. `local` is the local def it is
    /// the value of, if it is one.
    and liftLambda (scope: Set<string>) (local: LocalDefinition option) (lambda: Expression) (args: (string * TypeExpr option) list) (body: Expression) : Expression =
        let parameterNames = args |> List.map fst |> Set.ofList
        let innerScope = Set.union parameterNames (LambdaCaptures.boundNames body |> Set.ofList)
        // The members of the parameterised contexts this lambda is passed are found where a lambda inside it is made,
        // so one captures them as it captures a `use`'s, from the parameters they come in: by key, and by name where no
        // other has that name.
        let instanceMembers =
            let keys =
                passedMembers local lambda
                |> Set.toList
                |> List.choose (function InstanceMember(_, memberName) as key -> Some (key, memberName) | NamedMember _ | PlainMember _ | WaitingMember _ -> None)
            keys
            |> List.map (fun (key, memberName) ->
                let unique = keys |> List.filter (snd >> (=) memberName) |> List.length = 1
                contextMemberParameter key, (if unique then [ key; NamedMember memberName ] else [ key ]))
        let outerUseMembers = useMembers
        // A member this lambda is passed is not one it captures (see `withMembers`), so the local a `use` around it
        // loaded the member from is not in scope inside it: a lambda nested in it has the member from the one passed.
        let passedHere = passedMembers local lambda
        useMembers <- (useMembers |> List.filter (fun (_, keys) -> not (keys |> List.exists passedHere.Contains))) @ instanceMembers
        // A lambda nested inside may capture what this one binds and what encloses this one alike;
        // what it captures from outside is then referenced here, so this lambda captures it in turn.
        let liftedBody = liftExpr (Set.union scope innerScope) body
        useMembers <- outerUseMembers
        let captured =
            LambdaCaptures.capturedFrom scope parameterNames innerScope liftedBody
            |> withMembers (passedMembers local lambda) body liftedBody
        let name = fresh (fun number -> Nanyx.MadeFunctions.lambda owner number)
        if not (passedMembers local lambda).IsEmpty then passesMembers <- true
        liftedOut name (liftedLambda local lambda args captured liftedBody) { Owner = owner; LocalName = None; Captured = captured; Source = Some lambda; Lambda = lambda; Local = local }
        closureOf lambda name captured

    let liftAfresh (item: TopLevelItem) : TopLevelItem =
        match item.Kind with
        // A definition's own lambda is the function being defined; lift inside its body only.
        | Def (ValueDef(isExport, name, typeOpt, (Kind (Lambda(args, body, takesUnit)) as lambda))) ->
            owner <- name
            ownerMembers <- (ask (MemberCaptures name): ContextMemberKey list option) |> Option.defaultValue [] |> List.map (fun key -> contextMemberParameter key, key)
            let scope = Set.union (args |> List.map fst |> Set.ofList) (LambdaCaptures.boundNames body |> Set.ofList) |> Set.union (ownerMembers |> List.map fst |> Set.ofList)
            { item with Kind = Def (ValueDef(isExport, name, typeOpt, { lambda with Kind = Lambda(args, liftExpr scope body, takesUnit) })) }
        | Def (ValueDef(isExport, name, typeOpt, rhs)) ->
            owner <- name
            ownerMembers <- []
            { item with Kind = Def (ValueDef(isExport, name, typeOpt, liftExpr (LambdaCaptures.boundNames rhs |> Set.ofList) rhs)) }
        | Expr expr ->
            owner <- ""
            ownerMembers <- []
            { item with Kind = Expr (liftExpr (LambdaCaptures.boundNames expr |> Set.ofList) expr) }
        | _ -> item

    /// Whether `before`, a definition as it was last lifted, is what lifting it now would give: each read has the answer
    /// it had, and no other definition has made a name it made.
    let stands (before: LiftedBefore) =
        before.Reads |> List.forall (fun (read, answered) -> (let now = answer read in obj.ReferenceEquals(answered, now) || (not (isNull answered) && answered.Equals now)))
        && before.Made |> List.forall (made.Contains >> not)

    /// `item` lifted: as it was last lifted, where that stands (see `LiftedBefore`), or afresh, and kept.
    let liftItem (item: TopLevelItem) : TopLevelItem =
        match item.Kind with
        | Def (ValueDef(_, name, _, _)) ->
            match liftedBefore.TryGetValue item with
            | true, before when stands before ->
                LiftCounts.Kept <- LiftCounts.Kept + 1
                for event in before.Events do
                    match event with
                    | LiftedOut(liftedName, liftedItem, origin) ->
                        lifted.Add liftedItem
                        origins.[liftedName] <- origin
                    | WrapperAsked wrapped -> wrapperOf wrapped |> ignore
                for name in before.Made do made.Add name |> ignore
                counters[name] <- before.NamesMade
                for (name, key) in before.UseKeys do useKeys.[name] <- key
                for (local, context) in before.BindingContexts do bindingContexts.[local] <- context
                if before.PassesMembers then passesMembers <- true
                before.Item
            | _ ->
                LiftCounts.Afresh <- LiftCounts.Afresh + 1
                let passedBefore = passesMembers
                passesMembers <- false
                reads.Clear()
                events.Clear()
                madeHere.Clear()
                useKeysHere.Clear()
                bindingContextsHere.Clear()
                ask (NamesMade name) |> ignore<int>
                let liftedItem = liftAfresh item
                liftedBefore.AddOrUpdate(
                    item,
                    { Reads = List.ofSeq reads
                      Item = liftedItem
                      Events = List.ofSeq events
                      Made = List.ofSeq madeHere
                      NamesMade = (match counters.TryGetValue name with | true, number -> number | false, _ -> 0)
                      UseKeys = List.ofSeq useKeysHere
                      BindingContexts = List.ofSeq bindingContextsHere
                      PassesMembers = passesMembers })
                passesMembers <- passesMembers || passedBefore
                liftedItem
        | _ -> liftAfresh item

    let items = module' |> List.map liftItem

    // The ambient instance: each of `ambientDefinitions` (the type checker's `TypedModule.AmbientMembers`) that takes
    // no contexts itself stands in for a context member wherever nothing else supplies it. Only worth a
    // wrapper when some function takes contexts, or some lambda is passed members where it is called.
    let takesContexts (typeOpt: TypeExpr option) =
        match typeOpt with
        | Some (Kind (TypeWithContext _))
        | Some (Kind (TypeContext _)) -> true
        | _ -> false
    let defTypes =
        module' |> List.choose (function Kind (Def (ValueDef(_, name, typeOpt, _))) -> Some (name, typeOpt) | _ -> None) |> Map.ofList
    if passesMembers || defTypes |> Map.exists (fun _ typeOpt -> takesContexts typeOpt) then
        ambientDefinitions
        |> List.distinct
        |> List.filter (fun name -> topLevelFunctions.ContainsKey name && not (takesContexts defTypes.[name]))
        |> List.iter (wrapperOf >> ignore)
    synthesized |> Set.filter topLevelArities.ContainsKey |> Set.iter (wrapperOf >> ignore)

    items @ List.ofSeq lifted,
    origins |> Seq.map (fun pair -> pair.Key, pair.Value) |> Map.ofSeq,
    wrappers |> Seq.map (fun pair -> pair.Key, pair.Value) |> Map.ofSeq,
    useKeys |> Seq.map (fun pair -> pair.Key, pair.Value) |> Map.ofSeq,
    bindingContexts |> Seq.map (fun pair -> pair.Key, pair.Value) |> Map.ofSeq
