/// Lowers a whole module to the core IR: each definition that is not generic, the start function, and the
/// specialisations and lifted functions they ask for, one at a time from a queue (see `CoreIrLower.FunctionLowering`).
module Transpiler.Wasm.CoreIrLowerModule

open NyxCompiler
open Parser.Program
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrLowerTypes
open Transpiler.Wasm.CoreIrLowerSyntax
open Transpiler.Wasm.CoreIrLowerInput
open Transpiler.Wasm.LowerReads
open Transpiler.Wasm.CoreIrLowerKnown
open Transpiler.Wasm.CoreIrLowerScope
open Transpiler.Wasm.CoreIrLower

/// The most specialisations one definition has at the types it is called at: a definition that calls itself at ever
/// bigger types (polymorphic recursion) would otherwise have no end of them. A call past the cap goes through one more,
/// with its type arguments' values boxed (see `boxedInstead`), which is slower, since each call converts its arguments
/// and result; so the cap leaves room for a list function, such as `reverseOnto`, which `list.map` and `list.reverse`
/// call, to be specialised at each of the many element types a program has.
let private maxSpecialisations = 64

/// What a call that asks for the specialisation `key`, at `bindings`, one more than the cap allows, calls instead: the
/// definition's specialisation with each of its type arguments' values boxed (`IrBox`), which there is only one of,
/// through a function at the call's own types that converts its arguments and its result (`BoxedCalling`). It is the
/// boxed specialisation's key, its bindings, and its type and the call's, each with the members of the contexts the
/// definition declares, which a call passes after its values. None for a call that can't go that way: one to a
/// specialisation on known members, described types or context variables, or of a definition that isn't a function,
/// takes a tuple where the boxed specialisation takes one value, or declares a context member whose type isn't known.
let private boxedInstead (input: LowerInput) (key: SpecKey) (bindings: Map<int, Ty>) (lowering: Lowering) =
    match lowering, input.DefinitionTypes |> Table.tryFind key.Definition with
    | AsDefined, Some scheme when key.Known.IsEmpty && key.Described.IsEmpty ->
        let typeVars = freeVars scheme |> List.distinct |> List.sort
        let boxedBindings = typeVars |> List.fold (fun acc id -> acc |> Map.add id boxedTy) bindings
        let toIrType = toIrTypeIn input.ContextLayouts
        let declared = input.ContextParameters |> Table.tryFind key.Definition |> Option.map fst |> Option.defaultValue []
        let membersAt (bindings: Map<int, Ty>) =
            declared |> List.map (fun parameter -> parameter.Type |> Option.map (fun ty -> parameter.Key, toIrType (substitute bindings ty)))
        let withMembers (members: (ContextMemberKey * IrType) option list) (ty: IrType) =
            match ty with
            | IrFunction(input, output, [], canWait) when members |> List.forall Option.isSome ->
                Some(IrFunction(input, output, List.choose id members, canWait))
            | _ -> None
        let expected = toIrType (substitute bindings scheme) |> withMembers (membersAt bindings)
        let boxed = toIrType (substitute boxedBindings scheme) |> withMembers (membersAt boxedBindings)
        match expected, boxed with
        | Some(IrFunction(input, _, _, _) as expected), Some(IrFunction(boxedInput, _, _, _) as boxed) when
            key.TypeArguments.Length = typeVars.Length && (valuesOf input).Length = (valuesOf boxedInput).Length
            ->
            Some({ key with TypeArguments = typeVars |> List.map (fun _ -> IrBox) }, boxedBindings, boxed, expected)
        | _ -> None
    | _ -> None

/// A WebAssembly name for a specialisation, such as `id#int` (see `Nanyx.MadeFunctions`): its definition's name, then
/// its type arguments, then `$known` if it is specialised on known context members (see `CoreIrLowerKnown`).
let private specialisationName (key: SpecKey) =
    let specialised = sanitizeIdentifier key.Definition |> Nanyx.MadeFunctions.at (key.TypeArguments |> List.map (IrType.mangle >> sanitizeIdentifier))
    if key.Known.IsEmpty then specialised else Nanyx.MadeFunctions.known specialised

/// Lowers the start function, the definitions that are not generic, and the specialisations and lifted functions they
/// need, and runs `finish` over each function, which may fail (the backend runs nothing: it emits each function once,
/// after the passes that optimise it, in `CodeGen`). A generic definition exists only as
/// its specialisations. In a module with a start function or exports, a definition is lowered only where they reach it,
/// through the functions `named` gives each function to name. What cannot be lowered or finished is in `Failures`,
/// where it is written as far as is known.
let lowerModule (input: LowerInput) (named: Function -> string list) (finish: Function -> 'T) : Lowered<'T> =
    let definitions = input.Definitions |> Map.ofList
    // What lowering a function reads of the definitions (see `LowerReads`).
    let definitionsRead = Table.ofMap "Definitions" definitions
    let moduleLowering = CoreIrLowerCallee.ModuleLowering(input, definitionsRead)
    // What a lowering kept in the cache read, read again (see `LowerCache`).
    let tables =
        rereads input
        |> Map.add definitionsRead.Name definitionsRead.Reread
        |> Map.add "NamedVariables" (fun name -> box (moduleLowering.NamedVariables(unbox<string> name)))
        |> Map.add "DefinitionShape" (fun name -> match moduleLowering.ShapeOf(unbox<string> name) with Some shape -> box shape | None -> null)
        |> Map.add "PrintedVariables" (fun name -> box (moduleLowering.PrintedVariables(unbox<string> name)))
        |> Map.add "TypeId" (fun read -> let ty, view = unbox<Ty * string> read in box (input.TypeIds.Of(ty, view)))
    // The code the cache's replays read anew, paired once for all of them (see `LowerReads.Pairings`).
    let pairings = Pairings()
    let names = System.Collections.Generic.Dictionary<SpecKey, string>()
    // The definitions a function was asked for of, under any key: those `names` has a key of.
    let asked = System.Collections.Generic.HashSet<string>()
    let usedNames = System.Collections.Generic.HashSet<string>(input.Definitions |> Seq.map (fst >> sanitizeIdentifier))
    let specialisationNames = NameSupply(usedNames)
    let pending = System.Collections.Generic.Queue<SpecKey * Map<int, Ty> * Lowering>()
    let counts = System.Collections.Generic.Dictionary<string, int>()
    // Every function lowered, by its key, with the specialisations it calls; or why it could not be.
    let results = System.Collections.Generic.Dictionary<SpecKey, Result<Function * 'T, LowerFailure * SourceSpan option>>()
    let order = ResizeArray<SpecKey>()
    // Where each function was first asked for, which is where it is reported if it can't be lowered and has no place
    // of its own: a `dbg`'s printer, say.
    let requestedAt = System.Collections.Generic.Dictionary<SpecKey, SourceSpan option>()

    let requestSpan (key: SpecKey) =
        match requestedAt.TryGetValue key with
        | true, span -> span
        | _ -> None

    let lowerOne (key: SpecKey) (subst: Map<int, Ty>) (how: Lowering) (functionName: string) =
        // Where the expression being lowered is, once the lowering is made.
        let currentSpan = ref (fun () -> None)
        // A request past the cap goes through the boxed specialisation, which is asked for with no cap. `span` is where
        // the request was made, if known.
        let rec requestWith (capped: bool) (span: SourceSpan option) (specKey: SpecKey) (bindings: Map<int, Ty>) (lowering: Lowering) =
            match names.TryGetValue specKey with
            | true, existing -> existing
            | _ ->
                let defName = specKey.Definition
                let count = match counts.TryGetValue defName with | true, n -> n | _ -> 0
                if capped && count >= maxSpecialisations then
                    match boxedInstead input specKey bindings lowering with
                    // The boxed specialisation itself, which the body of another one can ask for, is lowered as it is.
                    | Some(boxedKey, boxedBindings, _, _) when boxedKey = specKey -> requestWith false span boxedKey boxedBindings AsDefined
                    | Some(boxedKey, boxedBindings, boxedTy, expectedTy) ->
                        let boxed = requestWith false span boxedKey boxedBindings AsDefined
                        let through = SpecKey.plain $"__boxed_{boxed}_{IrType.mangle expectedTy}" []
                        requestWith false span through Map.empty (BoxedCalling(boxed, boxedTy, expectedTy))
                    | None -> cannot $"more than {maxSpecialisations} specialisations of '{defName}'"
                else
                    counts.[defName] <- count + 1
                    // A lifted function of a definition that is not generic keeps its own name.
                    let candidate =
                        if specKey.TypeArguments.IsEmpty && specKey.Known.IsEmpty then sanitizeIdentifier defName
                        else
                            specialisationNames.Fresh(specialisationName specKey)
                    names.[specKey] <- candidate
                    asked.Add specKey.Definition |> ignore
                    requestedAt.[specKey] <- span |> Option.orElse (requestSpan key)
                    pending.Enqueue((specKey, bindings, lowering))
                    candidate
        // A cache of the lowering asks for the same functions again when it replays it (see `LowerCache`).
        let request (specKey: SpecKey) (bindings: Map<int, Ty>) (lowering: Lowering) =
            let span = currentSpan.Value ()
            let name = requestWith true span specKey bindings lowering
            Recording.NoteEach("Request", box (specKey, bindings, lowering, span), box name)
            name
        let rereads =
            tables
            |> Map.add "Request" (fun read ->
                let specKey, bindings, lowering, span = unbox<SpecKey * Map<int, Ty> * Lowering * SourceSpan option> read
                box (requestWith true span specKey bindings lowering))
        order.Add key
        let lowering = FunctionLowering(input, definitionsRead, moduleLowering, subst, key, request)
        currentSpan.Value <- fun () -> lowering.CurrentSpan
        // The start function and `__describe` read what no table writes down, the module's top-level expressions and
        // every type numbered so far, so they are lowered afresh each time.
        let cacheKey = if LowerCache.Enabled && how <> AsStart && how <> Describing then Some(key, subst, how, functionName) else None
        let lowered () =
            match cacheKey with
            | Some cacheKey ->
                match LowerCache.tryReplay cacheKey (replayed pairings rereads) with
                | Some func -> func
                | None -> LowerCache.recording cacheKey (fun () -> lowering.Function how key.Definition functionName key.TypeArguments)
            | None -> lowering.Function how key.Definition functionName key.TypeArguments
        let attempt () =
            try
                let func = lowered ()
                Ok (func, finish func)
            with
            | CannotLower reason -> Error (NotYet reason, lowering.CurrentSpan)
            | InternalError reason
            | Failure reason -> Error (Internal reason, lowering.CurrentSpan)
            | ex -> Error (Internal ex.Message, lowering.CurrentSpan)
        // A definition that holds errors deferred to run time may be what cannot be lowered because of them (a value of
        // no known type to interpolate, say): it reports them as soon as it is called instead.
        let messages =
            match definitions |> Map.tryFind key.Definition with
            | Some expr when how <> AsStart -> deferredMessages expr
            | _ -> []
        let trapped (messages: string list) (deferred: bool) =
            let trap = FunctionLowering(input, definitionsRead, moduleLowering, subst, key, request)
            try
                let func = trap.Trap how key.Definition functionName key.TypeArguments messages deferred
                Ok (func, finish func)
            with
            | CannotLower reason -> Error (NotYet reason, None)
            | InternalError reason
            | Failure reason -> Error (Internal reason, None)
        results.[key] <-
            // A context member nothing reads is never called: what it would call is not lowered (see `UnreadMembers`).
            if input.UnreadMembers.Contains key.Definition then
                trapped [ $"The compiler found that nothing calls the context member '{key.Definition}', but something did: report it at https://github.com/nanyx-lang/nanyx/issues" ] false
            else
            match attempt () with
            | Error _ when not messages.IsEmpty -> trapped messages true
            | result -> result

    // Lowers `key`, then the specialisations and lifted functions it asks for, and those they ask for.
    let lowerWithRequests (key: SpecKey) (subst: Map<int, Ty>) (how: Lowering) (functionName: string) =
        lowerOne key subst how functionName
        while pending.Count > 0 do
            let key, bindings, how = pending.Dequeue()
            lowerOne key bindings how names.[key]

    let isGeneric (name: string) =
        match input.DefinitionTypes |> Table.tryFind name with
        | Some ty -> not (freeVars ty).IsEmpty
        | None -> false

    if not input.TopLevel.IsEmpty then
        lowerWithRequests (SpecKey.plain startFunctionName []) Map.empty AsStart startFunctionName

    // A generic definition is only lowered at the type arguments it is used at, and a lifted function where a closure
    // over it is made: what it captures is known there. A definition that declares contexts is lowered in its own form
    // only where a call asks for it (a function value, or a caller that does not know the instance), since a caller that
    // knows the instance calls a specialisation on it instead.
    let lowersAsDefined (name: string) =
        not (input.Lifted.ContainsKey name) && not (isGeneric name) && not (input.ContextParameters.ContainsKey name)
    let lowerDefinition (name: string) =
        if lowersAsDefined name && not (results.ContainsKey (SpecKey.plain name [])) then
            lowerWithRequests (SpecKey.plain name []) Map.empty AsDefined (sanitizeIdentifier name)
    // A module with a start function or exports runs only what they reach (see `CoreIrReach.reachedFrom`), so any other
    // definition is lowered once a function lowered names it; one without either keeps every definition.
    let reachesOnly = not (input.TopLevel.IsEmpty && input.Exported.IsEmpty)
    let bySanitized = input.Definitions |> List.map (fun (name, _) -> sanitizeIdentifier name, name) |> dict
    let mutable scanned = 0
    // Lowers each definition a function lowered since the last time names, and those they name.
    let lowerNamed () =
        while scanned < order.Count do
            match results.[order.[scanned]] with
            | Ok (func, _) ->
                for name in named func do
                    match bySanitized.TryGetValue name with
                    | true, definition -> lowerDefinition definition
                    | _ -> ()
            | Error _ -> ()
            scanned <- scanned + 1
    if not reachesOnly then
        for (name, _) in input.Definitions do
            lowerDefinition name
    else
        input.Exported |> List.iter lowerDefinition
        lowerNamed ()

    // A definition may be generic only because an error left its type open. Unless it was specialised, it is lowered
    // with its type variables defaulted, so that it still exists, and reports its errors when it is called.
    for (name, expr) in input.Definitions do
        if not (input.Lifted.ContainsKey name) && isGeneric name && not (asked.Contains name) && not (deferredMessages expr).IsEmpty then
            lowerWithRequests (SpecKey.plain name []) Map.empty AsDefined (sanitizeIdentifier name)

    // The descriptions of the types the module's `Type` values stand for, once every function that numbers one is
    // lowered (see `CoreIrLowerTypeMatch`), and the definitions they name: the functions of the fields' defaults.
    if input.TypeIds.Count > 0 then
        let describe = CoreIrLowerTypeMatch.describeFunction
        lowerWithRequests (SpecKey.plain describe []) Map.empty Describing describe
        if reachesOnly then lowerNamed ()

    let lowered =
        order
        |> Seq.distinct
        |> Seq.choose (fun key -> match results.[key] with Ok lowered -> Some (key, lowered) | Error _ -> None)
        |> List.ofSeq
    let isRoot (key: SpecKey) = key.TypeArguments.IsEmpty && key.Known.IsEmpty
    { Roots =
        lowered
        |> List.filter (fst >> isRoot)
        |> List.map (fun (key, lowered) -> key.Definition, lowered)
        |> Map.ofList
      Specialisations =
        lowered
        |> List.filter (fst >> isRoot >> not)
        |> List.groupBy (fun (key, _) -> key.Definition)
        |> List.map (fun (name, items) -> name, items |> List.map snd)
        |> Map.ofList
      Failures =
        order
        |> Seq.distinct
        |> Seq.choose (fun key ->
            match results.[key] with
            | Error (reason, span) ->
                let definitionSpan = definitions |> Map.tryFind key.Definition |> Option.map _.Span
                Some (key.Definition, reason, span |> Option.orElse definitionSpan |> Option.orElse (requestSpan key))
            | Ok _ -> None)
        |> List.ofSeq }
