/// Leaving out of a module what its program can never run: the bindings of static closures that nothing reads, and the
/// functions its start does not reach.
///
/// The front end keeps every definition a module names, and the backend lowers each one that is not generic. A host's
/// `run` names every member of the contexts it `use`s, so without this each of them, and the WASI imports they need,
/// would be in every program, even one that calls none of them.
module internal Transpiler.Wasm.CoreIrReach

open System.Collections.Generic
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrRewrite

/// The functions `func` names: those it calls, those it makes a closure over, and the printers its probes write locals
/// with.
let private namedBy (func: Function) : string list =
    let names = ResizeArray<string>()
    let pending = Stack<Expr>()
    pending.Push func.Body
    while pending.Count > 0 do
        let e = pending.Pop()
        match e.Kind with
        | Call(name, _)
        | MakeClosure(name, _, _) -> names.Add name
        | Probe(_, locals) -> locals |> List.iter (fun local -> names.Add local.Printer)
        | _ -> ()
        for atom in directAtoms e do
            match atom with
            | AStaticClosure(name, _, _) -> names.Add name
            | _ -> ()
        for child in Expr.children e do
            pending.Push child
    List.ofSeq names

let private namesKept = FunctionMemo.Memo namedBy

/// The functions `func` names (see `namedBy`), kept with `func` (see `FunctionMemo`): what a program reaches is asked
/// of every function it has at each build, and a build after an edit has nearly all the functions it had.
let namesOf (func: Function) : string list = namesKept.Of func

/// `e` without the bindings of the variables `unread`.
let rec private withoutBindings (unread: Set<int>) (e: Expr) : Expr =
    let links, last = Chain.split e
    let last = mapNested (withoutBindings unread) last
    links
    |> Chain.rebuild
        (fun link following ->
            match link.Kind with
            | Let(var, _, _) when unread.Contains var.Id -> following
            | Let(var, value, _) -> { link with Kind = Let(var, withoutBindings unread value, following) }
            | Do(value, _) -> { link with Kind = Do(withoutBindings unread value, following) }
            | _ -> Chain.relink link following)
        <| last

/// `func` without the bindings of static closures that nothing reads (see `withoutUnreadClosures`).
let private withoutUnreadClosuresAfresh (func: Function) : Function =
    let bound = HashSet<int>()
    let pending = Stack<Expr>()
    pending.Push func.Body
    while pending.Count > 0 do
        let e = pending.Pop()
        match e.Kind with
        | Let(var, { Kind = Atom(AStaticClosure _) }, _) -> bound.Add var.Id |> ignore
        | _ -> ()
        for child in Expr.children e do
            pending.Push child
    if bound.Count = 0 then
        func
    else
        let ids = Set.ofSeq bound
        let unread = Set.difference ids (CoreIrLowerKnown.usedOf ids func.Body)
        if unread.IsEmpty then func else { func with Body = withoutBindings unread func.Body }

let private unreadClosuresLeftOut = FunctionMemo.Memo withoutUnreadClosuresAfresh

/// `func` without the bindings of static closures that nothing reads: a `use` binds each of its members, and a call
/// specialised on a member it knows (see `CoreIrLowerKnown`) never reads the binding, which would otherwise keep the
/// function the closure is over. Kept with `func` (see `FunctionMemo`).
let withoutUnreadClosures (func: Function) : Function = unreadClosuresLeftOut.Of func

/// The functions of `functions` that `start` reaches, in their order, through the functions each calls or makes a
/// closure over, and those `exported` names, which a component exports, and what they reach. Without a start or an
/// export, a module runs nothing of its own, and every function is kept; a library component, which has no start, keeps
/// what its exports reach.
let reachedFrom (start: Function option) (exported: string list) (functions: Function list) : Function list =
    match start, exported with
    | None, [] -> functions
    | _ ->
        let byName = functions |> List.map (fun func -> func.Name, func) |> dict
        let reached = HashSet<string>()
        let pending = Stack<string>((start |> Option.map namesOf |> Option.defaultValue []) @ exported)
        while pending.Count > 0 do
            let name = pending.Pop()
            if reached.Add name then
                match byName.TryGetValue name with
                | true, func -> namesOf func |> List.iter pending.Push
                | _ -> ()
        functions |> List.filter (fun func -> reached.Contains func.Name)
