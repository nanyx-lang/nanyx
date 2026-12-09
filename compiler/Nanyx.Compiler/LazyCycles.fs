/// A lazy value whose function can reach the lazy value itself (#3903): `rec ones = lazy { Stream(1, ones) }`, or a
/// top-level value read by its own lazy value's function, directly or through the functions it calls. Worked out, it
/// would hold the cell that holds it, a cycle that counting never frees, since counting frees a value only because it
/// refers to values made before it (see the Reference counting deep dive). Read while it is being worked out, it would
/// never end. Such recursion goes through a function or a `seq`, whose tails are functions.
module internal NyxCompiler.LazyCycles

open Parser.Program
open NyxCompiler.InferState

/// The error at `at`, where the function of the lazy value `name` names it, or names `through`, a top-level definition
/// that reaches it.
let private error (name: Identifier) (through: Identifier option) (at: SourceSpan) =
    let reaches =
        match through with
        | Some through -> $"reaches '{name}' through '{through}'"
        | None -> $"refers to '{name}' itself"
    Diagnostics.at DiagnosticCodes.LazySelfReference at
        $"The function of the lazy value '{name}' {reaches}, so once worked out it would hold the cell that holds it, and reading it while it is worked out would never end: make the recursion go through a function or a `seq`"
    |> Diagnostics.about name

/// Where `at`, a reference, writes the name it refers to: a call's name, `mk` in `mk()`, or the whole of a name.
let private nameSpan (at: Expression) =
    match at.Kind with
    | FunctionCall(_, Some written, _) -> written
    | _ -> at.Span

/// `state` with an error at each place the value of the local def `name`, `value`, names the def, if the def is written
/// `rec` and is a lazy value: `ty`, its type, as `state` resolves it, is a `Lazy(a)`.
let checkLocal (name: Identifier) (value: Expression) (ty: Ty) (state: InferState) : InferState =
    if LocalRecursion.isRec value && LazyCells.isLazy (Unifier.unalias (resolveSoFar state ty)) then
        match SyntaxTree.freeReferences (LocalRecursion.written value) |> List.filter (fst >> (=) name) with
        | [] -> state
        | references -> { state with FailedExprs = (value.Id, references |> List.map (fun (_, at) -> error name None (nameSpan at))) :: state.FailedExprs }
    else state

/// An error at each place the value of a top-level lazy value of `module'` names a definition that reaches the value
/// again, or the value itself, with the names of the values reported. `typeOf` gives a top-level definition's type, as
/// far as it is known. A cycle among the module's values is an initialisation cycle too (see `InitialisationCycles`),
/// which is this error instead for a lazy value.
let checkTopLevel (typeOf: Identifier -> Ty option) (module': TopLevelItem list) : Diagnostic list * Set<Identifier> =
    let items = Array.ofList module'
    let uses = DefinitionOrder.usesBy SyntaxTree.freeNames module'
    let componentOf = DefinitionOrder.componentsOf uses
    let definition index =
        match items.[index].Kind with
        | Def (ValueDef(_, name, _, value)) -> Some (name, value)
        | _ -> None
    let reported =
        uses
        |> Map.toList
        |> List.choose (fun (index, used) ->
            match definition index with
            | Some (name, value) when typeOf name |> Option.exists (Unifier.unalias >> LazyCells.isLazy) ->
                let cycle =
                    uses
                    |> Map.filter (fun other _ -> componentOf.[other] = componentOf.[index])
                    |> Map.keys
                    |> Seq.choose definition
                    |> Seq.map fst
                    |> Set.ofSeq
                if List.contains index used || cycle.Count > 1 then
                    let errors =
                        SyntaxTree.freeReferences value
                        |> List.filter (fun (referenced, _) -> cycle.Contains referenced)
                        |> List.map (fun (referenced, at) -> error name (if referenced = name then None else Some referenced) (nameSpan at))
                    Some (name, errors)
                else None
            | _ -> None)
    reported |> List.collect snd, reported |> List.map fst |> Set.ofList
