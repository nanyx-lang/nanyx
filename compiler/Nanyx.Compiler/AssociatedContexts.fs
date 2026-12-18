/// Associated contexts: a context's members of kind `context`, as `effect` is in
/// `context Walk(c) = (effect: context, first: [effect] c -> int)`. `AssociatedTypes` makes each a last parameter of the
/// context, as it does an associated type, and a context variable where the members write it. This module is how an
/// instance built from a type's definitions fixes one: as everything its definitions require in its place, each member
/// allowed to require less, rather than by matching each definition against the one variable in turn, which would make
/// a pure definition and one that prints disagree (see `ContextInstances.synthesizeInstance`).
module internal NyxCompiler.AssociatedContexts

open Parser.Program
open NyxCompiler.InferState

/// The positions among `argTys`, the arguments of the context `ctxName`, of its associated contexts, each with its name.
let positions (state: InferState) (ctxName: Identifier) (argTys: Ty list) : (string * int) list =
    match state.TypeDefs |> Map.tryFind ctxName with
    | Some info when not info.AssociatedContexts.IsEmpty && argTys.Length = info.Parameters.Length ->
        let first = argTys.Length - info.AssociatedTypes.Length
        info.AssociatedTypes
        |> List.mapi (fun index name -> name, first + index)
        |> List.filter (fun (name, _) -> List.contains name info.AssociatedContexts)
    | _ -> []

/// `argTys`, the arguments of the context `ctxName`, but for its associated contexts': those that are types.
let typeArguments (state: InferState) (ctxName: Identifier) (argTys: Ty list) : Ty list =
    match positions state ctxName argTys |> List.map snd with
    | [] -> argTys
    | contexts -> argTys |> List.indexed |> List.filter (fun (index, _) -> not (List.contains index contexts)) |> List.map snd

/// `argTys` with a variable of its own at each of `positions`, for the members to be read at, and those variables by
/// position (see `ownEffects`).
let placeholders (positions: (string * int) list) (argTys: Ty list) (state: InferState) : Ty list * (int * TyVar) list * InferState =
    positions
    |> List.fold (fun (args: Ty list, made, current) (_, index) ->
        match freshVar current with
        | TyVar var as fresh, next -> List.updateAt index fresh args, made @ [ index, var ], next
        | _, next -> args, made, next) (argTys, [], state)

/// `ty` with the context variable `var` replaced, among a function type's contexts, by `by`.
let rec private replacing (var: TyVar) (by: Ty) (ty: Ty) : Ty =
    match ty with
    | TyFunc(input, output, contexts) ->
        let contexts = contexts |> List.map (function TyVar v when v.Id = var.Id -> by | context -> replacing var by context)
        TyFunc(replacing var by input, replacing var by output, FunctionContexts.flatten contexts)
    | TyContexts contexts ->
        TyContexts (contexts |> List.map (function TyVar v when v.Id = var.Id -> by | context -> replacing var by context) |> FunctionContexts.flatten)
    | _ -> Ty.map (replacing var by) ty

/// `memberTy`, a member's type read at `placeholders`, with a variable of the member's own in place of each it writes,
/// and those variables by position: matched against the member's definition, each takes the context variables of the
/// definition's type in the associated context's place. A member that writes none has none.
let ownEffects (placeholders: (int * TyVar) list) (memberTy: Ty) (state: InferState) : Ty * (int * TyVar) list * InferState =
    let written = FunctionContexts.variablesIn memberTy
    placeholders
    |> List.filter (fun (_, placeholder) -> written.ContainsKey placeholder.Id)
    |> List.fold (fun (ty, own, current) (index, placeholder) ->
        match freshVar current with
        | TyVar var as fresh, next -> replacing placeholder fresh ty, own @ [ index, var ], next
        | _, next -> ty, own, next) (memberTy, [], state)

/// The contexts each of `owned` requires in the place of the associated context at `index`, together, each once: what its
/// own variable for it was solved to, and `beyond` of it, the contexts its definition writes that its member's type
/// doesn't declare. A member that doesn't write the associated context adds nothing.
let unionAt (state: InferState) (index: int) (owned: ('m * (int * TyVar) list) list) (beyond: 'm -> Ty list) : Ty list =
    owned
    |> List.collect (fun (member', own) ->
        match own |> List.tryFind (fst >> (=) index) with
        | Some (_, var) -> FunctionContexts.flatten [ resolveSoFar state (TyVar var) ] @ beyond member'
        | None -> [])
    |> List.filter (function TyVar v -> owned |> List.forall (fun (_, own) -> own |> List.forall (fun (_, var) -> var.Id <> v.Id)) | _ -> true)
    |> List.distinct

/// `memberTy` with each of `own`, the member's own variables for the associated contexts, replaced by `unions`, what the
/// instance fixes each as: the member's type as the instance has it, which declares what its definition requires in an
/// associated context's place, so that none of it is beyond the member.
let withUnions (unions: Map<int, Ty list>) (own: (int * TyVar) list) (memberTy: Ty) : Ty =
    own |> List.fold (fun ty (index, var) -> replacing var (TyUnion (unions |> Map.tryFind index |> Option.defaultValue [])) ty) memberTy

/// `state` with the associated context `name` of the instance, at `written`, its argument where the context is
/// required, fixed as `union`, what the instance's definitions require in its place: a variable is solved to it, and a
/// list written in the signature, `effect = [Console]`, must have room for each of it. Where it hasn't, the contexts it
/// has no room for.
let fix (span: SourceSpan) (written: Ty) (union: Ty list) (state: InferState) : Result<InferState, Ty list> =
    let unit = TyPrimitive "unit"
    match FunctionContexts.flatten [ resolveSoFar state written ] with
    | [ TyVar _ as var ] -> Ok (addConstraintAt span var (TyUnion union) state)
    | expected ->
        match FunctionContexts.fit (fun () -> fst (freshVar state)) span union expected with
        | Ok _ -> Ok (addAssignableConstraintAt span (TyFunc(unit, unit, union)) (TyFunc(unit, unit, expected)) state)
        | Error extra -> Error extra

/// The associated contexts among `instanceArgs`, the arguments of an instance of `ctxName` that a callee requiring it
/// as `args` writes, that the callee requires bare as the variables `requiredVariables`, as `loop` requires
/// `Iterable(c)`'s `effect`, which its signature leaves out (see `AssociatedTypes`): what the instance's members require.
let requiredBare (state: InferState) (ctxName: Identifier) (instanceArgs: Ty list) (args: TypeExpr list) (requiredVariables: Set<Identifier>) : Ty list =
    if instanceArgs.Length <> args.Length then []
    else
        positions state ctxName instanceArgs
        |> List.filter (fun (_, index) -> match args.[index].Kind with TypeVar variable -> requiredVariables.Contains variable | _ -> false)
        |> List.map (fun (_, index) -> instanceArgs.[index])

/// Of `bound`, the definitions an instance is built from, by member, the first that requires one of the contexts `used`
/// names: `Cells.step`, which a call the compiler makes, as a `for` loop's, names as what requires them.
let requiringDefinition (env: TypeEnv) (state: InferState) (used: Ty list) (bound: (Identifier * Identifier * Ty) list) : Identifier option =
    let names = used |> List.choose FunctionContexts.contextName |> Set.ofList
    bound
    |> List.tryPick (fun (_, definition, _) ->
        Contexts.contextRequirementsOf env state definition
        |> Option.defaultValue []
        |> List.exists (fun ctx -> match ctx.Kind with TypeName name | TypeApply(name, _) -> names.Contains name | _ -> false)
        |> fun requires -> if requires then Some definition else None)
