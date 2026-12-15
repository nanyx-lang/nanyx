/// Which function a call calls (see `CoreIrLower`): a definition's own, or its specialisation at the call's type
/// arguments, on the members of the contexts its context variables stand for and on the members the call knows.
module internal Transpiler.Wasm.CoreIrLowerCallee

open NyxCompiler
open Parser.Program
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrLowerTypes
open Transpiler.Wasm.CoreIrLowerInput
open Transpiler.Wasm.CoreIrLowerKnown
open Transpiler.Wasm.CoreIrLowerScope

/// What lowering each function of a module reads of the module as a whole: built once for the module and passed to the
/// lowering of each function and specialisation, rather than built again for each (#3747).
type internal ModuleLowering(input: LowerInput, definitions: Map<string, Expression>) =
    let namedVariables = System.Collections.Generic.Dictionary<string, Map<string, int list>>()

    /// The member type of each context member key that one member type alone is declared for, across the module's contexts
    /// (see `declaredMemberTypes`).
    member val DeclaredMemberTypes = declaredMemberTypes input.ContextLayouts

    /// The type variables the types of the definition `name`'s nodes name, the associated types its calls pass on, and
    /// the types of the members of the contexts it requires, by name. A body need have no value of an associated type it
    /// passes on: `fraction` in `{ b, e -> b ** e }`, which `__pow` divides with.
    member _.NamedVariables(name: string) : Map<string, int list> =
        match namedVariables.TryGetValue name with
        | true, found -> found
        | _ ->
            let rec named (ty: Ty) =
                match ty with
                | TyVar { Id = id; Name = Some varName } -> [ varName, id ]
                | _ -> Ty.children ty |> List.collect named
            let memberTys =
                input.ContextParameters |> Map.tryFind name |> Option.map fst |> Option.defaultValue [] |> List.choose _.Type
            let expressions = SyntaxTree.expressionsWithin definitions.[name]
            let passedOn =
                expressions
                |> List.collect (fun expr -> input.AssociatedArguments |> Map.tryFind expr.Id |> Option.map Map.values |> Option.map List.ofSeq |> Option.defaultValue [])
            let found =
                expressions
                |> List.choose (fun expr -> input.ExprTypes |> Map.tryFind expr.Id)
                |> List.append passedOn
                |> List.append memberTys
                |> List.collect named
                |> List.distinct
                |> List.groupBy fst
                |> List.map (fun (varName, ids) -> varName, List.map snd ids)
                |> Map.ofList
            namedVariables[name] <- found
            found

/// The callees of one function's calls, asking for the specialisations they need through `request`. Each member that
/// reads types takes `subst`, the function's type arguments as they are where it is called (see `FunctionLowering`).
type internal Callees(input: LowerInput, definitions: Map<string, Expression>, moduleLowering: ModuleLowering, request: SpecKey -> Map<int, Ty> -> Lowering -> string) =
    let toIrType = toIrTypeIn input.ContextLayouts

    /// The members of the contexts in `contexts`, in the order a function value takes them.
    let membersOf = contextMembersOf input.ContextLayouts

    /// The context variables of the definition `name`'s type (`[c]` in `[c] ([c] a -> b), a -> b`), by id, and those of
    /// the associated contexts of the contexts it requires (`effect` in `[Walk(c)] c -> int`), which its type need not
    /// write: by the ids the types of its members and its body name them by (see `LowerInput.AssociatedContextVariables`).
    let contextVariables (name: string) =
        let ofType = input.DefinitionTypes |> Map.tryFind name |> Option.map (FunctionContexts.variablesIn >> Map.keys >> List.ofSeq) |> Option.defaultValue []
        let ofAssociated =
            match input.AssociatedContextVariables |> Map.tryFind name with
            | Some (_ :: _ as names) when definitions.ContainsKey name ->
                let named = moduleLowering.NamedVariables name
                names |> List.collect (fun varName -> named |> Map.tryFind varName |> Option.defaultValue [])
            | _ -> []
        ofType @ ofAssociated |> List.distinct

    /// The context variables of the definition `name`'s type that only the function it returns requires (`[c]` in
    /// `([c] a -> b), ([c] b -> d) -> [c] a -> d`): that function takes their members when it is called, so a call to
    /// the definition does not pass them, though it is specialised on them. So do those the value it returns carries,
    /// `[c, d] Stream(b)` (see `FunctionContexts.carried`).
    let returnedVariables (name: string) =
        let ofContexts (contexts: Ty list) = contexts |> List.choose (function TyVar v -> Some v.Id | _ -> None) |> Set.ofList
        let returned (result: Ty) =
            match Unifier.unalias result with
            | FunctionContexts.CarryingNominal(_, _, contexts) -> contexts
            | TyNominal _ -> []
            | result -> requiredContexts result
        match input.DefinitionTypes |> Map.tryFind name |> Option.map Unifier.unalias with
        | Some (TyFunc(_, result, own)) -> Set.difference (ofContexts (returned result)) (ofContexts own)
        | _ -> Set.empty

    /// The context variables of the definition `name`'s type whose members it is never passed (`[c]` in
    /// `[c, FileSystem] ([c, FileSystem] () -> a) -> a`): the definition can't call a member of one, as it doesn't know
    /// what the variable holds, only pass them on to a function value or another definition that requires the variable,
    /// and those stand for the same members wherever the definition passes them, the ones where it is called. So each
    /// function value its caller gives it is adapted to take none of them, capturing them where it is given (see
    /// `CoreIrLowerMembers.coerce`), and the definition is lowered once whatever they stand for, but for whether they can
    /// wait (see `erased`). Not those only the function it returns requires (see `returnedVariables`), whose members are
    /// passed where that function is called, nor those of the associated contexts of the contexts it requires, which an
    /// instance fixes.
    let erasedVariables (name: string) =
        let returned = returnedVariables name
        input.DefinitionTypes
        |> Map.tryFind name
        |> Option.map (FunctionContexts.variablesIn >> Map.keys >> List.ofSeq)
        |> Option.defaultValue []
        |> List.filter (returned.Contains >> not)
        |> Set.ofList

    /// `bindings`, the type and context variables of the definition `name` at a call, with each of its erased context
    /// variables (see `erasedVariables`) standing only for the contexts among those it stands for that make a function
    /// wait, `Async`: a function that waits is lowered as a state machine, so the definition is lowered once for a
    /// variable that can wait, and once for one that can't.
    let erased (name: string) (bindings: Map<int, Ty>) =
        let erasing = erasedVariables name
        if erasing.IsEmpty then bindings
        else
            let waiting (context: Ty) =
                match context with
                | TyApply(contextName, [])
                | TyAlias(contextName, [], _) -> input.ContextLayouts.Waiting.Contains contextName
                | _ -> false
            bindings
            |> Map.map (fun id ty ->
                if not (erasing.Contains id) then ty
                else
                    match FunctionContexts.flatten [ ty ] |> List.filter waiting with
                    | [] -> TyUnion []
                    | [ single ] -> single
                    | several -> TyUnion several)

    /// The members of the contexts the context variables of the definition `name` stand for where `bindings` binds them,
    /// which the definition takes after those of the contexts it declares, as each call passes them: none of those it
    /// isn't passed (see `erasedVariables`).
    let variableMembers (name: string) (bindings: Map<int, Ty>) =
        let declared =
            input.ContextParameters |> Map.tryFind name |> Option.map (fst >> List.map _.Key) |> Option.defaultValue [] |> Set.ofList
        let returned = returnedVariables name
        let erasing = erasedVariables name
        contextVariables name
        |> List.filter (fun id -> not (returned.Contains id) && not (erasing.Contains id))
        |> List.collect (fun id -> bindings |> Map.tryFind id |> Option.map List.singleton |> Option.defaultValue [])
        // A variable an associated context binds is the list of contexts the instance fixes it as (see
        // `AssociatedContexts`).
        |> FunctionContexts.flatten
        |> membersOf
        |> List.filter (fst >> declared.Contains >> not)

    /// What the type variables and context variables of the definition `name` are where its type is `instanceTy`.
    let bindingsAt (subst: Map<int, Ty>) (name: string) (instanceTy: Ty) =
        match input.DefinitionTypes |> Map.tryFind name with
        | Some scheme -> bindScheme Map.empty scheme (substitute subst instanceTy)
        | None -> Map.empty


    /// The type variables of the values the definition `name` prints, with `dbg`, `assert` or a host's `shown`, of those
    /// the lambdas it makes print, and of those it gives a definition that prints. A value is printed by its type's
    /// printer, and types that share an IR type print differently, `int` and `Instant`, so the types these stand for are
    /// part of the definition's key, as those a `Type` value stands for are (see `SpecKey.Described`).
    let printedVariables =
        let cache = System.Collections.Generic.Dictionary<string, Set<int>>()
        let rec printed (visiting: Set<string>) (name: string) =
            match cache.TryGetValue name with
            | true, found -> found
            | _ when visiting.Contains name || not (definitions.ContainsKey name) -> Set.empty
            | _ ->
                let visiting = visiting.Add name
                let variablesOf (expr: Expression) =
                    input.ExprTypes |> Map.tryFind expr.Id |> Option.map (freeVars >> Set.ofList) |> Option.defaultValue Set.empty
                let found =
                    SyntaxTree.expressionsWithin definitions.[name]
                    |> List.map (fun expr ->
                        match expr.Kind with
                        | FunctionCall(callee, _, [ value ]) when callee = DbgSyntax.builtIn || callee = DbgSyntax.shown || callee = Intrinsics.shown -> variablesOf value
                        | AssertSyntax.Checked(_, _, compared, values) ->
                            let sides = compared |> Option.map (fun (actual, expected) -> [ actual; expected ]) |> Option.defaultValue []
                            sides @ List.map snd values |> List.map variablesOf |> Set.unionMany
                        | ClosureSyntax.Closure(target, _) -> printed visiting target
                        | FunctionCall(callee, _, args) when not (printed visiting callee).IsEmpty ->
                            SyntaxTree.flattenCallArgs args |> List.map variablesOf |> Set.unionMany
                        | _ -> Set.empty)
                    |> Set.unionMany
                cache[name] <- found
                found
        printed Set.empty

    /// `bindings`, the type variables of `name` where `call` calls it, with each associated type of a context it requires
    /// as the call has it (see `LowerInput.AssociatedArguments`): its type need not write them, as `elem` in
    /// `[Iter(c)] c -> int`, though its body has values of them.
    let withAssociatedArguments (subst: Map<int, Ty>) (call: NodeId option) (name: string) (bindings: Map<int, Ty>) =
        match call |> Option.bind (fun call -> input.AssociatedArguments |> Map.tryFind call) with
        | Some named when definitions.ContainsKey name ->
            let variables = moduleLowering.NamedVariables name
            named
            |> Map.fold (fun acc varName ty ->
                variables
                |> Map.tryFind varName
                |> Option.defaultValue []
                |> List.fold (fun acc id -> if acc |> Map.containsKey id then acc else acc |> Map.add id (substitute subst ty)) acc) bindings
        | _ -> bindings

    /// The name to call `name` by at the instance type `instanceTy`, given the members known where it is called: its
    /// own, or a specialisation's. A definition with context variables is specialised on the members of the contexts
    /// they stand for, unless they stand for none. A definition that declares contexts is lowered in its own form only
    /// where a call asks for it (see `CoreIrLowerModule.lowerModule`).
    let knowing (subst: Map<int, Ty>) (call: NodeId option) (name: string) (instanceTy: Ty) (knownMembers: (ContextMemberKey * KnownMember) list) =
        let scheme =
            match input.DefinitionTypes |> Map.tryFind name with
            | Some scheme -> scheme
            | None -> cannot $"a call to '{name}', whose type is not known"
        let typeVars = freeVars scheme |> List.distinct |> List.sort
        let contextVars = contextVariables name
        let own () =
            if input.ContextParameters.ContainsKey name then request (SpecKey.plain name []) Map.empty AsDefined
            else sanitizeIdentifier name
        if typeVars.IsEmpty && contextVars.IsEmpty && knownMembers.IsEmpty then own ()
        else
            let bindings = bindingsAt subst name instanceTy |> withAssociatedArguments subst call name |> erased name
            let typeArguments =
                typeVars
                |> List.map (fun id ->
                    match bindings |> Map.tryFind id with
                    | Some ty -> toIrType ty
                    // A type argument the call does not fix is a type variable nothing constrains (see `toIrType`).
                    | None -> IrUnit)
            // What each context variable stands for, as the function type that requires it: its members, and whether it
            // can wait.
            let contextArguments =
                contextVars
                |> List.map (fun id -> toIrType (TyFunc(TyPrimitive "unit", TyPrimitive "unit", bindings |> Map.tryFind id |> Option.toList)))
            let typeArguments =
                if contextArguments |> List.forall ((=) (IrFunction(IrUnit, IrUnit, [], false))) then typeArguments
                else typeArguments @ contextArguments
            let described =
                let variables = Set.union (SpecKey.describedVariables scheme) (printedVariables name)
                typeVars |> List.filter variables.Contains |> List.map (fun id -> bindings |> Map.tryFind id |> Option.defaultValue (TyPrimitive "unit"))
            if typeArguments.IsEmpty && knownMembers.IsEmpty then own ()
            else request { Definition = name; TypeArguments = typeArguments; Known = knownMembers; Described = described } bindings AsDefined

    /// The members of the contexts in `contexts`, in the order a function value takes them.
    member _.MembersOf = membersOf

    /// The context variables of the definition `name`'s type, by id.
    member _.ContextVariables (name: string) = contextVariables name

    /// The members of the contexts the context variables of the definition `name` stand for where `bindings` binds them.
    member _.VariableMembers (name: string) (bindings: Map<int, Ty>) = variableMembers name bindings

    /// What the type variables and context variables of the definition `name` are where its type is `instanceTy`.
    member _.BindingsAt (subst: Map<int, Ty>) (name: string) (instanceTy: Ty) = bindingsAt subst name instanceTy

    /// `bindings`, with each associated type of a context `name` requires as `call` has it.
    member _.WithAssociatedArguments (subst: Map<int, Ty>) (call: NodeId option) (name: string) (bindings: Map<int, Ty>) =
        withAssociatedArguments subst call name bindings

    /// The name to call `name` by at the instance type `instanceTy`, given the members known where it is called.
    /// `bindings` with the erased context variables of the definition `name` standing only for what makes a function
    /// wait (see `erasedVariables`).
    member _.Erased (name: string) (bindings: Map<int, Ty>) = erased name bindings

    /// The type of the definition `name` as a call to it at `instanceTy` passes its arguments: with its erased context
    /// variables standing only for what makes a function wait (see `erasedVariables`), so that a function value given
    /// for a parameter that requires one is adapted to take none of its members.
    member _.CalledType (subst: Map<int, Ty>) (name: string) (instanceTy: Ty) =
        match input.DefinitionTypes |> Map.tryFind name with
        | Some scheme when not (erasedVariables name).IsEmpty ->
            substitute (bindingsAt subst name instanceTy |> erased name) scheme
        | _ -> substitute subst instanceTy

    member _.Knowing (subst: Map<int, Ty>) (call: NodeId option) (name: string) (instanceTy: Ty) (knownMembers: (ContextMemberKey * KnownMember) list) =
        knowing subst call name instanceTy knownMembers
