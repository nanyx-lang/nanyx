/// The closures that can't outlive the call they are made for, made on a stack rather than on the heap: a spike.
///
/// A closure is made so only when it is certain that nothing refers to it once the last expression of its chain that
/// reads it is done, by following every variable that may be it. It may be called, bound to another name, matched whole,
/// and passed to a function called by name that does only the same with it. Anything else, such as storing it, capturing
/// it in another closure, giving it back or passing it to a function value, leaves it on the heap.
///
/// It has a count of 0, as static data does, so a function it is passed to may count it and nothing comes of that. It
/// borrows what it captures: what ends it reads the captures too, so counting keeps them until then.
module internal Transpiler.Wasm.CoreIrStackClosures

open System.Collections.Generic
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrRewrite
open Transpiler.Wasm.ClosureStack

let private reporting = not (isNull (System.Environment.GetEnvironmentVariable "NANYX_SPIKE_REPORT"))

/// Raised where the closure being followed may be kept, with why.
exception private Escapes of string

/// The variables `e` reads itself, rather than in an expression inside it.
let private readBy (e: Expr) = directVars e @ (directAtoms e |> List.choose (function AVar var -> Some var | _ -> None))

/// Whether a function that is given a closure as a parameter lets it go by the time it returns, or why it may not.
type private Kept = Result<unit, string>

/// Follows the closure `closure` holds through code.
type private Follower(keeps: string -> int -> Kept, closure: Var) =
    let held = HashSet<int>([ closure.Id ])
    let isHeld (atom: Atom) = match atom with AVar var -> held.Contains var.Id | _ -> false
    let reads (e: Expr) = readBy e |> List.exists (fun var -> held.Contains var.Id)

    /// Whether `e` reads a variable that may be the closure, in it or in an expression inside it.
    member _.Reads(e: Expr) = existsExpr reads e

    /// Whether the value of `e` may be the closure. Raises `Escapes` where `e` may keep it.
    member this.Value(e: Expr) : bool =
        let links, last = Chain.split e
        for link in links do
            this.Link link
        match last.Kind with
        | Atom atom -> isHeld atom
        | Field(record, _) when isHeld record -> false
        | CallClosure(called, args, _) ->
            if List.exists isHeld args then raise (Escapes "passed to a function value")
            false
        | Call(name, args) ->
            args |> List.iteri (fun index arg ->
                if isHeld arg then
                    match keeps name index with
                    | Ok() -> ()
                    | Error why -> raise (Escapes why))
            false
        | If(_, ifTrue, ifFalse) ->
            let ifTrue = this.Value ifTrue
            this.Value ifFalse || ifTrue
        | Match(scrutinees, arms) ->
            let mutable gives = false
            for arm in arms do
                for scrutinee, pattern in List.zip scrutinees arm.Patterns do
                    match pattern with
                    | PBind var when held.Contains scrutinee.Id -> held.Add var.Id |> ignore
                    | PWildcard
                    | PFields _ -> ()
                    | _ when held.Contains scrutinee.Id -> raise (Escapes "matched")
                    | _ -> ()
                for guard in arm.Patterns |> List.collect Pattern.guards do
                    this.Unheld(snd guard)
                if this.Value arm.Body then gives <- true
            gives
        | MakeClosure _ when reads last -> raise (Escapes "captured by another closure")
        | MakeRecord _
        | MakeTag _
        | MakeList _
        | UpdateRecord _
        | SetField _
        | Assign _ when reads last -> raise (Escapes "stored")
        | _ ->
            if reads last then raise (Escapes "something else")
            Expr.children last |> List.iter this.Unheld
            false

    member this.Link(link: Expr) =
        match link.Kind with
        | Let(var, value, _) -> if this.Value value then held.Add var.Id |> ignore
        | Do(value, _) -> this.Value value |> ignore
        | _ -> raise (Escapes "something else")

    member private this.Unheld(e: Expr) = if this.Value e then raise (Escapes "given back")

/// What each function of `functions` does with each parameter, worked out when it is asked. A function that can stop
/// (`machines`) may keep anything. One is taken to let a parameter go where it calls itself, which holds if the rest of it does.
let private keepsIn (machines: Set<string>) (byName: Dictionary<string, Function>) : string -> int -> Kept =
    let known = Dictionary<struct (string * int), Kept>()
    let asked = HashSet<struct (string * int)>()
    let rec keeps (name: string) (index: int) : Kept =
        match known.TryGetValue(struct (name, index)), byName.TryGetValue name with
        | (true, kept), _ -> kept
        | _ when machines.Contains name -> Error "passed to a function that can wait"
        | _, (true, func) when index < func.Params.Length ->
            if not (asked.Add(struct (name, index))) then Error "passed round a cycle of functions"
            else
                let ofCallee (callee: string) (at: int) = if callee = name && at = index then Ok() else keeps callee at
                let kept =
                    try
                        if Follower(ofCallee, func.Params.[index]).Value func.Body then Error "given back" else Ok()
                    with Escapes why -> Error why
                known.[struct (name, index)] <- kept
                kept
        | _ -> Error "passed to an unknown function"
    keeps

/// The calls an expression can end in: of a function by name, or `None` for a function value.
let rec private tailCalls (e: Expr) : string option list =
    match (snd (Chain.split e)).Kind with
    | Call(name, _) -> [ Some name ]
    | CallClosure _ -> [ None ]
    | If(_, ifTrue, ifFalse) -> tailCalls ifTrue @ tailCalls ifFalse
    | Match(_, arms) -> arms |> List.collect (fun arm -> tailCalls arm.Body)
    | _ -> []

/// Whether a function `e` can end in calling may, by tail calls alone, come back to `func`: a loop, which must stay one.
let private loopsBack (byName: Dictionary<string, Function>) (func: Function) (e: Expr) =
    let seen = HashSet<string>()
    let rec reaches (call: string option) =
        match call with
        | None -> true
        | Some name when name = func.Name -> true
        | Some name ->
            match seen.Add name, byName.TryGetValue name with
            | true, (true, callee) -> tailCalls callee.Body |> List.exists reaches
            | _ -> false
    tailCalls e |> List.exists reaches

/// `func` with each closure that doesn't escape made on the stack, and how each closure it makes went.
let private rewriteFunction keeps (byName: Dictionary<string, Function>) (newId: unit -> int) (func: Function) (report: string -> string -> unit) : Function =
    let assigned = HashSet<int>()
    func.Body |> iterExprs (fun e -> match e.Kind with Assign(var, _) -> assigned.Add var.Id |> ignore | _ -> ())

    let rec rewrite (inTail: bool) (e: Expr) : Expr =
        let links, last = Chain.split e
        let links =
            links
            |> List.map (fun link ->
                match link.Kind with
                | Let(var, value, next) -> { link with Kind = Let(var, rewrite false value, next) }
                | Do(value, next) -> { link with Kind = Do(rewrite false value, next) }
                | _ -> link)
            |> Array.ofList
        let last =
            match last.Kind with
            | If _
            | Match _ -> Expr.map (rewrite inTail) last
            | _ -> Expr.map (rewrite false) last
        // Each closure to be made on the stack: the link that makes it, its captures, and the last link that reads it, the
        // number of links for what the chain ends in.
        let chosen = ResizeArray<struct (int * Var * Atom list * int)>()
        // Variables to be made locals: the temporaries that wait while a closure is made or is in use.
        let madeLocal = HashSet<int>()
        for at in 0 .. links.Length - 1 do
            match links.[at].Kind with
            | Let(var, { Kind = MakeClosure(name, _, (_ :: _ as captured)) }, _) ->
                let verdict =
                    try
                        match keeps name 0 with
                        | Error _ -> Error "keeps itself"
                        | Ok() when captured |> List.exists (function AVar var -> assigned.Contains var.Id | _ -> false) -> Error "captures a cell"
                        | Ok() ->
                            let follower = Follower(keeps, var)
                            let mutable ending = at
                            for index in at + 1 .. links.Length - 1 do
                                match links.[index].Kind with
                                | Let(_, value, _)
                                | Do(value, _) -> if follower.Reads value then ending <- index
                                | _ -> ()
                                follower.Link links.[index]
                            if follower.Reads last then ending <- links.Length
                            if follower.Value last then Error "given back"
                            elif ending = links.Length && inTail && loopsBack byName func last then Error "passed in a tail call that may loop"
                            else Ok ending
                    with Escapes why -> Error why
                match verdict with
                | Ok ending ->
                    report name "stack"
                    chosen.Add(struct (at, var, captured, ending))
                | Error why -> report name why
            | _ -> ()
        // Closures are ended in the reverse of the order they are made in, as a stack is: one made while another is in use
        // keeps that other until it is done itself.
        for later in chosen.Count - 1 .. -1 .. 0 do
            let struct (made, _, _, laterEnding) = chosen.[later]
            for earlier in 0 .. later - 1 do
                let struct (at, var, captured, ending) = chosen.[earlier]
                if ending >= made && ending < laterEnding then chosen.[earlier] <- struct (at, var, captured, laterEnding)
        if chosen.Count = 0 then Chain.rebuild Chain.relink (List.ofArray links) last
        else
            // A temporary is worked out where it is read, so each bound by the time the last of the closures is done is a
            // local instead, worked out where it is bound, which is the same order.
            let furthest = Seq.max (seq { for struct (_, _, _, ending) in chosen -> ending })
            for index in 0 .. min furthest (links.Length - 1) do
                match links.[index].Kind with
                | Let(var, _, _) when var.Kind = Temp -> madeLocal.Add var.Id |> ignore
                | _ -> ()
            let ends = Dictionary<int, (Var * Atom list) list>()
            let stacked = HashSet<int>()
            for struct (_, var, captured, ending) in chosen do
                stacked.Add var.Id |> ignore
                // The last made is the first ended.
                ends.[ending] <- (var, captured) :: (match ends.TryGetValue ending with | true, others -> others | _ -> [])
            let endAll (index: int) (following: Expr) =
                match ends.TryGetValue index with
                | true, closures ->
                    List.foldBack (fun (var, captured) rest -> Expr.doThen (Expr.make (CallRuntime(endClosure, AVar var :: captured, false)) IrUnit) rest) closures following
                | _ -> following
            let ending =
                if ends.ContainsKey links.Length then
                    let id = newId ()
                    let result = { Id = id; Name = $"__with_closure{id}"; Kind = Local; Type = last.Type }
                    Expr.make (Let(result, last, endAll links.Length (Expr.make (Atom(AVar result)) last.Type))) last.Type
                else last
            let mutable built = ending
            for index in links.Length - 1 .. -1 .. 0 do
                let following = endAll index built
                let link =
                    match links.[index].Kind with
                    | Let(var, ({ Kind = MakeClosure(name, arity, captured) } as value), next) when stacked.Contains var.Id ->
                        { links.[index] with Kind = Let(var, { value with Kind = MakeStackClosure(name, arity, captured) }, next) }
                    | _ -> links.[index]
                built <- { Chain.relink link following with Type = following.Type }
            built
            |> mapVars (fun var ->
                if stacked.Contains var.Id then { var with Kind = Uncounted; Name = $"__stack_closure{var.Id}" }
                elif madeLocal.Contains var.Id then { var with Kind = Local; Name = $"__held{var.Id}" }
                else var) id
    { func with Body = rewrite true func.Body }

/// Writes what specialising functions on the lambdas they are passed (#3519) would add: a copy of a function for each
/// set of lambdas a call passes it for parameters it calls or passes on, and the functions no longer reached.
let private reportSpecialising (functions: Function list) (byName: Dictionary<string, Function>) =
    // Tells `named` of each variable `func` gives another's value, outermost first, by a `let` or a pattern.
    let copies (func: Function) (named: Var -> Var -> unit) =
        let rec walk (e: Expr) =
            match e.Kind with
            | Let(var, { Kind = Atom(AVar from) }, _) -> named from var
            | Match(scrutinees, arms) ->
                for arm in arms do
                    for scrutinee, pattern in List.zip scrutinees arm.Patterns do
                        match pattern with PBind var -> named scrutinee var | _ -> ()
            | _ -> ()
            Expr.children e |> List.iter walk
        walk func.Body
    let uses (func: Function) (param: Var) =
        let same = HashSet<int>([ param.Id ])
        copies func (fun from var -> if same.Contains from.Id then same.Add var.Id |> ignore)
        func.Body |> existsExpr (fun e ->
            match e.Kind with
            | CallClosure(called, _, _) -> same.Contains called.Id
            | Call(name, args) -> name <> func.Name && args |> List.exists (function AVar var -> same.Contains var.Id | _ -> false)
            | _ -> false)
    // The calls in `func` that pass lambdas, given the lambdas its parameters are known to be, with whether each call passes any.
    let callsIn (func: Function) (known: Map<int, string>) =
        let made = Dictionary<int, string>()
        for KeyValue(id, name) in known do made.[id] <- name
        func.Body |> iterExprs (fun e -> match e.Kind with Let(var, { Kind = MakeClosure(name, _, _) }, _) -> made.[var.Id] <- name | Let(var, { Kind = Atom(AStaticClosure(name, _, _)) }, _) -> made.[var.Id] <- name | _ -> ())
        copies func (fun from var -> match made.TryGetValue from.Id with | true, name -> made.[var.Id] <- name | _ -> ())
        func.Body |> chooseExprs (fun e ->
            match e.Kind with
            | Call(name, args) when byName.ContainsKey name && name <> func.Name ->
                let callee = byName.[name]
                let lambdas =
                    List.zip callee.Params args |> List.indexed |> List.choose (fun (index, (param, arg)) ->
                        let lambda = match arg with AStaticClosure(lambda, _, _) -> Some lambda | AVar var when made.ContainsKey var.Id -> Some made.[var.Id] | _ -> None
                        // A lambda's own environment is no parameter it is passed.
                        lambda |> Option.filter (fun lambda -> lambda <> name && uses callee param) |> Option.map (fun lambda -> index, lambda))
                Some(name, lambdas)
            | _ -> None)
    let pairs = HashSet<string * (int * string) list>()
    let plain = HashSet<string>()
    let pending = Queue<Function * Map<int, string>>()
    for func in functions do pending.Enqueue(func, Map.empty)
    while pending.Count > 0 && pairs.Count < 5000 do
        let func, known = pending.Dequeue()
        for name, lambdas in callsIn func known do
            if lambdas.IsEmpty then plain.Add name |> ignore
            elif pairs.Add(name, lambdas) then
                let callee = byName.[name]
                pending.Enqueue(callee, lambdas |> List.map (fun (index, lambda) -> callee.Params.[index].Id, lambda) |> Map.ofList)
    let sizeOf (name: string) = size byName.[name].Body
    let total = functions |> List.sumBy (fun func -> size func.Body)
    let copies = pairs |> Seq.sumBy (fst >> sizeOf)
    let callees = pairs |> Seq.map fst |> Seq.distinct |> List.ofSeq
    let gone = callees |> List.filter (plain.Contains >> not) |> List.sumBy sizeOf
    eprintfn $"specialising\t{total}\t{pairs.Count}\t{callees.Length}\t{copies}\t{gone}"
    for name, count in pairs |> Seq.countBy fst |> Seq.sortByDescending snd |> Seq.truncate 3 do eprintfn $"most copied\t{count}\t{sizeOf name}\t{name}"

/// `functions`, a whole module's once inlining is done, each making on the stack the closures that don't escape the calls
/// they are made for.
let onStack (machines: Set<string>) (functions: Function list) : Function list =
    if mode = Heap && not reporting then functions
    else
        let byName = Dictionary<string, Function>()
        for func in functions do
            byName.[func.Name] <- func
        if reporting then reportSpecialising functions byName
        let keeps = keepsIn machines byName
        functions
        |> List.map (fun func ->
            let report (closure: string) (verdict: string) = if reporting then eprintfn $"closure\t{verdict}\t{func.Name}\t{closure}"
            let makes = func.Body |> existsExpr (fun e -> match e.Kind with MakeClosure(_, _, _ :: _) -> true | _ -> false)
            let probed = func.Body |> existsExpr (fun e -> match e.Kind with Probe _ -> true | _ -> false)
            if not makes then func
            elif machines.Contains func.Name || probed then
                func.Body |> iterExprs (fun e -> match e.Kind with MakeClosure(name, _, _ :: _) -> report name "made in a function that can wait" | _ -> ())
                func
            else
                let mutable last = maxVarId 0 func.Body
                for param in func.Params do
                    last <- max last param.Id
                let newId () =
                    last <- last + 1
                    last
                let rewritten = rewriteFunction keeps byName newId func report
                if mode = Heap then func else rewritten)
