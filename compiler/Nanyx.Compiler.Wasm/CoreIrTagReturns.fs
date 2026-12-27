/// A second version of a function that gives a tag union with payloads, for the calls that take the tag apart at once
/// (#2312, see "Returning a tag without its cell" in docs/src/content/deep-dives/memory-management.md). The second
/// version returns the tag's code, and leaves the payload of a tag that has one in a global of the payload's WebAssembly
/// type (see `WasmRuntime.Helpers.returnSlot`), which the caller reads first thing in the arm that matched. So a call
/// such as `match Map.get(m, k) | #some(v) -> ...` allocates no cell for the `#some`. The function itself becomes a
/// wrapper that calls its second version and builds the cell, for every other use of it: a call whose result is kept,
/// passed on or matched otherwise, and a closure over it.
module internal Transpiler.Wasm.CoreIrTagReturns

open System.Collections.Generic
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrRewrite
open Transpiler.Wasm.WasmRuntime

/// The name of the second version of the function `name`.
let partsName (name: string) = Nanyx.MadeFunctions.parts name

/// Whether the function `name` is a second version, which is called only by the module's own code, so never exported.
let isPartsName (name: string) = (Nanyx.MadeFunctions.ofParts name).IsSome

/// The tags of `ty`, each with the type of its payload if it has one, when `ty` is a union of tags at least one of
/// which is a cell: a tag whose payload is packed is a value already (see `CoreIrLayout.packs`).
let private payloadTags (ty: IrType) : (string * IrType option) list option =
    match ty with
    | IrTags tags when tags |> List.exists (snd >> CoreIrLayout.inCell) -> Some tags
    | _ -> None

/// The type the second version of a function that gives `tags` returns: the same tags without their payloads, which
/// are their codes.
let private codesOf (tags: (string * IrType option) list) : IrType = IrTags(tags |> List.map (fun (name, _) -> name, None))

/// The helper that leaves a payload of `ty` in its slot, and the one that takes it from there.
let private slotHelpers (ty: IrType) =
    let width = CoreIrLayout.valueType ty
    Helpers.returnSlotSet width, Helpers.returnSlotTake width

/// The arms of a match on the result of a call, rewritten to match its code and to take the payload of each tag from
/// its slot, given the tags the result can be; none when an arm needs the cell itself: one that binds the whole value,
/// tests the payload against a pattern, has a guard, is a wildcard that may match a tag with a payload, or tests a tag
/// that is not one of `tags`, as an arm case-of-case copied in may (see `CoreIrSimplify`).
let private armsOnCodes (newVar: string -> IrType -> Var) (tags: (string * IrType option) list) (arms: Arm list) : Arm list option =
    let taking (name: string) (bound: Var option) (body: Expr) =
        match tags |> List.tryFind (fst >> (=) name) |> Option.map snd with
        | None -> None
        | Some None -> Some body
        | Some (Some payloadTy) ->
            let _, take = slotHelpers payloadTy
            let taken var body = Some (Expr.letIn var (Expr.make (CallRuntime(take, [], true)) payloadTy) body)
            match bound with
            // The name the pattern bound is a local now, which a `let` binds: the arm reads that.
            | Some var ->
                let local = { var with Kind = Local }
                taken local (mapVars (fun v -> if v.Id = var.Id then local else v) id body)
            // A payload the arm doesn't name is still taken over, and so dropped where it is not used.
            | None -> taken (newVar "__returned" payloadTy) body
    let rec go (remaining: Arm list) (matched: Set<string>) (acc: Arm list) =
        match remaining with
        | [] -> Some (List.rev acc)
        | arm :: rest ->
            match arm.Patterns with
            | [ PTag(name, None) ]
            | [ PTag(name, Some PWildcard) ] ->
                taking name None arm.Body
                |> Option.bind (fun body -> go rest (matched.Add name) ({ Patterns = [ PTag(name, None) ]; Body = body } :: acc))
            | [ PTag(name, Some (PBind var)) ] ->
                taking name (Some var) arm.Body
                |> Option.bind (fun body -> go rest (matched.Add name) ({ Patterns = [ PTag(name, None) ]; Body = body } :: acc))
            | [ PWildcard ] when tags |> List.forall (fun (name, payload) -> matched.Contains name || payload.IsNone) ->
                go rest matched (arm :: acc)
            | _ -> None
    go arms Set.empty []

/// Whether `var` is read anywhere in `e`.
let private reads (var: Var) (e: Expr) =
    e
    |> existsExpr (fun e ->
        (directAtoms e |> List.exists (function AVar v -> v.Id = var.Id | _ -> false))
        || (directVars e |> List.exists (fun v -> v.Id = var.Id)))

/// The calls in `body` of functions in `candidates` whose result a match takes apart at once, as the match
/// `armsOnCodes` makes of it would: `let t = f(args)` followed by `match t`, which reads `t` nowhere else.
let private takenApart (candidates: Map<string, (string * IrType option) list>) (newVar: string -> IrType -> Var) (e: Expr) =
    match e.Kind with
    | Let(result, ({ Kind = Call(name, args) } as call), ({ Kind = Match([ scrutinee ], arms) } as matching)) when
        scrutinee.Id = result.Id && candidates.ContainsKey name ->
        let tags = candidates.[name]
        if arms |> List.exists (fun arm -> reads result arm.Body) then None
        else
            armsOnCodes newVar tags arms
            |> Option.map (fun arms ->
                // A local of its own, though the result may have been a temporary: a match on codes reads its scrutinee
                // once for each arm.
                let code = newVar "__code" (codesOf tags)
                Expr.letIn code { call with Kind = Call(partsName name, args); Type = code.Type } { matching with Kind = Match([ code ], arms) })
    | _ -> None

/// A function whose body gives a value that its second version can't give as its parts. Either a tag with a payload held
/// otherwise than the function's result type holds that tag's, as a value of another union of tags is held alike where
/// it is given as this one (`allSome` gives an element of a `list(#some(int) | #none)` that is a `#none` as its own
/// `#some(list(int)) | #none`). Or the result of a tail call that gives the tag itself, a call of a function value or of
/// a function with no second version: taking it apart would come after the call, which would then use stack (#4329).
exception private NotGivenAsParts

/// Whether a value of `given`, a union of tags, can be taken apart into the parts of a value of `tags`: each of its tags
/// is one of `tags`, with a payload held as that tag's is.
let private givenAs (tags: (string * IrType option) list) (given: IrType) =
    match IrType.unfold given with
    | IrTags givenTags ->
        givenTags
        |> List.forall (fun (name, payload) ->
            match payload, tags |> List.tryFind (fst >> (=) name) |> Option.map snd with
            | None, Some None -> true
            | Some payloadTy, Some (Some declared) -> CoreIrLayout.valueType payloadTy = CoreIrLayout.valueType declared
            | _ -> false)
    | _ -> false

/// `e`, the tail of the body of a function that gives `tags`, as its second version gives it: its code, with the payload
/// left in its slot. A tag made there leaves its payload; a call in tail position of a function that has a second
/// version calls that one; a call that never returns stays as it is; any other value but a call's is taken apart. Raises
/// `NotGivenAsParts` where a value can't be given so, or is what any other tail call gives.
let rec private returningParts (candidates: Map<string, (string * IrType option) list>) (newVar: string -> IrType -> Var) (tags: (string * IrType option) list) (e: Expr) : Expr =
    let codes = codesOf tags
    let go = returningParts candidates newVar tags
    match e.Kind with
    | Let _
    | Do _ ->
        let links, last = Chain.split e
        let last = go last
        Chain.rebuild (fun link following -> { Chain.relink link following with Type = following.Type }) links last
    | If(condition, ifTrue, ifFalse) -> { e with Kind = If(condition, go ifTrue, go ifFalse); Type = codes }
    | Match(scrutinees, arms) -> { e with Kind = Match(scrutinees, arms |> List.map (fun arm -> { arm with Body = go arm.Body })); Type = codes }
    | Atom(ATag name) when tags |> List.contains (name, None) -> { e with Type = codes }
    | MakeTag(name, payload) when givenAs tags (IrTags [ name, Some (atomType payload) ]) ->
        let set, _ = slotHelpers (atomType payload)
        Expr.doThen (Expr.make (CallRuntime(set, [ payload ], false)) IrUnit) { e with Kind = Atom(ATag name); Type = codes }
    | Call(name, args) when candidates |> Map.tryFind name |> Option.exists (fun called -> called |> List.forall (fun tag -> List.contains tag tags)) ->
        { e with Kind = Call(partsName name, args); Type = codes }
    // A value of the empty union never comes: what gives it crashes.
    | _ when e.Type = IrTags [] -> { e with Type = codes }
    | Crash _
    | CrashWith _ -> { e with Type = codes }
    | Call _
    | CallClosure _ -> raise NotGivenAsParts
    | _ when not (givenAs tags e.Type) -> raise NotGivenAsParts
    | _ ->
        let value = newVar "__given" e.Type
        let given = match IrType.unfold e.Type with IrTags givenTags -> givenTags | _ -> []
        let arms =
            given
            |> List.map (fun (name, payload) ->
                match payload with
                | None -> { Patterns = [ PTag(name, None) ]; Body = Expr.make (Atom(ATag name)) codes }
                | Some payloadTy ->
                    let bound = newVar "__payload" payloadTy
                    let set, _ = slotHelpers payloadTy
                    { Patterns = [ PTag(name, Some (PBind bound)) ]
                      Body = Expr.doThen (Expr.make (CallRuntime(set, [ AVar bound ], false)) IrUnit) (Expr.make (Atom(ATag name)) codes) })
        Expr.letIn value e (Expr.make (Match([ value ], arms)) codes)

/// `e` with each call it makes that a match takes apart at once (see `takenApart`) calling the second version of the
/// function it calls. A chain is walked in a loop, and only its values are recursed into.
let rec private rewriteSites (candidates: Map<string, (string * IrType option) list>) (newVar: string -> IrType -> Var) (e: Expr) : Expr =
    let go = rewriteSites candidates newVar
    match e.Kind with
    | Let _
    | Do _ ->
        let links, last = Chain.split e
        let links =
            links
            |> List.map (fun link ->
                match link.Kind with
                | Let(var, value, following) -> { link with Kind = Let(var, go value, following) }
                | Do(value, following) -> { link with Kind = Do(go value, following) }
                | _ -> link)
        let last = go last
        // The call a chain's last link makes, taken apart by the match the chain ends in.
        match List.rev links with
        | lastLink :: before ->
            match takenApart candidates newVar (Chain.relink lastLink last) with
            | Some rewritten -> Chain.rebuild Chain.relink (List.rev before) rewritten
            | None -> Chain.rebuild Chain.relink links last
        | [] -> last
    | _ -> Expr.map go e

/// The names of the second versions `e` calls.
let private partsCalled (e: Expr) : string list =
    e
    |> chooseExprs (fun e ->
        match e.Kind with
        | Call(name, _) when isPartsName name -> Some name
        | _ -> None)

/// `definitions` and `start`, with each call a match takes apart at once calling the second version of the function it
/// calls, the second version of each such function, and the function itself made a wrapper that calls it and builds the
/// cell. Only functions that give a union of tags some of which have payloads are given one, and not those in `excluded`:
/// a state machine (see `CoreIrSplitPoints`), whose result a caller reads only once it has carried on, nor a cached
/// value's (see `CoreIrCachedValues`), which a call reads rather than computes.
/// The tags with payloads each candidate gives, by its name: the functions given a second version.
type private Candidates = Map<string, (string * IrType option) list>

/// A new variable of `func`'s each time it is called, numbered past those it has.
let private newVarIn (func: Function) =
    let mutable next = maxVarId (func.Params |> List.fold (fun highest (var: Var) -> max highest var.Id) 0) func.Body
    fun (name: string) (ty: IrType) ->
        next <- next + 1
        { Id = next; Name = $"{name}{next}"; Kind = Local; Type = ty }

/// `func`, a candidate, a wrapper that calls its second version and builds the cell of what it gives.
let private wrapper (candidates: Candidates) (func: Function) =
    let tags = candidates.[func.Name]
    let newVar = newVarIn func
    let code = newVar "__code" (codesOf tags)
    let arms =
        tags
        |> List.map (fun (name, payload) ->
            match payload with
            | None -> { Patterns = [ PTag(name, None) ]; Body = Expr.make (Atom(ATag name)) func.Result }
            | Some payloadTy ->
                let value = newVar "__payload" payloadTy
                let _, take = slotHelpers payloadTy
                { Patterns = [ PTag(name, None) ]
                  Body = Expr.letIn value (Expr.make (CallRuntime(take, [], true)) payloadTy) (Expr.make (MakeTag(name, AVar value)) func.Result) })
    let call = Expr.make (Call(partsName func.Name, func.Params |> List.map AVar)) code.Type
    { func with Body = Expr.letIn code call (Expr.make (Match([ code ], arms)) func.Result) }

// What `split` makes of each function, kept with it for the candidates it was made for (see `FunctionMemo`): an edit
// that changes no function's result tags leaves the candidates as they were, so a function it didn't touch is made
// nothing of again, and is the same object it was.
let private seenCandidates = FunctionMemo.Interned<Candidates>()

/// The candidates whose second versions can be built, as the object they were the build before: leaving one out makes
/// a new map of the rest, which the functions' rewrites are kept by (see `rewritten`).
let private seenBuildable = FunctionMemo.Interned<Candidates>()

let private cannotBeBuilt =
    FunctionMemo.MemoFor(fun (candidates: Candidates) func ->
        try
            returningParts candidates (newVarIn func) candidates.[func.Name] func.Body |> ignore
            box false
        with NotGivenAsParts -> box true)

let private rewritten = FunctionMemo.MemoFor(fun (candidates: Candidates) func -> { func with Body = rewriteSites candidates (newVarIn func) func.Body })

let private secondVersion =
    FunctionMemo.MemoFor(fun (candidates: Candidates) func ->
        let tags = candidates.[func.Name]
        { func with Name = partsName func.Name; Result = codesOf tags; Body = returningParts candidates (newVarIn func) tags func.Body })

let private wrapped = FunctionMemo.MemoFor wrapper

let private partsCalledIn = FunctionMemo.Memo(fun func -> partsCalled func.Body)

/// With `whoeverCalls`, a development build's, each such function has its second version whether or not a call here
/// takes its tag apart, and stays as it is written beside it, no wrapper: which functions the program has then
/// follows from each function and the functions it calls, and from no caller, as a build a module at a time needs
/// (see Stage 4, in The compiler's architecture). What nothing calls is left out after (see `CoreIrReach`).
let split (whoeverCalls: bool) (excluded: Set<string>) (definitions: Function list) (start: Function option) : Function list * Function option =
    // Those whose second version can be built, given the others': one that can't be built is left out, and so then is
    // one with a tail call to it, until none is left out.
    let rec buildable (candidates: Candidates) =
        let unbuildable =
            definitions |> List.filter (fun func -> candidates.ContainsKey func.Name && unbox<bool> (cannotBeBuilt.Of(candidates, func)))
        if unbuildable.IsEmpty then candidates
        else buildable (unbuildable |> List.fold (fun candidates func -> Map.remove func.Name candidates) candidates)
    let candidates =
        definitions
        |> List.choose (fun func -> if excluded.Contains func.Name then None else payloadTags func.Result |> Option.map (fun tags -> func.Name, tags))
        |> Map.ofList
        |> seenCandidates.Of
        |> buildable
        |> seenBuildable.Of
    if candidates.IsEmpty then definitions, start
    else
        let definitions = definitions |> List.map (fun func -> rewritten.Of(candidates, func))
        let start = start |> Option.map (fun func -> rewritten.Of(candidates, func))
        let parts =
            definitions
            |> List.choose (fun func -> if candidates.ContainsKey func.Name then Some(func.Name, secondVersion.Of(candidates, func)) else None)
            |> Map.ofList
        // The second versions a call reaches, from the functions as they are and through the second versions they call.
        let wanted = HashSet<string>()
        let rec want (name: string) =
            if wanted.Add name then
                match Nanyx.MadeFunctions.ofParts name |> Option.bind (fun first -> parts |> Map.tryFind first) with
                | Some func -> partsCalledIn.Of func |> List.iter want
                | None -> ()
        for func in definitions @ Option.toList start do
            partsCalledIn.Of func |> List.iter want
        let definitions =
            definitions
            |> List.collect (fun func ->
                match parts |> Map.tryFind func.Name with
                | Some second when whoeverCalls -> [ func; second ]
                | Some second when wanted.Contains second.Name -> [ wrapped.Of(candidates, func); second ]
                | _ -> [ func ])
        definitions, start
