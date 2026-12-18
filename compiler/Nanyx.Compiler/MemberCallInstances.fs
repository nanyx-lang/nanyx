/// A call of a parameterised context's member by its own name, where the context is in scope at several instances, as
/// `hash` is in `[Hash(p), Hash(v)] p, v -> int`: each instance puts the member in scope by its name, and the nearest
/// would hide the others, so the call is of the instance its arguments fit, as if it were written `Hash(v).hash(y)`.
/// It is inferred so, and written so after inference (see `ModuleLinking.writeMemberCallInstances`), so that the backend
/// passes that instance's member (#3609).
module internal NyxCompiler.MemberCallInstances

open Parser.Program
open NyxCompiler
open NyxCompiler.InferState
open NyxCompiler.TypeResolution

/// The instances of the context whose member `name` is in scope by its name in `env`, as a signature or a `use` writes
/// each, when there are several: one only an inferred or a lambda's type gives is written with names of its own, which
/// mean nothing where the call is.
let private instancesOf (env: TypeEnv) (state: InferState) (name: Identifier) : InstanceBinding list =
    let written = state.TypeVars |> Map.keys |> Seq.choose (function WrittenVar varName -> Some varName | ScopeOf _ -> None) |> Set.ofSeq
    let rec namesOnlyWritten (typeExpr: TypeExpr) =
        match typeExpr.Kind with
        | TypeVar varName -> written.Contains varName
        | _ -> TypeExpr.children typeExpr |> List.forall namesOnlyWritten
    match TypeEnv.tryFind name env with
    | Some { ProvidedBy = Some (FromSignature _ | FromUse _) } ->
        let instances =
            env.Instances
            |> List.filter (fun binding ->
                match binding.Context, binding.Provider with
                | TyApply(ctxName, _ :: _), (FromSignature _ | FromUse _) ->
                    tryFindTypeDef ctxName state |> Option.exists (fun info -> info.IsContext && info.Members.ContainsKey name)
                    && namesOnlyWritten binding.Written
                | _ -> false)
            |> List.distinctBy (fun binding -> resolveSoFar state binding.Context)
        match instances with
        | _ :: _ :: _ when instances |> List.map (fun binding -> match binding.Context with TyApply(ctxName, _) -> ctxName | _ -> "") |> List.distinct |> List.length = 1 ->
            instances
        | _ -> []
    | _ -> []

/// Whether the member `name` is in scope in `env` by its name for several instances of its context (see `instancesOf`),
/// so that a call of it is of the one its arguments fit.
let ambiguous (env: TypeEnv) (state: InferState) (name: Identifier) : bool = not (instancesOf env state name).IsEmpty

/// The instance among those `env` has of the context of the member `name` (see `instancesOf`) whose member's input
/// `argTy`, the type of the call's arguments as `state` has them, fits, when it fits only one of them. It fits where it
/// keeps each type variable the signature writes apart from the others and from any other type: they are the
/// callers'.
let picked (env: TypeEnv) (state: InferState) (name: Identifier) (argTy: Ty) : TypeExpr option =
    let written =
        state.TypeVars |> Map.toList |> List.choose (function WrittenVar _, var -> Some var.Id | _ -> None)
    let keepsWrittenApart (subst: Subst) =
        let images = written |> List.map (fun id -> match Unifier.apply subst (TyVar(TyVar.ordinary id None)) with TyVar v -> Some v.Id | _ -> None)
        images |> List.forall Option.isSome && (images |> List.distinct |> List.length) = images.Length
    // The member's type at the instance, as the instance has it in scope.
    let memberTy (binding: InstanceBinding) =
        match binding.Context with
        | TyApply(ctxName, argTys) ->
            match tryFindTypeDef ctxName state |> Option.map (fun info -> info, Unifier.unalias info.Underlying) with
            | Some (info, TyRecord(fields, _)) when info.Parameters.Length = argTys.Length ->
                fields |> Map.tryFind name |> Option.map (Unifier.applyToParameters info.Parameters argTys)
            | _ -> None
        | _ -> None
    let fits (binding: InstanceBinding) =
        match memberTy binding |> Option.map Unifier.unalias with
        | Some (TyFunc(input, _, _)) ->
            match Solving.unify ((argTy, input, Assignable, SourceSpan.none) :: Solving.agreeing state.Constraints) with
            | Ok subst -> keepsWrittenApart subst
            | Error _ -> false
        | _ -> false
    match instancesOf env state name |> List.filter fits with
    | [ binding ] -> Some binding.Written
    | _ -> None

/// `state` with the call at `node` noted as a call of the member of the instance `written`.
let record (node: NodeId) (written: TypeExpr) (state: InferState) : InferState =
    { state with MemberCallInstances = state.MemberCallInstances |> Map.add node written }
