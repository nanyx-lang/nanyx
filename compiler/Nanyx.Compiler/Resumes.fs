namespace NyxCompiler

open Parser.Program

/// A context's capturing member, marked `@resumes(#never | #once | #many)`: its handler is given the rest of the
/// handled code, its continuation, and may resume it as often as the attribute says (see the Effect handlers page).
/// The member's type declares the continuation as its last parameter, a function whose result is the member's, as a
/// workflow's `#bind` member does: `roll: [c] (int, ([c] int -> answer)) -> answer`. The instance a `use` gives is
/// checked against that type as any member's is. Code that calls the member leaves the continuation out, which the
/// compiler makes, and the call's value is what the continuation takes: where a member is in scope by its name, it has
/// the type it is called at, `roll: int -> int` (`calledAs`).
module Resumes =
    /// How often the handler of the member `memberName` of `info`, a context, may resume its continuation, if the
    /// member is a capturing one.
    let resumption (info: TypeDefInfo) (memberName: Identifier) : Resumption option =
        if not info.IsContext then None
        else
            info.FieldAttributes
            |> Map.tryFind memberName
            |> Option.bind (
                List.tryPick (fun attribute ->
                    if attribute.Name <> ResumesSyntax.attribute then None
                    else
                        ResumesSyntax.resumptions
                        |> List.tryPick (fun (tag, resumption) -> if attribute.Arguments = [ "0", "#" + tag ] then Some resumption else None)))

    /// The parameters of a function whose input is `input`: a tuple's items, none for `()`, or the one value.
    let private parameters (input: Ty) : Ty list =
        match Unifier.unalias input with
        | TyRecord(fields, _) when fields.Count >= 2 && WellKnownContexts.isTuple fields -> WellKnownContexts.tupleItems fields
        | TyPrimitive "unit" -> []
        | _ -> [ input ]

    /// The input of a function that takes `parameters`.
    let private inputOf (parameters: Ty list) : Ty =
        match parameters with
        | [] -> TyPrimitive "unit"
        | [ parameter ] -> parameter
        | _ -> TyRecord(parameters |> List.mapi (fun index ty -> string index, ty) |> Map.ofList, FieldOrder.none)

    /// The type a capturing member declared at `declared` is called at: its parameters but the last, the continuation,
    /// and the continuation's parameter as its result, so `[c] (int, ([c] int -> answer)) -> answer` is called as
    /// `int -> int`. It requires what the member does besides what its continuation requires, which is the handled
    /// code's own. None for a type that declares no continuation, which is an error at its attribute.
    let calledAs (declared: Ty) : Ty option =
        match Unifier.unalias declared with
        | TyFunc(input, _, contexts) ->
            match List.rev (parameters input) with
            | continuation :: others ->
                match Unifier.unalias continuation with
                | TyFunc(given, _, ofContinuation) ->
                    Some (TyFunc(inputOf (List.rev others), given, contexts |> List.filter (fun context -> not (List.contains context ofContinuation))))
                | _ -> None
            | [] -> None
        | _ -> None

    /// The type the member `memberName` of `info`, a context, has where it is in scope by its name, its declared type
    /// being `declared`: the type a capturing member is called at, and any other member's own.
    let inScopeAs (info: TypeDefInfo) (memberName: Identifier) (declared: Ty) : Ty =
        match resumption info memberName with
        | Some _ -> calledAs declared |> Option.defaultValue declared
        | None -> declared

    /// Whether the associated type `name` of the instance of `ctxName` at `argTys` is one the code its `use` handles
    /// fixes: it is among `answers`, what the handlers of the instance's capturing members give (see
    /// `Contexts.answersOfUse`), which is the handled code's value. That code is inferred after the instance, so the
    /// instance's members needn't say what the type is.
    let fixedByHandled (state: InferState.InferState) (answers: Ty list) (ctxName: Identifier) (argTys: Ty list) (name: string) : bool =
        let ofAnswers = answers |> List.map (InferState.resolveSoFar state >> TypeEnv.freeTyVars) |> Set.unionMany
        WrittenContexts.associatedArguments state ctxName argTys
        |> List.exists (fun (associated, ty) -> associated = name && Set.isSubset (TypeEnv.freeTyVars (InferState.resolveSoFar state ty)) ofAnswers)

    /// The capturing members of the contexts among `typeDefs`, each by its symbol, with its context's name and its own.
    let capturingMembers (typeDefs: Map<string, TypeDefInfo>) : Map<SymbolId, string * Identifier> =
        typeDefs
        |> Map.values
        |> Seq.filter (fun info -> info.IsContext)
        |> Seq.collect (fun info ->
            info.Members
            |> Map.toSeq
            |> Seq.filter (fun (memberName, _) -> (resumption info memberName).IsSome)
            |> Seq.map (fun (memberName, symbol) -> symbol, (info.Name, memberName)))
        |> Map.ofSeq
