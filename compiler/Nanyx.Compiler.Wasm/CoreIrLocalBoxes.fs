/// SPIKE: a `mut` variable (or an `MRef`) whose box nothing outside the function can reach, kept as a plain cell. A `mut`
/// that a lambda captures is a box on a region, so that the lambda and the function share it. Once the lambda is inlined
/// nothing shares it any more, and the box is only made, read and written where it is: then it is a local that is
/// assigned, as a `mut` no lambda captures is, with no block, no region and no count of its own.
///
/// It is decided for each function by itself, after inlining: every use of the box, and of each name bound to it, must be
/// tracking it, reading its value or writing its value.
module internal Transpiler.Wasm.CoreIrLocalBoxes

open System.Collections.Generic
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrRewrite

let private setting (name: string) = System.Environment.GetEnvironmentVariable name

/// NANYX_SPIKE_BOXES=0 turns the pass off.
let private enabled = setting "NANYX_SPIKE_BOXES" <> "0"
let private reporting = setting "NANYX_SPIKE_REPORT" = "1"
let private dumped = setting "NANYX_SPIKE_DUMP"

/// Prints the functions whose names contain NANYX_SPIKE_DUMP.
let dump (stage: string) (functions: Function list) =
    if not (System.String.IsNullOrEmpty dumped) then
        for f in functions do
            if f.Name.Contains dumped then eprintfn "=== %s\n%s\n" stage (Print.func f)

let private isTracking (name: string) = name = WasmRegions.Names.regionTrack

/// What keeps a box from being a local.
let private reasonFor (e: Expr) =
    match e.Kind with
    | MakeClosure(name, _, _) -> "captured by a closure"
    | Call _ -> "passed to a function"
    | CallClosure _ -> "passed to a function value"
    | CallRuntime(name, _, _) when name = WasmRegions.Names.regionStore -> "holds what can hold a mutable object"
    | CallRuntime(name, _, _) when name = WasmRegions.Names.regionExit -> "given back"
    | CallRuntime(name, _, _) when NyxCompiler.Intrinsics.isExclusive = name -> "asked whether it is held once"
    | CallRuntime(name, _, _) -> "runtime helper " + name
    | MakeRecord _ | MakeTag _ | MakeList _ | UpdateRecord _ | SetField _ | Assign _ -> "stored"
    | Probe _ -> "shown by a debug probe"
    | Atom _ -> "given back"
    | _ -> "other"

let private rewriteFunction (func: Function) : Function =
    let boxes = Dictionary<int, Var>()
    let aliases = ResizeArray<struct (Var * Var)>()
    let assigned = HashSet<int>()
    func.Body
    |> iterExprs (fun e ->
        match e.Kind with
        | Let(var, { Kind = MakeRecord _ }, _) ->
            match var.Type with
            | CoreIrRegions.RegionBox(IrArray _) -> ()
            | CoreIrRegions.RegionBox _ -> boxes.[var.Id] <- var
            | _ -> ()
        | Let(var, { Kind = Atom(AVar source) }, _) -> aliases.Add(struct (var, source))
        | Assign(var, _) -> assigned.Add var.Id |> ignore
        | _ -> ())
    if boxes.Count = 0 then func
    else
        // Each name of a box, with the box it is.
        let rootOf = Dictionary<int, int>()
        for id in boxes.Keys do rootOf.[id] <- id
        let isAlias = HashSet<int>()
        let mutable changed = true
        while changed do
            changed <- false
            for struct (var, source) in aliases do
                if rootOf.ContainsKey source.Id && not (rootOf.ContainsKey var.Id) then
                    rootOf.[var.Id] <- rootOf.[source.Id]
                    isAlias.Add var.Id |> ignore
                    changed <- true
        let kept = Dictionary<int, string>()
        let keep (id: int) (reason: string) =
            match rootOf.TryGetValue id with
            | true, root -> kept.TryAdd(root, reason) |> ignore
            | _ -> ()
        for id in assigned do keep id "assigned"
        // An alias's binding reads the box, which is no use of it.
        let bindings = HashSet<Expr>(HashIdentity.Reference)
        func.Body |> iterExprs (fun e -> match e.Kind with Let(var, value, _) when isAlias.Contains var.Id -> bindings.Add value |> ignore | _ -> ())
        func.Body
        |> iterExprs (fun e ->
            match e.Kind with
            | _ when bindings.Contains e -> ()
            | CallRuntime(name, [ AVar _ ], _) when isTracking name -> ()
            | Field(AVar _, slot) when slot = CoreIrRegions.boxValueSlot -> ()
            | SetField(_, slot, value) when slot = CoreIrRegions.boxValueSlot ->
                match value with
                | AVar v -> keep v.Id "stored"
                | _ -> ()
            | Probe(_, locals) -> for local in locals do keep local.Var.Id (reasonFor e)
            | _ ->
                for atom in directAtoms e do
                    match atom with
                    | AVar v -> keep v.Id (reasonFor e)
                    | _ -> ()
                for v in directVars e do keep v.Id (reasonFor e))
        if reporting then
            for KeyValue(id, var) in boxes do
                let held = match var.Type with CoreIrRegions.RegionBox held -> IrType.show held | _ -> ""
                let result = match kept.TryGetValue id with | true, reason -> reason | _ -> "LOCAL"
                eprintfn "BOX\t%s\t%s\t%s\t%s" result func.Name var.Name held
        if not enabled || boxes.Keys |> Seq.forall kept.ContainsKey then func
        else
            let cells = Dictionary<int, Var>()
            for KeyValue(id, var) in boxes do
                if not (kept.ContainsKey id) then
                    match var.Type with
                    | CoreIrRegions.RegionBox held -> cells.[id] <- { var with Name = $"{var.Name}__cell{id}"; Kind = Local; Type = held }
                    | _ -> ()
            let cellOf (var: Var) =
                match rootOf.TryGetValue var.Id with
                | true, root -> (match cells.TryGetValue root with | true, cell -> Some cell | _ -> None)
                | _ -> None
            let rec go (e: Expr) : Expr =
                match e.Kind with
                | Let _
                | Do _ ->
                    let links, last = Chain.split e
                    Chain.rebuild
                        (fun (link: Expr) following ->
                            match link.Kind with
                            | Let(var, { Kind = MakeRecord fields }, _) when cells.ContainsKey var.Id ->
                                let value = snd fields.[CoreIrRegions.boxValueSlot]
                                { link with Kind = Let(cells.[var.Id], Expr.make (Atom value) (atomType value), following) }
                            | Let(var, _, _) when isAlias.Contains var.Id && (cellOf var).IsSome -> following
                            | Let(var, { Kind = CallRuntime(name, [ AVar box ], _) }, _) when isTracking name && (cellOf box).IsSome ->
                                { link with Kind = Let(var, Expr.make (Atom AUnit) IrUnit, following) }
                            | Let(var, value, _) -> { link with Kind = Let(var, go value, following) }
                            | Do(value, _) -> { link with Kind = Do(go value, following) }
                            | _ -> link)
                        links
                        (go last)
                | CallRuntime(name, [ AVar box ], _) when isTracking name && (cellOf box).IsSome -> { e with Kind = Atom AUnit }
                | Field(AVar box, _) when (cellOf box).IsSome -> { e with Kind = Atom(AVar (cellOf box).Value) }
                | SetField(box, _, value) when (cellOf box).IsSome -> { e with Kind = Assign((cellOf box).Value, value) }
                | _ -> Expr.map go e
            { func with Body = go func.Body }

let private rewritten = FunctionMemo.Memo rewriteFunction

/// `functions`, a whole module's once inlining is done, each with the boxes only it can reach kept as cells.
let inLocals (functions: Function list) : Function list = functions |> List.map rewritten.Of
