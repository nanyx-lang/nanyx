/// Bounded types: a type whose parameters must have certain contexts, as `type [Num(a)] Length(a) = (base: a)` says
/// (see `TypeDefModifier.Bound`). The bound is only a requirement on the type's arguments. It is never in scope in the
/// type's body, and a value of the type carries no instance, so a bound can't make a context available to anything.
/// It must name contexts applied to the type's own parameters; each argument the type is written with, and each one
/// its constructor is called at, must have them, from the type itself: an instance a `use` loads doesn't count, since
/// one can have effects, which a bound would hide from every signature that names the type.
module NyxCompiler.TypeBounds

open Parser.Program
open NyxCompiler
open NyxCompiler.InferState
open NyxCompiler.TypeResolution

/// The context `context` is applied to, as the type `info`'s bound writes it, by each name's place among the type's
/// parameters: none if a name is not one of them, which `definitionErrors` reports.
let private parameterIndices (info: TypeDefInfo) (context: BoundContext) : int list option =
    let names = info.Parameters |> List.map _.Name
    let indices = context.Arguments |> List.map (fun argument -> names |> List.tryFindIndex ((=) (Some argument)))
    if indices |> List.forall Option.isSome then Some (List.choose id indices) else None

/// A bound's context as it is written, `Num(a)`.
let private written (context: BoundContext) =
    match context.Arguments with
    | [] -> context.Context
    | arguments -> $"""{context.Context}({String.concat ", " arguments})"""

/// The errors in the bound of the type `name`, declared with `modifiers` and `parameters`: each context of it must be a
/// context, applied to as many of the type's own parameters as it takes. A context applied to none, such as
/// `[Console]`, would say nothing about the type, and a context's own declaration can't have a bound yet.
let internal definitionErrors (state: InferState) (name: Identifier) (modifiers: TypeDefModifier list) (parameters: (Identifier * TypeExpr option) list) : Diagnostic list =
    let parameterNames = parameters |> List.map fst
    let example = $"type [Num(a)] {Names.written name}(a)"
    let error (context: BoundContext) message =
        Diagnostics.at DiagnosticCodes.InvalidTypeBound context.Span message |> Diagnostics.about name
    let contextErrors (context: BoundContext) =
        match tryFindTypeDef context.Context state with
        | None
        | Some { IsContext = false } ->
            [ error context $"'{context.Context}' isn't a context: a bound names the contexts the type's parameters must have, as in `{example}`" ]
        | Some _ when context.Arguments |> List.forall (fun argument -> not (List.contains argument parameterNames)) ->
            [ error context
                  $"`{written context}` names none of '{name}''s parameters: a bound says which contexts the type's parameters must have, as in `{example}`, and gives the type's values nothing" ]
        | Some info ->
            let notParameters =
                context.Arguments
                |> List.filter (fun argument -> not (List.contains argument parameterNames))
                |> List.map (fun argument -> error context $"'{argument}' isn't one of '{name}''s parameters: a bound applies its contexts to the type's own parameters")
            let takes = info.Parameters.Length - info.AssociatedTypes.Length
            let types = if takes = 1 then "type" else "types"
            let count =
                if context.Arguments.Length <> takes then
                    [ error context $"'{context.Context}' takes {takes} {types}, and `{written context}` gives it {context.Arguments.Length}" ]
                else []
            notParameters @ count
    match TypeDefModifier.bound modifiers with
    | [] -> []
    | first :: _ when List.contains Context modifiers ->
        [ error first $"The context '{name}' can't have a bound: only a type's parameters can be bounded" ]
    | contexts -> contexts |> List.collect contextErrors

/// The arguments `ty`, a type `info` defines, is applied to: its parameters', in order.
let private argumentsOf (info: TypeDefInfo) (ty: Ty) : Ty list option =
    match ty with
    | TyAlias(_, args, _)
    | TyNominal(_, args, _, _) when args.Length >= info.Parameters.Length -> Some (List.truncate info.Parameters.Length args)
    | _ -> None

/// The context of `info`'s bound that `args`, the type's arguments, have no instance of, if there is one, with the
/// arguments it is applied to.
let private outside (env: TypeEnv) (state: InferState) (info: TypeDefInfo) (args: Ty list) : (BoundContext * Ty list) option =
    info.Bound
    |> List.tryPick (fun context ->
        match parameterIndices info context with
        | Some indices ->
            let applied = indices |> List.map (fun index -> resolveSoFar state args[index])
            let concrete = applied |> List.forall (fun ty -> (TypeEnv.freeTyVars ty).IsEmpty)
            if concrete && not (ContextInstances.hasInstanceFromType env state (WrittenContexts.canonical state context.Context) applied) then
                Some (context, applied)
            else None
        | None -> None)

/// The error for the type `info` defines, applied to `args`, which `context` of its bound doesn't hold of, at `span`.
let private outsideError (span: SourceSpan) (info: TypeDefInfo) (context: BoundContext) (args: Ty list) (what: string) =
    let parameters = $"""{info.Name}({info.Parameters |> List.choose _.Name |> String.concat ", "})"""
    let applied = args |> List.map Unifier.tyToString |> String.concat ", "
    let declared = $"""type [{info.Bound |> List.map written |> String.concat ", "}] {parameters}"""
    Diagnostics.at DiagnosticCodes.TypeArgumentOutsideBound span
        $"{what} '{info.Name}' at {applied}, which has no instance of '{context.Context}' of its own: `{declared}` requires `{written context}` of the type itself, and a `use` can't supply it"
    |> Diagnostics.about info.Name

/// Whether `typeExpr` names a type variable or a part left to inference anywhere in it.
let rec private isGeneric (typeExpr: TypeExpr) : bool =
    match typeExpr.Kind with
    | TypeVar _
    | TypeHole -> true
    | TypeName name when Names.isTypeVariable name -> true
    | _ -> TypeExpr.children typeExpr |> List.exists isGeneric

/// The errors for the bounded types written in `module'` with arguments outside their bounds, `Length(string)`: each
/// argument written with no type variable in it, wherever a type is written.
let internal writtenErrors (env: TypeEnv) (state: InferState) (module': Module) : Diagnostic list =
    let rec errorsIn (typeExpr: TypeExpr) : Diagnostic list =
        let own =
            match typeExpr.Kind with
            | TypeApply(name, args) when not (List.exists isGeneric args) ->
                match tryFindTypeDef name state with
                | Some info when not info.Bound.IsEmpty ->
                    let ty, _ = typeExprToTy state typeExpr
                    argumentsOf info ty
                    |> Option.bind (outside env state info)
                    |> Option.map (fun (context, applied) -> outsideError typeExpr.Span info context applied "This type writes")
                    |> Option.toList
                | _ -> []
            | _ -> []
        own @ (TypeExpr.children typeExpr |> List.collect errorsIn)
    SyntaxTree.writtenTypes module'
    |> List.collect (fun written -> errorsIn written.Type)
    |> List.distinctBy (fun diagnostic -> diagnostic.Span)

/// The errors for the calls of bounded types' constructors that made one with arguments outside its bound (see
/// `InferState.PendingBounds`): `Length(base = "x")` makes a `Length(string)`.
let internal constructorErrors (env: TypeEnv) (state: InferState) : Diagnostic list =
    state.PendingBounds
    |> List.rev
    |> List.choose (fun (span, info, made) ->
        argumentsOf info (resolveSoFar state made)
        |> Option.bind (outside env state info)
        |> Option.map (fun (context, applied) -> outsideError span info context applied "This makes"))
