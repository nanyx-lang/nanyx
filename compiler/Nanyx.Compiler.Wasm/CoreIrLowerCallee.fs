/// Which function a call calls (see `CoreIrLower`): a definition's own, or its specialisation at the call's type
/// arguments, on the members of the contexts its context variables stand for and on the members the call knows.
module internal Transpiler.Wasm.CoreIrLowerCallee

open NyxCompiler
open Parser.Program
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrLowerTypes
open Transpiler.Wasm.CoreIrLowerInput
open Transpiler.Wasm.LowerReads
open Transpiler.Wasm.CoreIrLowerKnown
open Transpiler.Wasm.CoreIrLowerScope


/// The type variables `types` name, by name, each with the ids it is named under: those of a definition's nodes, of
/// the associated types its calls pass on and of the members of the contexts it requires (see
/// `ModuleLowering.NamedVariables`).
let namedVariablesIn (types: Ty list) : Map<string, int list> =
    let rec named (ty: Ty) =
        match ty with
        | TyVar { Id = id; Name = Some varName } -> [ varName, id ]
        | _ -> Ty.children ty |> List.collect named
    types
    |> List.collect named
    |> List.distinct
    |> List.groupBy fst
    |> List.map (fun (varName, ids) -> varName, List.map snd ids)
    |> Map.ofList

/// What `value`, a definition's, prints, as its own code says it (see `Prints`), with `typeOf` giving the type of each
/// of its nodes.
let printsOf (typeOf: NodeId -> Ty option) (value: Expression) : Prints =
    let variablesOf (expr: Expression) = typeOf expr.Id |> Option.map (freeVars >> Set.ofList) |> Option.defaultValue Set.empty
    let direct = ResizeArray<Set<int>>()
    let closures = ResizeArray<string>()
    let calls = ResizeArray<string * Set<int>>()
    for expr in SyntaxTree.expressionsWithin value do
        match expr.Kind with
        | FunctionCall(callee, _, [ value ]) when callee = DbgSyntax.builtIn || callee = DbgSyntax.shown || callee = Intrinsics.shown -> direct.Add(variablesOf value)
        | AssertSyntax.Checked(_, _, compared, values) ->
            let sides = compared |> Option.map (fun (actual, expected) -> [ actual; expected ]) |> Option.defaultValue []
            direct.Add(sides @ List.map snd values |> List.map variablesOf |> Set.unionMany)
        | ClosureSyntax.Closure(target, _) -> closures.Add target
        | FunctionCall(callee, _, args) -> calls.Add((callee, SyntaxTree.flattenCallArgs args |> List.map variablesOf |> Set.unionMany))
        | _ -> ()
    { Direct = Set.unionMany direct; Closures = List.ofSeq closures; Calls = List.ofSeq calls }

/// What lowering each function of a module reads of the module as a whole: built once for the module and passed to the
/// lowering of each function and specialisation, rather than built again for each (#3747).
type internal ModuleLowering(input: LowerInput, definitions: Table<string, Expression>) =
    let namedVariables = System.Collections.Generic.Dictionary<string, Map<string, int list>>()
    let shapes = System.Collections.Generic.Dictionary<string, DefinitionShape option>()
    let printedVariables = System.Collections.Generic.Dictionary<string, Set<int>>()
    // Held while any of the three is read or added to: functions may be lowered several at once (see
    // `CoreIrLowerModule`).
    let kept = obj ()

    /// `read ()`, with nothing it reads written down: what is worked out of another definition is written down by its
    /// answer, which is all the lowering that asked reads of it, and not by the definition, whose body an edit changes
    /// while the answer stays (see Narrow reads, in The compiler's architecture).
    let unwritten (read: unit -> 'T) : 'T = Recording.During(null, read)

    /// `read ()`, which reads the nodes of the definition `name`, read as a function of that definition reads them:
    /// from its unit's check, or from the program's tables for one that is no unit's (see `Table.OfUnit`), whichever
    /// function's lowering asks.
    let asOf (name: string) (read: unit -> 'T) : 'T =
        let asking = Recording.Unit
        Recording.Unit <- input.UnitOf name
        try read () finally Recording.Unit <- asking

    let rec printed (visiting: Set<string>) (name: string) : Set<int> =
        // A unit's definition answers for itself (see `LowerInput.PrintedOf`).
        match input.PrintedOf name with
        | Some found -> found
        | None ->
        match printedVariables.TryGetValue name with
        | true, found -> found
        | _ when visiting.Contains name || not (definitions.ContainsKey name) -> Set.empty
        | _ ->
            let visiting = visiting.Add name
            let prints = asOf name (fun () -> printsOf (fun node -> input.ExprTypes |> Table.tryFind node) definitions.[name])
            let found =
                Set.unionMany
                    [ yield prints.Direct
                      for target in prints.Closures -> printed visiting target
                      for callee, given in prints.Calls do
                          if not (printed visiting callee).IsEmpty then yield given ]
            printedVariables[name] <- found
            found

    /// The member type of each context member key that one member type alone is declared for, across the module's contexts
    /// (see `declaredMemberTypes`).
    member val DeclaredMemberTypes = declaredMemberTypes input.ContextLayouts

    /// The type variables the types of the definition `name`'s nodes name, the associated types its calls pass on, and
    /// the types of the members of the contexts it requires, by name. A body need have no value of an associated type it
    /// passes on: `fraction` in `{ b, e -> b ** e }`, which `__pow` divides with.
    member _.NamedVariables(name: string) : Map<string, int list> =
        let found =
          // A unit's definition answers for itself (see `LowerInput.NamedOf`).
          match input.NamedOf name with
          | Some found -> found
          | None ->
          lock kept <| fun () ->
            match namedVariables.TryGetValue name with
            | true, found -> found
            | _ ->
                let memberTys =
                    input.ContextParameters |> Table.tryFind name |> Option.map fst |> Option.defaultValue [] |> List.choose _.Type
                let found =
                    unwritten (fun () ->
                      asOf name (fun () ->
                        let expressions = SyntaxTree.expressionsWithin definitions.[name]
                        let passedOn =
                            expressions
                            |> List.collect (fun expr -> input.AssociatedArguments |> Table.tryFind expr.Id |> Option.map Map.values |> Option.map List.ofSeq |> Option.defaultValue [])
                        expressions
                        |> List.choose (fun expr -> input.ExprTypes |> Table.tryFind expr.Id)
                        |> List.append passedOn
                        |> List.append memberTys
                        |> namedVariablesIn))
                namedVariables[name] <- found
                found
        // Written down by its answer, which lowering reads, whichever function's lowering worked it out (see `LowerReads`).
        Recording.Note("NamedVariables", box name, box found)
        found

    /// What the definition `name` is to a function that names it, if the module has it: a function, with its
    /// parameters' names, or a value. Written down by that, and not by the definition: an edit to its body leaves it,
    /// and the functions that call it, as they were.
    member _.ShapeOf(name: string) : DefinitionShape option =
        // Another unit's definition is read from what it shows, and written down as a read of that.
        match (match input.UnitOf name with null -> None | unit when unit = Recording.Unit -> None | _ -> input.ShownOf name) with
        | Some shown ->
            Recording.Note(shownTable, box name, box shown)
            shown.Shape
        | None ->
        let found =
          lock kept <| fun () ->
            match shapes.TryGetValue name with
            | true, found -> found
            | _ ->
                let found =
                    unwritten (fun () ->
                        definitions.TryFind name
                        |> Option.map (fun definition ->
                            match definition.Kind with
                            | Lambda(parameters, _, _) -> FunctionOf(parameters |> List.map fst)
                            | _ -> ValueDefinition))
                shapes[name] <- found
                found
        Recording.Note("DefinitionShape", box name, (match found with Some shape -> box shape | None -> null))
        found

    /// The type variables of the values the definition `name` prints, with `dbg`, `assert` or a host's `shown`, of those
    /// the lambdas it makes print, and of those it gives a definition that prints. A value is printed by its type's
    /// printer, and types that share an IR type print differently, `int` and `Instant`, so the types these stand for are
    /// part of the definition's key, as those a `Type` value stands for are (see `SpecKey.Described`). Written down by
    /// its answer, as `NamedVariables` is: it reads the definition's body, and those of what it calls, and few print.
    member _.PrintedVariables(name: string) : Set<int> =
        let found = lock kept (fun () -> unwritten (fun () -> printed Set.empty name))
        Recording.Note("PrintedVariables", box name, box found)
        found

/// The callees of one function's calls, asking for the specialisations they need through `request`. Each member that
/// reads types takes `subst`, the function's type arguments as they are where it is called (see `FunctionLowering`).
type internal Callees(input: LowerInput, moduleLowering: ModuleLowering, request: SpecKey -> Map<int, Ty> -> Lowering -> string) =
    let toIrType = toIrTypeIn input.ContextLayouts

    /// The members of the contexts in `contexts`, in the order a function value takes them.
    let membersOf = contextMembersOf input.ContextLayouts

    /// The context variables of the definition `name`'s type (`[c]` in `[c] ([c] a -> b), a -> b`), by id, and those of
    /// the associated contexts of the contexts it requires (`effect` in `[Walk(c)] c -> int`), which its type need not
    /// write: by the ids the types of its members and its body name them by (see `LowerInput.AssociatedContextVariables`).
    let contextVariables (name: string) =
        let ofType = input.DefinitionTypes |> Table.tryFind name |> Option.map (FunctionContexts.variablesIn >> Map.keys >> List.ofSeq) |> Option.defaultValue []
        let ofAssociated =
            match input.AssociatedContextVariables |> Table.tryFind name with
            | Some (_ :: _ as names) when (moduleLowering.ShapeOf name).IsSome ->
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
        match input.DefinitionTypes |> Table.tryFind name |> Option.map Unifier.unalias with
        | Some (TyFunc(_, result, own)) -> Set.difference (ofContexts (returned result)) (ofContexts own)
        | _ -> Set.empty

    /// The members of the contexts the context variables of the definition `name` stand for where `bindings` binds them,
    /// which the definition takes after those of the contexts it declares, as each call passes them.
    let variableMembers (name: string) (bindings: Map<int, Ty>) =
        let declared =
            input.ContextParameters |> Table.tryFind name |> Option.map (fst >> List.map _.Key) |> Option.defaultValue [] |> Set.ofList
        let returned = returnedVariables name
        contextVariables name
        |> List.filter (returned.Contains >> not)
        |> List.collect (fun id -> bindings |> Map.tryFind id |> Option.map List.singleton |> Option.defaultValue [])
        // A variable an associated context binds is the list of contexts the instance fixes it as (see
        // `AssociatedContexts`).
        |> FunctionContexts.flatten
        |> membersOf
        |> List.filter (fst >> declared.Contains >> not)

    /// What the type variables and context variables of the definition `name` are where its type is `instanceTy`.
    let bindingsAt (subst: Map<int, Ty>) (name: string) (instanceTy: Ty) =
        match input.DefinitionTypes |> Table.tryFind name with
        | Some scheme -> bindScheme Map.empty scheme (substitute subst instanceTy)
        | None -> Map.empty



    /// `bindings`, the type variables of `name` where `call` calls it, with each associated type of a context it requires
    /// as the call has it (see `LowerInput.AssociatedArguments`): its type need not write them, as `elem` in
    /// `[Iter(c)] c -> int`, though its body has values of them.
    let withAssociatedArguments (subst: Map<int, Ty>) (call: NodeId option) (name: string) (bindings: Map<int, Ty>) =
        match call |> Option.bind (fun call -> input.AssociatedArguments |> Table.tryFind call) with
        | Some named when (moduleLowering.ShapeOf name).IsSome ->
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
            match input.DefinitionTypes |> Table.tryFind name with
            | Some scheme -> scheme
            | None -> cannot $"a call to '{name}', whose type is not known"
        let typeVars = freeVars scheme |> List.distinct |> List.sort
        let contextVars = contextVariables name
        let own () =
            if input.ContextParameters.ContainsKey name then request (SpecKey.plain name []) Map.empty AsDefined
            else sanitizeIdentifier name
        if typeVars.IsEmpty && contextVars.IsEmpty && knownMembers.IsEmpty then own ()
        else
            let bindings = bindingsAt subst name instanceTy |> withAssociatedArguments subst call name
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
                let variables = Set.union (SpecKey.describedVariables scheme) (moduleLowering.PrintedVariables name)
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
    member _.Knowing (subst: Map<int, Ty>) (call: NodeId option) (name: string) (instanceTy: Ty) (knownMembers: (ContextMemberKey * KnownMember) list) =
        knowing subst call name instanceTy knownMembers
