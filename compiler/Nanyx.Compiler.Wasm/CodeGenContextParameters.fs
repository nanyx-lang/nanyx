/// How code generation (see `CodeGen`) works out the context parameters of functions and local functions: the members
/// of the contexts each requires, with their types, and the contexts a local function's value carries.
module Transpiler.Wasm.CodeGenContextParameters

open NyxCompiler
open Parser.Program
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.CodeGenContexts

/// Whether a local function's value carries the members of `context`, one of the contexts it requires (see
/// `localContextsOf`): a context it names, with parameters or none, or a context variable, which is the def around it's,
/// as `c` in `def go: [c] int -> int` inside a `[c]` def. One written by its members is not carried.
let internal carried (context: Ty) =
    match context with
    | TyVar _
    | TyApply _ -> true
    | _ -> false

/// The local function `local` whose value is `lambda`, if it requires contexts its value carries (see
/// `carried`), written or inferred: its symbol, the contexts as the type checker writes them (`TypedModule.LocalContexts`), its
/// lambda's type, and the contexts in that type's variables. The type checker keeps them out of the lambda's type, so
/// they are put there for the backend: a function value carries their members.
let internal localContextOf (typed: TypedModule) (checkedTypes: Map<NodeId, Ty>) (local: LambdaLifting.LocalDefinition) (lambda: Expression) =
    let typed = RootProgram.ofModule typed
    match checkedTypes |> Map.tryFind lambda.Id with
    | Some lambdaTy ->
        typed.Symbols
        |> Map.values
        |> Seq.filter (fun symbol -> symbol.Kind = LocalValue && symbol.Name = local.Name && SourceSpan.contains local.Statement symbol.Declaration)
        |> Seq.sortBy _.Declaration.Start
        |> Seq.tryHead
        |> Option.bind (fun symbol ->
            // A context the def writes is its alias, `Show(Point)` with its members, or its nominal type, if it is
            // `protected` or `private`; one inferred is applied.
            let applied (context: Ty) =
                match context with
                | TyAlias(name, args, _) -> TyApply(name, args)
                | TyNominal(nominal, args, _, _) -> TyApply(nominal.Name, args)
                | other -> other
            match typed.LocalContexts |> Map.tryFind symbol.Id, typed.ContextTypes |> Map.tryFind symbol.Id |> Option.map (List.map applied), typed.SymbolTypes |> Map.tryFind symbol.Id with
            | Some written, Some contexts, Some symbolTy when written.Length = contexts.Length && List.exists carried contexts ->
                try
                    // A context variable of the local's own, which its lambda's type has too, stays one (#3966).
                    let own = FunctionContexts.variablesIn lambdaTy
                    let bindings = CoreIrLowerTypes.bindScheme Map.empty symbolTy lambdaTy |> Map.filter (fun id _ -> not (own.ContainsKey id))
                    Some (symbol.Id, written, lambdaTy, contexts |> List.map (CoreIrLowerTypes.substitute bindings))
                with CoreIrLowerTypes.CannotLower _ -> None
            | _ -> None)
    | None -> None

/// Each local function whose value carries contexts it requires, by its lambda's node (see
/// `localContextOf`).
let internal localContextsOf (typed: TypedModule) (checkedTypes: Map<NodeId, Ty>) (liftedOrigins: Map<string, LambdaLifting.LiftedOrigin>) =
    let typed = RootProgram.ofModule typed
    liftedOrigins
    |> Map.values
    |> Seq.choose (fun origin ->
        origin.Local
        |> Option.bind (fun local -> localContextOf typed checkedTypes local origin.Lambda)
        |> Option.map (fun found -> origin.Lambda.Id, found))
    |> Map.ofSeq

/// The other names a function can call the members of the contexts it requires by, each with the key it stands
/// for: a member of a parameterised context (`show` of `Show(a)`) by its own name (`show`), as the type checker
/// allows, when no other context the function declares has a member of that name.
let private contextMemberAliases
    (functionContextRequirements: Map<string, ContextMemberKey list>)
    (functionContextTypes: Map<string, TypeExpr list>)
    (typeLayouts: Map<string, string list>)
    (name: string)
    : (string * ContextMemberKey) list =
    let keys = functionContextRequirements |> Map.tryFind name |> Option.defaultValue []
    functionContextTypes
    |> Map.tryFind name
    |> Option.defaultValue []
    |> List.collect (fun ctxType ->
        match ctxType.Kind with
        | TypeApply(baseName, _) ->
            layoutOf typeLayouts baseName |> Option.defaultValue []
            |> List.map (fun memberName -> memberName, contextMemberKey (Some ctxType) memberName)
        | _ -> [])
    |> List.groupBy fst
    |> List.choose (fun (memberName, aliased) ->
        match aliased with
        | [ (_, key) ] when List.contains key keys && not (ContextMemberKey.hasPlainNamed memberName keys) -> Some (memberName, key)
        | _ -> None)

/// The types of `expressions`, a definition's value and the lambdas lifted out of it with every expression within
/// them, after the associated types the calls among them pass on to their callees (see
/// `TypedModule.AssociatedArguments`): where `coreIrContextParameters` finds the variables a definition's body names.
let internal bodyTypesOf (exprTypes: Map<NodeId, Ty>) (associatedArguments: Map<NodeId, Map<string, Ty>>) (expressions: Expression list) : Ty list =
    let passedOn =
        expressions
        |> List.collect (fun expr -> associatedArguments |> Map.tryFind expr.Id |> Option.map (Map.values >> List.ofSeq) |> Option.defaultValue [])
    expressions |> List.choose (fun expr -> exprTypes |> Map.tryFind expr.Id) |> List.append passedOn

/// The members of the contexts `name` requires, as the core IR takes them: each with its type, from the context's
/// definition with its parameters as the function's annotation gives them, or as the type checker found the contexts it
/// declares (see `declaredContextArgument`), where that can be worked out. `bodyTypes` is the types of its body (see
/// `bodyTypesOf`), which are read only where its signature leaves an associated type out.
let internal coreIrContextParameters
    (defs: (string * TypeExpr option * Expression) list)
    (contextLayouts: ContextLayouts)
    (functionContextTypes: Map<string, TypeExpr list>)
    (typeLayouts: Map<string, string list>)
    (functionContextRequirements: Map<string, ContextMemberKey list>)
    (typeDefs: Map<string, TypeDefInfo>)
    (definitionTypes: Map<string, Ty>)
    (declaredContexts: Map<string, Ty list>)
    (bodyTypes: Lazy<Ty list>)
    (name: string) =
    // The function's own type variables, by the names its annotation gives them. A context's associated type may be
    // written only in the contexts, `elem` in `[Iter(c)] c -> int`; one its parameters or result write is that one.
    let rec namedVars (ty: Ty) : (string * Ty) list =
        match ty with
        | TyVar { Name = Some varName } -> [ varName, ty ]
        | TyFunc(input, output, contexts) -> List.collect namedVars contexts @ namedVars input @ namedVars output
        | TyContexts _ -> []
        | TyOpenRecord(fields, _) -> fields |> Map.toList |> List.collect (snd >> namedVars)
        | _ -> Ty.children ty |> List.collect namedVars
    let signature =
        match defs |> List.tryFind (fun (defName, _, _) -> defName = name) with
        | Some (_, typeOpt, value) -> unwrapContextType typeOpt value
        | None -> None
    let annotated =
        match signature, definitionTypes |> Map.tryFind name with
        | Some annotation, Some ty -> matchAnnotation annotation ty
        | _ -> []
    // The type variables its signature writes outside its contexts, which each call binds.
    let signatureWrites =
        let rec written (typeExpr: TypeExpr) : string list =
            match typeExpr.Kind with
            | TypeVar varName -> [ varName ]
            | TypeContext _ -> []
            | TypeWithContext(_, inner) -> written inner
            | _ -> TypeExpr.children typeExpr |> List.collect written
        signature |> Option.map (written >> Set.ofList) |> Option.defaultValue Set.empty
    let argumentTy = writtenArgumentType (definitionTypes |> Map.tryFind name |> Option.map namedVars |> Option.defaultValue []) annotated
    // The variables its body's types name, by name, and those of the lambdas lifted out of it, where a member may be
    // called, as `each` is in a `memory` block. The associated types a call in it passes on to its callee are among
    // them: `cursor` in `[Iterable(c)] c -> ()`, whose body has no value of it but calls `loop`, which steps one.
    let bodyVars = lazy (bodyTypes.Value |> List.collect namedVars)
    let contextTypes = functionContextTypes |> Map.tryFind name |> Option.defaultValue []
    // The names of the associated types its contexts write, which another of its contexts may name too, as
    // `ToString(elem)` does in `[Iterable(c), ToString(elem)] c -> ()`.
    let associatedNames =
        contextTypes
        |> List.collect (fun ctxType ->
            match ctxType.Kind with
            | TypeApply(baseName, arguments) ->
                match typeDefs |> Map.tryFind baseName with
                | Some info when info.Parameters.Length = arguments.Length ->
                    arguments
                    |> List.skip (arguments.Length - info.AssociatedTypes.Length)
                    |> List.choose (fun arg -> match arg.Kind with TypeVar varName -> Some varName | _ -> None)
                | _ -> []
            | _ -> [])
        |> Set.ofList
    let declaredArgument = declaredContextArgument (declaredContexts |> Map.tryFind name) contextTypes.Length
    let memberTypes =
        contextTypes
        |> List.indexed
        |> List.collect (fun (contextIndex, ctxType) ->
            let baseName, arguments =
                match ctxType.Kind with
                | TypeApply(baseName, arguments) -> baseName, arguments
                | TypeName baseName -> baseName, []
                | _ -> "unknown", []
            let memberTy (memberName: string) =
                match typeDefs |> Map.tryFind baseName with
                | Some info when info.Parameters.Length = arguments.Length ->
                    // An associated type the function's own type does not write, `elem` in `[Iter(c)] c -> int`, whether
                    // in its own context or another, is the variable of its name in its body's types, which each call binds (see
                    // `TypedModule.AssociatedArguments`). A body checked apart from the def, such as a sequence's step,
                    // names it by the context's own name for it, `elem`, where the signature may name it otherwise. Where
                    // the body has neither, as an unannotated def's body names none, and its signature writes it, as the
                    // inferred `[Iterable(a, b)] a -> Sequence(b)` does, it is a variable of the name the context writes,
                    // apart from the def's own, which each call binds by that name too: held boxed, it would not be the
                    // type a member known at the call has it at (`list.step`'s `a`). The body's types include those of
                    // the lambdas lifted out of it, where a member is often called, as `each` is in a `memory` block, so
                    // one the signature leaves out, `item` in `[Each(c, item)] c -> int`, is found there (#3603). One
                    // nothing names, which no call binds, is held boxed, as a member's own type variables are.
                    let firstAssociated = info.Parameters.Length - info.AssociatedTypes.Length
                    let bodyVar (varName: string) = bodyVars.Value |> List.tryFind (fst >> (=) varName) |> Option.map snd
                    let argumentTys =
                        arguments
                        |> List.mapi (fun index arg ->
                            match argumentTy arg |> Option.orElse (declaredArgument contextIndex index), arg.Kind with
                            | None, TypeVar varName when index >= firstAssociated || associatedNames.Contains varName ->
                                bodyVar varName
                                |> Option.orElse (if index >= firstAssociated then bodyVar info.AssociatedTypes.[index - firstAssociated] else None)
                                |> Option.orElse (
                                    if signatureWrites.Contains varName then Some (TyVar(TyVar.ordinary (System.Int32.MinValue / 4 - index) (Some varName)))
                                    else Some CoreIrLowerTypes.boxedTy)
                            | found, _ -> found)
                    if argumentTys |> List.forall Option.isSome then
                        let parameters = List.zip (info.Parameters |> List.map _.Id) (argumentTys |> List.map Option.get) |> Map.ofList
                        let rec bind (ty: Ty) =
                            match ty with
                            | TyVar v when parameters.ContainsKey v.Id -> parameters.[v.Id]
                            | TyFunc(input, output, contexts) -> TyFunc(bind input, bind output, contexts)
                            | TyRecord(fields, order) -> TyRecord(fields |> Map.map (fun _ -> bind), order)
                            | TyTag(tag, payload) -> TyTag(tag, payload |> Option.map bind)
                            | TyApply(applied, args) -> TyApply(applied, args |> List.map bind)
                            | TyUnion items -> TyUnion(items |> List.map bind)
                            | TyAlias(alias, args, underlying) -> TyAlias(alias, args |> List.map bind, bind underlying)
                            | TyRecursive _
                            | TySelf _ -> Ty.map bind ty
                            | other -> other
                        // A context without parameters has its own type variables boxed, as in its layout.
                        let laidOut = if info.Parameters.IsEmpty then CoreIrLowerTypes.boxOwnVariables else id
                        // A member's own variables, as `k` in `each: [k] (c, [k] elem -> ()) -> ()`, are numbered by the module that
                        // declares the context, so they are given ids no module numbers a variable with, lest one be
                        // read as a variable of this definition's.
                        let ownApart (memberTy: Ty) =
                            let own = Set.difference (TypeEnv.freeTyVars memberTy) (Set.ofSeq parameters.Keys)
                            let apart = own |> Seq.map (fun id -> id, TyVar(TyVar.ordinary (System.Int32.MinValue / 2 - id) None)) |> Map.ofSeq
                            Unifier.apply apart memberTy
                        match Unifier.unalias info.Underlying with
                        | TyRecord(members, _) -> members |> Map.tryFind memberName |> Option.map (calledType info memberName >> ownApart >> bind >> laidOut)
                        | _ -> None
                    else None
                | _ -> None
            (layoutOf typeLayouts baseName |> Option.defaultValue [] |> List.map (fun memberName -> contextMemberKey (Some ctxType) memberName, memberTy memberName))
            @ waitingVersionsOf contextLayouts baseName)
        |> Map.ofList
    let parameters =
        functionContextRequirements.[name]
        |> List.map (fun key ->
            { CoreIrLowerInput.ContextParameter.Key = key
              CoreIrLowerInput.ContextParameter.Name = contextMemberParameter key
              CoreIrLowerInput.ContextParameter.Type = memberTypes |> Map.tryFind key |> Option.flatten })
    parameters, contextMemberAliases functionContextRequirements functionContextTypes typeLayouts name |> Map.ofList
