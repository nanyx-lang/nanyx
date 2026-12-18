/// Where a def that writes no type needs the contexts it is inferred to require (see `InferState.ContextNeeds`): what
/// runs such a def may fix the contexts it has, as a host fixes its entry point's and the test host a test's. A context
/// it doesn't provide is then reported at each call that needs it, as one a def's written type doesn't declare is.
module internal NyxCompiler.ContextNeeds

open Parser.Program
open NyxCompiler.InferState

/// The name of the context `context`, as its type names it: `Console`, `main.transactions.Tx`.
let contextName (context: Ty) =
    match context with
    | TyNominal({ Name = name }, _, _, _)
    | TyAlias(name, _, _)
    | TyApply(name, _) -> Some name
    | _ -> None

/// Whether the contexts named `name` and `other` are one context, as `state` knows them: the module may name a context
/// otherwise than a type made elsewhere does (`Tx`, `main.transactions.Tx`).
let sameContext (state: InferState) (name: string) (other: string) =
    name = other
    || match TypeResolution.tryFindTypeDef name state, TypeResolution.tryFindTypeDef other state with
       | Some info, Some otherInfo -> TypeDefInfo.nominalId info = TypeDefInfo.nominalId otherInfo
       | _ -> false

/// The shortest name the module knows the context `name` by: `Tx` for `main.transactions.Tx`, where it imports it.
let private shortestName (state: InferState) (name: string) =
    match TypeResolution.tryFindTypeDef name state with
    | Some info ->
        state.TypeDefs
        |> Map.toSeq
        |> Seq.filter (fun (other, otherInfo) -> not (state.HiddenTypeNames.Contains other) && TypeDefInfo.nominalId otherInfo = TypeDefInfo.nominalId info)
        |> Seq.map fst
        |> Seq.append [ name ]
        |> Seq.minBy String.length
    | None -> name

/// The contexts the def `defName` needs at calls in its body for which `isProvided` is false, each by the shortest name
/// the module knows it by, with those calls in the order they are written: what each call is ("'f' requires") and where.
let unprovided (state: InferState) (defName: string) (isProvided: string -> bool) : (string * (string * SourceSpan) list) list =
    state.ContextNeeds
    |> Map.tryFind defName
    |> Option.defaultValue Map.empty
    |> Map.toList
    |> List.filter (fst >> isProvided >> not)
    |> List.fold (fun (merged: (string * (string * SourceSpan) list) list) (name, calls) ->
        match merged |> List.tryFindIndex (fun (other, _) -> sameContext state name other) with
        | Some index ->
            let other, before = merged.[index]
            merged |> List.updateAt index (other, before @ calls |> List.distinctBy snd)
        | None -> merged @ [ name, calls ]) []
    |> List.map (fun (name, calls) -> shortestName state name, calls |> List.sortBy (fun (_, span) -> span.Start))
    |> List.sortBy (fun (_, calls) -> calls |> List.map (fun (_, span) -> span.Start) |> List.min)

/// Whether every one of `contexts` that `isProvided` is false for is among `needs`, as `unprovided` gives them: the
/// calls then say all there is to say of what the def requires.
let covers (state: InferState) (needs: (string * (string * SourceSpan) list) list) (isProvided: string -> bool) (contexts: Ty list) =
    contexts
    |> List.choose contextName
    |> List.filter (isProvided >> not)
    |> List.forall (fun name -> needs |> List.exists (fun (need, _) -> sameContext state name need))

/// How to give a call the context `context` that what runs the def around it doesn't: a scoped one is supplied by a
/// call, and any other is loaded with `use`, a protected or private one only as an instance its own module makes.
let howToSupply (state: InferState) (context: string) =
    match TypeResolution.tryFindTypeDef context state with
    | Some info when info.IsScoped -> $"make the call inside a call that supplies '{context}'"
    | Some info when info.IsPrivate || info.IsNominal -> $"load an instance of '{context}' that its own module makes with `use`"
    | _ -> $"load an instance of '{context}' with `use`"

/// The contexts among `missing`, which `provided` doesn't hold, that the def `defName` needs at calls in its body, as
/// `unprovided` gives them, if those calls are where it needs every one of them.
let ofMissing (state: InferState) (defName: string) (provided: Set<string>) (missing: string list) =
    let isProvided name = provided |> Set.exists (sameContext state name)
    let needs = unprovided state defName isProvided
    let covered = missing |> List.forall (fun name -> needs |> List.exists (fun (need, _) -> sameContext state name need))
    if needs.IsEmpty || not covered then None else Some needs
