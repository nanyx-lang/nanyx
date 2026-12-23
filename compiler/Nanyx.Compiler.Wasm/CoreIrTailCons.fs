/// Recursion in the tail of a constructor, made a loop (#2724; see "Recursion that builds" in
/// `docs/src/content/deep-dives/tail-calls.md`): tail recursion modulo cons. A function that ends by putting the result
/// of a call of itself straight into a new object, `[f(x), ...map(rest, f)]` or `#node(left, x, insert(right, y))`,
/// makes the object first, with a hole where the result goes, and then calls a second version of itself
/// (`MadeFunctions.filling`), which is given the hole's address and fills it rather than returning. The second version
/// calls itself in tail position, so the recursion uses no stack and a list is built front to back in one walk.
///
/// It runs before inlining, so that the first version can be inlined, as it no longer calls itself unless it also did so
/// in tail position; and before counting, which then reuses the cells of a list that dies here as it does anywhere.
///
/// Nothing sees an object with a hole: only this function has it until the hole is filled. A function that can stop (a
/// state machine: `CoreIrSplitPoints.stateMachines`) may be left half way, and its frame dropped with the objects made so
/// far in it. A list's hole is the empty list, so those are a list like any other; another type's hole is no value, so
/// such a function is left alone. One that could be resumed twice would fill the same hole twice: nothing compiles one
/// yet, since a call of a `#many` member is refused, and it has to be left alone here when something does.
module internal Transpiler.Wasm.CoreIrTailCons

open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.WasmRuntime

/// The atoms a constructor puts in the object it makes, each with where it is from the object's pointer; none for
/// anything but a constructor.
let private slots (e: Expr) : (Atom * int) list =
    match e.Kind with
    | CallRuntime(name, [ head; tail ], _) when name = Helpers.listCons -> [ head, -1; tail, CoreIrLayout.tailOffset (atomType head) ]
    | MakeTag(_, payload) when CoreIrLayout.inCell (Some(atomType payload)) -> [ payload, CoreIrLayout.payloadOffset ]
    | MakeRecord fields ->
        let offsets =
            match e.Type with
            | IrRecord types -> CoreIrLayout.offsets (List.map snd types)
            | _ -> fields |> List.map (snd >> atomType) |> CoreIrLayout.offsets
        List.map2 (fun (_, atom) offset -> atom, offset) fields offsets
    | _ -> []

let private isVar (var: Var) (atom: Atom) = match atom with AVar other -> other.Id = var.Id | _ -> false

/// `links` and `last` as the links before a call of `name`, its arguments, and the constructors its result goes into,
/// innermost first, each with the variable that stands for what goes in it and the offset that is at; none if the chain
/// doesn't end so.
///
/// A debug build's function that ends in a value ends with a probe once it has the value (see `CoreIrProbes.around`),
/// which is given back too: the function ends before the call, as one that ends in a call does.
let private consed (name: string) (links: Expr list) (last: Expr) =
    let rec back (reversed: Expr list) (made: Expr) (after: (Expr * Var * int) list) =
        match reversed with
        | { Kind = Let(var, value, _) } :: earlier when var.Kind = Temp ->
            match slots made |> List.filter (fst >> isVar var) with
            | [ _, offset ] when offset >= 0 ->
                let after = (made, var, offset) :: after
                // A value that is a chain, as a payload's record with a string built in it is, is part of this one.
                let inner, value = Chain.split value
                let earlier = List.rev inner @ earlier
                match value.Kind with
                | Call(callee, args) when callee = name -> Some(List.rev earlier, args, after)
                | _ -> back earlier value after
            | _ -> None
        | _ -> None
    match List.rev links, last.Kind with
    | { Kind = Do(({ Kind = Probe _ } as probe), _) } :: { Kind = Let(result, made, _) } :: earlier, Atom(AVar given) when given.Id = result.Id ->
        let inner, made = Chain.split made
        back (List.rev inner @ earlier) made [] |> Option.map (fun (before, args, after) -> before, args, after, Some probe)
    | reversed, _ -> back reversed last [] |> Option.map (fun (before, args, after) -> before, args, after, None)

/// The two versions of `f`, or none if it never puts a call of itself in a constructor.
let private split (f: Function) : Function list option =
    let intoName = Nanyx.MadeFunctions.filling f.Name
    let mutable nextId = CoreIrRewrite.maxVarId (f.Params |> List.fold (fun acc p -> max acc p.Id) 0) f.Body
    let mutable found = false
    let fresh (name: string) (kind: VarKind) (ty: IrType) =
        nextId <- nextId + 1
        { Id = nextId; Name = $"{name}_{nextId}"; Kind = kind; Type = ty }
    let runtime name args returnsValue ty = Expr.make (CallRuntime(name, args, returnsValue)) ty
    let rec go (hole: Var option) (e: Expr) : Expr =
        let resultType = if hole.IsSome then IrUnit else e.Type
        let links, last = Chain.split e
        let rebuild links last = Chain.rebuild (fun link next -> { Chain.relink link next with Type = resultType }) links last
        match consed f.Name links last with
        | Some(before, args, constructors, probe) ->
            found <- true
            // What was computed before the call and is still waiting to be used is computed where it was, into a local.
            let used =
                args @ (constructors |> List.collect (fun (made, _, _) -> CoreIrRewrite.directAtoms made))
                |> List.choose (function AVar v when v.Kind = Temp -> Some v.Id | _ -> None)
                |> Set.ofList
            let locals =
                before
                |> List.choose (fun link ->
                    match link.Kind with
                    | Let(v, _, _) when v.Kind = Temp && used.Contains v.Id -> Some(v.Id, fresh "__before" Local v.Type)
                    | _ -> None)
                |> Map.ofList
            let renamed (v: Var) = locals |> Map.tryFind v.Id |> Option.defaultValue v
            let atom (a: Atom) = match a with AVar v -> AVar(renamed v) | _ -> a
            let before = before |> List.map (fun link -> match link.Kind with Let(v, value, next) -> { link with Kind = Let(renamed v, value, next) } | _ -> link)
            let args = List.map atom args
            let _, holeVar, offset = List.head constructors
            let holeTemp = fresh "__hole" Temp holeVar.Type
            // Each constructor in turn, in a local of its own.
            let cells, _ =
                constructors
                |> List.mapFold (fun (inner: Var) (made, slot, _) ->
                    let made = CoreIrRewrite.mapVars (fun v -> if v.Id = slot.Id then inner else renamed v) id made
                    let cell = fresh "__made" Local made.Type
                    (cell, made), cell) holeTemp
            let at = fresh "__hole_at" Local IrWord
            let innermost, outermost = fst (List.head cells), fst (List.last cells)
            let call hole = { last with Kind = Call(intoName, args @ [ AVar hole ]); Type = IrUnit }
            let ended (next: Expr) = match probe with Some probe -> Expr.doThen probe next | None -> next
            let ending =
                match hole with
                | Some hole -> Expr.doThen (runtime Helpers.holeFill [ AVar hole; AVar outermost ] false IrUnit) (ended (call at))
                | None -> Expr.doThen (call at) (ended (runtime Helpers.holeFilled [ AVar outermost ] true e.Type))
            let (_, first), rest = List.head cells, List.tail cells
            let ending = List.foldBack (fun (cell, made) next -> Expr.letIn cell made next) rest ending
            rebuild before
                (Expr.letIn holeTemp (runtime Helpers.holeEmpty [] true holeTemp.Type)
                    (Expr.letIn innermost first
                        (Expr.letIn at (runtime Helpers.holeAddress [ AVar innermost; AInt(int64 offset) ] true IrWord) ending)))
        | None ->
            match last.Kind, hole with
            | If(condition, ifTrue, ifFalse), _ ->
                rebuild links { last with Kind = If(condition, go hole ifTrue, go hole ifFalse); Type = resultType }
            | Match(scrutinees, arms), _ ->
                rebuild links { last with Kind = Match(scrutinees, arms |> List.map (fun arm -> { arm with Body = go hole arm.Body })); Type = resultType }
            | _, None -> e
            | Call(name, args), Some hole when name = f.Name -> rebuild links { last with Kind = Call(intoName, args @ [ AVar hole ]); Type = IrUnit }
            | Atom value, Some hole -> rebuild links (runtime Helpers.holeFill [ AVar hole; value ] false IrUnit)
            | _, Some hole ->
                let value = fresh "__value" Local last.Type
                rebuild links (Expr.letIn value last (runtime Helpers.holeFill [ AVar hole; AVar value ] false IrUnit))
    let body = go None f.Body
    if not found then None
    else
        let hole = fresh "__into" Param IrWord
        let into = { f with Name = intoName; Params = f.Params @ [ hole ]; Result = IrUnit; Body = go (Some hole) f.Body }
        Some [ { f with Body = body }; into ]

/// The two versions of each function (see `split`), or the function alone, kept with it: the passes after this one keep what they made of a
/// function by the function itself (see `FunctionMemo`).
let private versions = FunctionMemo.Memo(fun f -> split f |> Option.defaultValue [ f ])

/// `functions` with each that puts a call of itself in a constructor split in two, but those in `kept` and those that
/// can stop.
let rewrite (kept: Set<string>) (start: string) (functions: Function list) (startFunction: Function option) : Function list =
    let machines = CoreIrSplitPoints.stateMachines start (functions @ Option.toList startFunction)
    functions
    |> List.collect (fun f ->
        let isList = match f.Result with IrList _ -> true | _ -> false
        if kept.Contains f.Name || (machines.Contains f.Name && not isList) || CoreIrLayout.valueType f.Result <> "i32" then [ f ]
        else versions.Of f)
