namespace NyxCompiler

open Parser.Program
open NyxCompiler.InferState

/// A `use` may give a context's member a lambda that needs more contexts than the member's type declares, as
/// `use Log(log = { m -> println(m) })` does for `log: string -> ()`. The member keeps its declared type, so `m` takes
/// `string` from it, and the contexts the lambda needs besides are required where the `use` is written, as a Koka or
/// Flix handler's clauses add their effects to the place where the handler is installed: by the lambda the `use` is in,
/// a `memory` block's among them, unless a `use` in that lambda loads them, as a call there is (#3804). Like any lambda, it is checked
/// where it is made against the contexts there (see `LambdaContexts`), so it runs with the instances in scope at the
/// `use`, and the backend's `CoreIrLowerMembers.coerce` captures them where it is given. A function given by its name,
/// `use Log(log = shout)`, is taken in the same way when an instance of each context it needs besides is in scope
/// there (#1265). An instance of a parameterised context, `use Yield(b)(yield = { x -> found := ... })`, is taken in the
/// same way (see `fitInstance`).
///
/// Only an instance written at the `use` itself: one built as a value, `def inst = Log(log = ...)`, has nowhere to say
/// what it needs.
module internal UseDischarge =
    /// `state` with `value`, the instance a `use` loads, marked as written at the `use` when it is a call, or, for
    /// `use C(T)(members)`, its members (see `UseInstanceSyntax`).
    let mark (value: Expression) (state: InferState) : InferState =
        match value.Kind with
        | FunctionCall _ -> { state with UseInstances = state.UseInstances.Add value.Id }
        | UseInstanceSyntax.Instance(_, members) -> { state with UseInstances = state.UseInstances.Add members.Id }
        | _ -> state

    /// The error for a `use` of `value`, unless it is a context's constructor, `use Log(...)` or `use C(T)(...)`: a `use`
    /// loads only a declared context, so loose members are never in scope. A name a lambda binds with `context l`, the
    /// one other thing a `use` loads, is loaded before this is asked (see `ContextNames.loaded`). A call of a name that
    /// is not in scope at all, a context misspelt or not imported, is an unknown context, reported at the name with the
    /// contexts in scope closest to it, or the import that brings it in.
    let notLoadable (env: TypeEnv) (state: InferState) (value: Expression) : Diagnostic list =
        match value.Kind with
        | UseInstanceSyntax.Instance _ -> []
        | FunctionCall(name, _, _) when state.TypeDefs |> Map.tryFind name |> Option.exists _.IsContext -> []
        | FunctionCall(name, nameSpan, _) when (TypeResolution.tryFindTypeDef name state).IsNone && not (state.ContextDefs.ContainsKey name) && (TypeEnv.tryFind name env).IsNone ->
            let contexts =
                state.TypeDefs
                |> Map.filter (fun contextName info -> info.IsContext && not (state.HiddenTypeNames.Contains contextName))
                |> Map.keys
            [ StandardLibraryImports.unknown state.StandardLibraryImports.Value DiagnosticCodes.UnknownContext
                  (nameSpan |> Option.defaultValue value.Span) $"'{name}' is not a context in scope" contexts name ]
        | _ ->
            [ Diagnostics.at DiagnosticCodes.UseOfNonInstance value.Span
                  "`use` loads a context's constructor, as in `use Log(...)`, or a name bound with `context`" ]

    /// Whether every member of `ctx`, a plain context, is bound in `env` as the context's: an instance of it is in scope.
    let private inScope (env: TypeEnv) (state: InferState) (ctx: Ty) : bool =
        match ctx with
        | FunctionContexts.PlainContext name ->
            match state.TypeDefs |> Map.tryFind name with
            | Some info when info.IsContext && not info.Members.IsEmpty ->
                info.Members |> Map.forall (fun memberName _ -> LambdaContexts.contextOfMember env state memberName = Some name)
            | _ -> false
        | _ -> false

    /// Whether `ctx` is the standard library's `Async`, which a function requires to wait.
    let private isAsync (state: InferState) (ctx: Ty) : bool =
        match ctx with
        | FunctionContexts.PlainContext name ->
            state.TypeDefs
            |> Map.tryFind name
            |> Option.exists (fun info -> info.IsContext && info.Name = "Async" && info.Home = StandardLibraryModule ModuleOrigin.asyncName)
        | _ -> false

    /// The error for `value`, a function of the type `given` that waits, given in a `use` for the member `name`, whose
    /// type `memberTy` does not require `Async`.
    let private waitsWhereMemberDoesNot (name: Identifier) (value: Expression) (given: Ty) (memberTy: Ty) =
        let shown = Unifier.tyToDisplayString Ascii
        Diagnostics.at DiagnosticCodes.ContextsNotAllowed value.Span
            $"'{name}' is given '{shown given}', which waits, but its type '{shown memberTy}' does not require 'Async', so what calls it would not wait for it: write `[Async]` on the member's type, as in `{name}: [Async] ...`"

    /// The input of `call`, which makes a context whose members are `underlying` from `args`, as one that fits it:
    /// `inputTy`, the type of the arguments, with each member that a `use` gives a lambda, or a function by its name,
    /// taking the contexts the member's type declares. And `state` with the contexts those functions need besides used
    /// where the `use` is written, as a call there would use them. A lambda is checked against the contexts in `env`
    /// where it is made; a function named needs an instance of each in scope there, or it keeps its type. A member whose
    /// type has a context variable keeps the function's type, which binds the variable. Any other call keeps `inputTy`,
    /// so a function that needs more is NYX0227 there. So is a function that waits, given for a member whose type does
    /// not require `Async`: whoever calls the member through the instance would not wait for it (#3491).
    let fit (env: TypeEnv) (state: InferState) (call: Expression) (underlying: Ty) (args: Expression list) (inputTy: Ty) : Ty * InferState =
        match args, recordFieldsOf (resolveSoFar state inputTy), recordFieldsOf underlying with
        | [ Kind (RecordExpr fields) ], Some given, Some members when state.UseInstances.Contains call.Id ->
            let functions =
                fields
                |> List.choose (function
                    | NamedField(name, (Kind (Lambda _) as value)) -> Some (name, value, true)
                    | NamedField(name, (Kind (IdentifierExpr _) as value)) -> Some (name, value, false)
                    | _ -> None)
            let fitted, extras, state =
                functions
                |> List.fold (fun (fitted: Map<string, Ty>, extras, state) (name, value, isLambda) ->
                    match fitted |> Map.tryFind name |> Option.map Unifier.unalias, members |> Map.tryFind name |> Option.map Unifier.unalias with
                    | Some (TyFunc(input, output, needs) as given), Some (TyFunc(_, _, declared) as memberTy) when declared |> List.forall (function TyVar _ -> false | _ -> true) ->
                        let declared = declared |> List.map (resolveSoFar state)
                        let more = needs |> List.map (resolveSoFar state) |> List.filter (fun ctx -> not (List.contains ctx declared))
                        if more |> List.exists (isAsync state) then
                            // It fails where it is given, and the trap in its place, like the instance, is of the
                            // member's type, so the backend has no function that waits to hold as one that doesn't.
                            let error = waitsWhereMemberDoesNot name value (resolveSoFar state given) (resolveSoFar state memberTy)
                            let fittedTy = TyFunc(input, output, declared)
                            let failed = FailedCalls.failed value [ error ] { state with ExprTypes = state.ExprTypes |> Map.add value.Id fittedTy }
                            fitted |> Map.add name fittedTy, extras, failed
                        elif isLambda || more |> List.forall (inScope env state) then
                            fitted |> Map.add name (TyFunc(input, output, declared)), extras @ more, state
                        else
                            fitted, extras, state
                    | _ -> fitted, extras, state) (given, [], state)
            TyRecord(fitted, FieldOrder(fields |> List.choose (function NamedField(name, _) -> Some name | PositionalField _ -> None))),
            LambdaContexts.recordUnsupplied env (List.distinct extras) state
        | _ -> inputTy, state

    /// The type of `members`, the members of `use C(T)(members)`, inferred as `valueTy`, as one that fits `declaredTy`,
    /// the context at its types, as `fit` fits a constructor call's, with `state` using what they need besides where the
    /// `use` is written. Any other def's value keeps its type.
    let fitInstance (env: TypeEnv) (state: InferState) (name: Identifier) (members: Expression) (declaredTy: Ty) (valueTy: Ty) : Ty * InferState =
        if name = UseInstanceSyntax.name then fit env state members (resolveSoFar state declaredTy) [ members ] valueTy
        else valueTy, state
