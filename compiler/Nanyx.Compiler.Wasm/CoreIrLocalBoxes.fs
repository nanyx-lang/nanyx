/// The boxes only the function that makes them can reach, kept as cells of its own. A `mut` that a lambda captures is a box
/// on its `memory` block's region, so that the lambda and the function share it, and so is what an `MRef` refers to. Once
/// the lambda, or a function given the reference, is inlined, nothing may be left to share it with: the box is then only
/// made, read and written where it is. It is made a local that is assigned (`Assign`), as a `mut` no lambda captures is,
/// which needs no block and no region, and whose reads and writes count nothing for the box.
///
/// It is decided for each function by itself, once inlining is done. Every use of the box, and of each variable given it,
/// must be putting it on its region, reading its value or writing it. Anything else, such as capturing it, passing it on,
/// storing it or a debug build's probe writing it, leaves it a box. So does a value that can hold a mutable object: a
/// store of one promotes it onto the box's region (see `CoreIrPromotion`), which a local isn't on.
module internal Transpiler.Wasm.CoreIrLocalBoxes

open System.Collections.Generic
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrRewrite

let private isTracking (name: string) = name = WasmRegions.Names.regionTrack

/// The box each variable of `body` is, by their ids: a variable a box is made in is that box, and so is one given the value
/// of another that is.
let private boxesOf (body: Expr) (made: Dictionary<int, Var>) : Dictionary<int, int> =
    let boxOf = Dictionary<int, int>()
    for id in made.Keys do
        boxOf.[id] <- id
    let given =
        body
        |> chooseExprs (fun e -> match e.Kind with Let(var, { Kind = Atom(AVar source) }, _) -> Some(struct (var.Id, source.Id)) | _ -> None)
    let mutable changed = true
    while changed do
        changed <- false
        for struct (var, source) in given do
            match boxOf.TryGetValue source with
            | true, box when boxOf.TryAdd(var, box) -> changed <- true
            | _ -> ()
    boxOf

/// The boxes, of those `boxOf` names, that something in `body` may keep or share.
let private sharedIn (body: Expr) (boxOf: Dictionary<int, int>) : HashSet<int> =
    let shared = HashSet<int>()
    let share (var: Var) =
        match boxOf.TryGetValue var.Id with
        | true, box -> shared.Add box |> ignore
        | _ -> ()
    let shareAtom (atom: Atom) = match atom with AVar var -> share var | _ -> ()
    // What gives a variable a box only names it again.
    let naming = HashSet<Expr>(HashIdentity.Reference)
    body
    |> iterExprs (fun e ->
        match e.Kind with
        | Let(var, ({ Kind = Atom(AVar _) } as value), _) when boxOf.ContainsKey var.Id -> naming.Add value |> ignore
        | _ -> ())
    body
    |> iterExprs (fun e ->
        match e.Kind with
        | _ when naming.Contains e -> ()
        | CallRuntime(name, [ AVar _ ], _) when isTracking name -> ()
        | Field(AVar _, slot) when slot = CoreIrRegions.boxValueSlot -> ()
        | SetField(_, slot, value) when slot = CoreIrRegions.boxValueSlot -> shareAtom value
        | Probe(_, locals) -> locals |> List.iter (fun local -> share local.Var)
        | _ ->
            directAtoms e |> List.iter shareAtom
            directVars e |> List.iter share)
    shared

/// `body` with each box that `cellOf` gives a cell for kept in the cell.
let rec private inCells (cellOf: Var -> Var option) (body: Expr) : Expr =
    let go = inCells cellOf
    match body.Kind with
    | Let _
    | Do _ ->
        let links, last = Chain.split body
        Chain.rebuild
            (fun (link: Expr) following ->
                match link.Kind with
                | Let(var, value, _) ->
                    match cellOf var, value.Kind with
                    | Some cell, MakeRecord fields ->
                        let held = snd fields.[CoreIrRegions.boxValueSlot]
                        { link with Kind = Let(cell, { value with Kind = Atom held; Type = cell.Type }, following) }
                    // Another name of the box: its reads and writes are the cell's.
                    | Some _, _ -> following
                    | None, _ -> { link with Kind = Let(var, go value, following) }
                | Do(value, _) -> { link with Kind = Do(go value, following) }
                | _ -> Chain.relink link following)
            links
            (go last)
    | CallRuntime(name, [ AVar box ], _) when isTracking name && (cellOf box).IsSome -> { body with Kind = Atom AUnit }
    | Field(AVar box, _) ->
        match cellOf box with
        | Some cell -> { body with Kind = Atom(AVar cell) }
        | None -> body
    | SetField(box, _, value) ->
        match cellOf box with
        | Some cell -> { body with Kind = Assign(cell, value) }
        | None -> body
    | _ -> Expr.map go body

/// `func` with the boxes only it can reach kept as cells.
let private rewrite (func: Function) : Function =
    let made = Dictionary<int, Var>()
    func.Body
    |> iterExprs (fun e ->
        match e.Kind with
        | Let({ Type = CoreIrRegions.RegionBox _ } as var, { Kind = MakeRecord _ }, _) -> made.[var.Id] <- var
        | _ -> ())
    if made.Count = 0 then func
    else
        let boxOf = boxesOf func.Body made
        let shared = sharedIn func.Body boxOf
        let cells = Dictionary<int, Var>()
        for KeyValue(id, var) in made do
            match var.Type with
            | CoreIrRegions.RegionBox held when not (shared.Contains id) ->
                // The id keeps the name apart from every other local's.
                cells.[id] <- { var with Name = $"{var.Name}__cell{id}"; Kind = Local; Type = held }
            | _ -> ()
        let cellOf (var: Var) =
            match boxOf.TryGetValue var.Id with
            | true, box -> (match cells.TryGetValue box with | true, cell -> Some cell | _ -> None)
            | _ -> None
        if cells.Count = 0 then func else { func with Body = inCells cellOf func.Body }

/// Each function rewritten, kept with it (see `FunctionMemo`).
let private rewritten = FunctionMemo.Memo rewrite

/// `functions`, once inlining is done, each with the boxes only it can reach kept as cells.
let inLocals (functions: Function list) : Function list = functions |> List.map rewritten.Of
