/// Inlining in the core IR, after lowering and specialising and before reference counting (see
/// `docs/src/content/deep-dives/inlining.md`). A call is replaced by the body of the function it calls when the
/// function is a handler called once (or one called more often that is not large), or is a lambda's and the closure over
/// it is called once, or is small, or is called once in the whole module and never closed over. A function in a cycle of
/// calls is never inlined, so inlining ends.
///
/// The callee's body is placed where the call was, with its parameters bound to the call's arguments and every variable
/// it binds made new, so that none shares a local with the caller's, and its loops numbered inside the caller's. A call
/// is inlined where a sequence can hold the body: as what a chain ends in, or as the value of a `let` or a `do`, a
/// temporary's among them, in the branches of an `if` or a `match` too. Every temporary of the chain still waiting to be used becomes a local first, since the body
/// stores before it reads what it is given.
module internal Transpiler.Wasm.CoreIrInline

open System.Collections.Generic
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrRewrite

/// The most core IR nodes a function has to be inlined for its size alone.
let sizeLimit = 40

/// The most core IR nodes a function that calls nothing has for its body to be shown to other units (see
/// `InlineCache.Module.Shown`).
let private shownLimit = 12

/// The most core IR nodes a handler has to be inlined where it is called more than once.
let private handlerLimit = 4 * sizeLimit

/// The most core IR nodes a function grows to by inlining; nothing more is inlined into it after that.
let private growthLimit = 4000

/// How many times a function's body is gone over, each time simplifying and inlining what the time before exposed: a
/// handler's block, then the members its `use` binds, then the continuations they are given, and so on down a workflow.
let private rounds = 16

/// The functions `e` calls or makes a closure over, by name.
let private references (e: Expr) : string list =
    let mutable found = []
    e
    |> iterExprs (fun e ->
        match e.Kind with
        | Call(name, _)
        | MakeClosure(name, _, _) -> found <- name :: found
        | _ -> ()
        for atom in directAtoms e do
            match atom with
            | AStaticClosure(name, _, _) -> found <- name :: found
            | _ -> ())
    List.rev found

/// The functions `e` calls, by name.
let private calls (e: Expr) : string list =
    chooseExprs (fun e -> match e.Kind with Call(name, _) -> Some name | _ -> None) e

/// What inlining reads of a function as it is given, before it goes over it: the functions it calls or makes a closure
/// over, those it calls, a name for each call, those it makes a closure over, and whether it is small enough, and
/// names nothing, to be shown to other modules (see `shownLimit`).
type private Written =
    { References: string list
      Calls: string list
      ClosedOver: string list
      Shown: bool }

/// `Written` of each function, kept with it (see `FunctionMemo`): inlining reads these of every function of the
/// program at each build, and walks only the functions an edit changed.
let private written =
    FunctionMemo.Memo(fun (f: Function) ->
        let references = references f.Body
        let closedOver = ResizeArray<string>()
        f.Body
        |> iterExprs (fun e ->
            match e.Kind with
            | MakeClosure(name, _, _) -> closedOver.Add name
            | _ -> ()
            for atom in directAtoms e do
                match atom with
                | AStaticClosure(name, _, _) -> closedOver.Add name
                | _ -> ())
        { References = references
          Calls = calls f.Body
          ClosedOver = List.ofSeq closedOver
          Shown = references.IsEmpty && size f.Body <= shownLimit })

/// Whether `f` is a handler: a function whose body ends in a call through one of its parameters, as one that runs its
/// lambda parameter under a `use` does.
let private isHandler (f: Function) =
    match snd (Chain.split f.Body) with
    | { Kind = CallClosure(closure, _, _) } -> f.Params |> List.exists (fun p -> p.Id = closure.Id)
    | _ -> false

/// The functions in a cycle of calls (one that calls itself among them), by name: those never inlined.
let private inCycles (functions: Map<string, Function>) (edges: Dictionary<string, string list>) : Set<string> =
    // Tarjan's strongly connected components, without recursion so that a long chain of calls cannot overflow the stack.
    let index = Dictionary<string, int>()
    let low = Dictionary<string, int>()
    let onStack = HashSet<string>()
    let stack = Stack<string>()
    let cyclic = HashSet<string>()
    let mutable next = 0
    let successors name =
        match edges.TryGetValue name with
        | true, named -> named |> List.filter edges.ContainsKey
        | false, _ -> []
    for root in functions.Keys do
        if not (index.ContainsKey root) then
            let work = Stack<string * string list>()
            let enter name =
                index.[name] <- next
                low.[name] <- next
                next <- next + 1
                stack.Push name
                onStack.Add name |> ignore
                work.Push((name, successors name))
            enter root
            while work.Count > 0 do
                let name, remaining = work.Pop()
                match remaining with
                | successor :: rest ->
                    work.Push((name, rest))
                    if not (index.ContainsKey successor) then enter successor
                    elif onStack.Contains successor then low.[name] <- min low.[name] index.[successor]
                | [] ->
                    if work.Count > 0 then
                        let parent, _ = work.Peek()
                        low.[parent] <- min low.[parent] low.[name]
                    if low.[name] = index.[name] then
                        let members = ResizeArray<string>()
                        let mutable popped = ""
                        while popped <> name do
                            popped <- stack.Pop()
                            onStack.Remove popped |> ignore
                            members.Add popped
                        if members.Count > 1 || successors name |> List.contains name then
                            for member' in members do
                                cyclic.Add member' |> ignore
    Set.ofSeq cyclic

/// The functions `roots` lead to through `edges` among those `wanted`, in an order in which each comes after those it
/// leads to, but for edges within a cycle.
let private calleesFirst (wanted: string -> bool) (edges: Dictionary<string, string list>) (roots: string seq) : string list =
    let visited = HashSet<string>()
    let order = ResizeArray<string>()
    let from (name: string) =
        match edges.TryGetValue name with
        | true, named -> named
        | false, _ -> []
    for root in roots do
        if visited.Add root then
            let work = Stack<string * string list>()
            work.Push((root, from root))
            while work.Count > 0 do
                match work.Pop() with
                | name, successor :: rest ->
                    work.Push((name, rest))
                    if wanted successor && visited.Add successor then
                        work.Push((successor, from successor))
                | name, [] -> order.Add name
    List.ofSeq order

/// The functions that the whole module calls once and makes no closure over, by name: inlining one grows nothing, since
/// its body only moves to where it is called (#1883). The calls of the functions a component exports (`exported`) are
/// not counted: each of them inlines what it calls once anyway (see `Inliner.Round`), as an export that requires
/// contexts does its host's `provide`, which the host's `run` calls too.
let private calledOnce (exported: Set<string>) (functions: Map<string, Function>) : Set<string> =
    let calledAt = Dictionary<string, int>()
    let closedOver = HashSet<string>()
    for f in functions.Values do
        let written = written.Of f
        if not (exported.Contains f.Name) then
            for name in written.Calls do
                calledAt.[name] <- (match calledAt.TryGetValue name with | true, n -> n + 1 | _ -> 1)
        for name in written.ClosedOver do
            closedOver.Add name |> ignore
    calledAt |> Seq.choose (fun pair -> if pair.Value = 1 && not (closedOver.Contains pair.Key) then Some pair.Key else None) |> Set.ofSeq

/// Inlines calls into one function, `f`, reading the module through `reads`: the functions it may call as they are by
/// now, each inlined into before a call to it is looked at, and whether one is in a cycle, is called once in the module
/// (see `calledOnce`) or is placed, inlined somewhere already. One called once is inlined whatever its size the first
/// time, and by the other rules after that, since the function it was inlined into may itself be inlined in several
/// places.
type private Inliner(reads: InlineCache.Reads, f: Function) =
    let mutable nextId =
        maxVarId (f.Params |> List.fold (fun acc p -> max acc p.Id) 0) f.Body
    let mutable instances = 0

    let newId () =
        nextId <- nextId + 1
        nextId

    /// The body of `callee` for a call with `args`, at `loopDepth` loops deep: its parameters stand for the arguments
    /// that are variables of their types, and are new locals let-bound to the others (a lambda's environment, which it
    /// reads as a record, to the closure), and every variable it binds is new. It is of the callee's declared result,
    /// which may have tags the body never makes (#1882). Each place in it says it was inlined at `site`, the call's place,
    /// and code with no place of its own is at `site` (see `Place.InlinedAt`).
    member _.Instantiate (callee: Function) (args: Atom list) (loopDepth: int) (site: Place option) : Expr =
        instances <- instances + 1
        let suffix = $"__in{instances}"
        let renamed = Dictionary<int, Var>()
        let bindings = ResizeArray<Var * Atom>()
        for param, arg in List.zip callee.Params args do
            match arg with
            | AVar var when var.Type = param.Type -> renamed.[param.Id] <- var
            | _ ->
                let local = { param with Id = newId (); Name = param.Name + suffix; Kind = Local }
                renamed.[param.Id] <- local
                bindings.Add((local, arg))
        let var (v: Var) =
            match renamed.TryGetValue v.Id with
            | true, found -> found
            | _ ->
                let fresh = { v with Id = newId (); Name = v.Name + suffix; Kind = (if v.Kind = Param then Local else v.Kind) }
                renamed.[v.Id] <- fresh
                fresh
        let rec inlinedAt (place: Place) (site: Place) =
            match place.InlinedAt with
            | None -> { place with InlinedAt = Some(callee.Name, site) }
            | Some(name, outer) -> { place with InlinedAt = Some(name, inlinedAt outer site) }
        let place (own: Place option) =
            match own, site with
            | Some own, Some site -> Some(inlinedAt own site)
            | None, _ -> site
            | own, None -> own
        let body = mapVarsAndPlaces var (fun depth -> depth + loopDepth) place callee.Body
        let body =
            if body.Type = callee.Result then body
            else
                let links, last = Chain.split body
                Chain.rebuild (fun link following -> { Chain.relink link following with Type = callee.Result }) links { last with Type = callee.Result }
        Seq.foldBack (fun (local, arg) rest -> Expr.make (Let(local, Expr.make (Atom arg) local.Type, rest)) rest.Type) bindings body

    /// One time over `body`: each call that is to be inlined is.
    member this.Round (body: Expr) : Expr * bool =
        // Simplifying makes variables of its own, which new ones must not share an id with.
        nextId <- maxVarId nextId body
        // How often each function is called here, and the functions this body makes a closure over.
        let calls = Dictionary<string, int>()
        let closures = HashSet<string>()
        body
        |> iterExprs (fun e ->
            match e.Kind with
            | Call(name, _) -> calls.[name] <- (match calls.TryGetValue name with | true, n -> n + 1 | _ -> 1)
            | MakeClosure(name, _, _) -> closures.Add name |> ignore
            | _ -> ()
            for atom in directAtoms e do
                match atom with
                | AStaticClosure(name, _, _) -> closures.Add name |> ignore
                | _ -> ())
        let mutable changed = false
        let mutable grown = size body

        // Whether `args` are of the types of `callee`'s parameters. A lambda's first parameter is its environment, the
        // closure (or box) read as a record of what it captures, and a tag is held alike whatever tags its type has, so
        // a function that gives or takes tags is held alike whatever tags its type has too.
        let rec heldAlike (paramTy: IrType) (argTy: IrType) =
            match paramTy, argTy with
            | IrTags _, IrTags _ -> true
            | IrFunction(input, output, members, _), IrFunction(input', output', members', _) ->
                heldAlike input input'
                && heldAlike output output'
                && members.Length = members'.Length
                && List.forall2 (fun (key, memberTy) (key', memberTy') -> key = key' && heldAlike memberTy memberTy') members members'
            | _ -> paramTy = argTy
        let typed (callee: Function) (args: Atom list) =
            List.forall2
                (fun (param: Var) arg ->
                    match param.Type, atomType arg with
                    | IrRecord _, (IrFunction _ | IrBox) -> param.Name = ClosureSyntax.envParameter
                    | paramTy, argTy -> heldAlike paramTy argTy)
                callee.Params
                args

        // The function a call is inlined from, with what it is given, if it is to be. A call through a known closure is
        // a call to its function by now (see `CoreIrSimplify`), with the closure as the environment.
        let site (call: Expr) : (Function * Atom list) option =
            match call.Kind with
            | Call(name, args) ->
                // A function of another unit is no more inlined than one in a cycle.
                let cyclic = reads.IsCyclic name || reads.IsApart name
                if not cyclic && name <> f.Name then reads.Prepare name
                // A function that is not inlined is not read: an edit to its body then leaves what calls it as it was
                // (see `InlineCache`).
                match (if cyclic then None else reads.Callee name) with
                | Some callee when
                    callee.Name <> f.Name
                    && callee.Params.Length = args.Length
                    && typed callee args
                    && callee.Result = call.Type
                    && heldAlike callee.Result callee.Body.Type
                    && grown < growthLimit
                    ->
                    let calleeSize = size callee.Body
                    // A handler called once here is inlined whatever its size, and so is a lambda this body makes and
                    // calls once. A handler called more than once is inlined only up to `handlerLimit`: one that calls
                    // another twice would otherwise be copied twice at each level (#1664). A function the module calls
                    // only here is inlined whatever its size, as an `@entry` is into the start function (#1883), and so
                    // is one a function a component exports calls once, as an export that requires contexts calls its
                    // host's `provide`: only the contexts the export uses are then left in (#2326).
                    let onceHere = calls.[name] = 1
                    let always =
                        (isHandler callee && (onceHere || calleeSize <= handlerLimit))
                        || (closures.Contains name && onceHere)
                        || (reads.IsCalledOnce name && not (reads.IsPlaced name))
                        || (onceHere && reads.IsExported)
                    if always || calleeSize <= sizeLimit then
                        reads.Place name
                        grown <- grown + calleeSize
                        Some(callee, args)
                    else None
                | _ -> None
            | _ -> None

        let rec sequence (loopDepth: int) (e: Expr) : Expr =
            let links, last = Chain.split e
            let rebuilt = ResizeArray<Expr -> Expr>()
            // The temporaries bound so far in the chain that nothing has used yet, in the order they are bound, each with
            // its place among the links and its value.
            let waiting = ResizeArray<Var * int * Expr>()
            // The temporaries made locals, which what follows names by their new variables.
            let madeLocal = Dictionary<int, Var>()
            let renamed (e: Expr) =
                if madeLocal.Count = 0 then e
                else mapVars (fun v -> match madeLocal.TryGetValue v.Id with | true, local -> local | _ -> v) id e
            let claim (value: Expr) =
                let used = (directAtoms value |> List.choose (function AVar v -> Some v.Id | _ -> None)) @ (directVars value |> List.map _.Id)
                waiting.RemoveAll(fun (v, _, _) -> List.contains v.Id used) |> ignore
            let newLocal (temp: Var) =
                let local = { temp with Id = newId (); Name = $"__inlined{nextId}"; Kind = Local }
                madeLocal.[temp.Id] <- local
                local
            // The body of the function `call` calls, if it is to be inlined. Every temporary still waiting is made a local
            // first, since the body stores before it reads what it is given, and nothing is stored while a temporary
            // waits to be used. Temporaries are bound in the order they are evaluated, so evaluating each where it is
            // bound keeps that order.
            let inlined (call: Expr) =
                let waitingIds = waiting |> Seq.map (fun (v, _, _) -> v.Id) |> Set.ofSeq
                let argTemps = directAtoms call |> List.choose (function AVar v when v.Kind = Temp -> Some v.Id | _ -> None)
                if argTemps |> List.forall waitingIds.Contains then
                    site call
                    |> Option.map (fun (callee, args) ->
                        for temp, place, value in waiting do
                            let local = newLocal temp
                            rebuilt.[place] <- (fun next -> bindValue local value next)
                        waiting.Clear()
                        let args = args |> List.map (function AVar v when madeLocal.ContainsKey v.Id -> AVar madeLocal.[v.Id] | other -> other)
                        changed <- true
                        this.Instantiate callee args loopDepth call.Place)
                else None
            for link in links do
                match link.Kind with
                | Let(v, value, _) ->
                    let value = renamed value
                    match inlined value with
                    | Some body ->
                        let v = if v.Kind = Temp then newLocal v else v
                        rebuilt.Add(fun next -> bindValue v body next)
                    | None when v.Kind = Temp ->
                        claim value
                        // A temporary is evaluated where it is used, and a branch's own sequences with it, so calls
                        // inside an `if` or a `match` it is bound to are inlined there, as on the right of `and` (#2486).
                        let value = nested loopDepth value
                        waiting.Add((v, rebuilt.Count, value))
                        rebuilt.Add(fun next -> Expr.make (Let(v, value, next)) next.Type)
                    | None ->
                        claim value
                        let value = nested loopDepth value
                        rebuilt.Add(fun next -> Expr.make (Let(v, value, next)) next.Type)
                | Do(value, _) ->
                    let value = renamed value
                    match inlined value with
                    | Some body -> rebuilt.Add(fun next -> doValue body next)
                    | None ->
                        claim value
                        let value = nested loopDepth value
                        rebuilt.Add(fun next -> Expr.make (Do(value, next)) next.Type)
                | _ -> rebuilt.Add(fun next -> Chain.relink link next)
            let last = renamed last
            let last =
                match inlined last with
                | Some body -> body
                | None -> nested loopDepth last
            Chain.rebuild (fun rebuild next -> rebuild next) (List.ofSeq rebuilt) last

        // A link's value, with the sequences inside it gone over. A chain is a temporary's value when it is the subject of
        // a match that is an argument of a tag, tuple or record being built, and is evaluated where it is used, so the
        // calls in it are inlined there, as in a branch (#3638).
        and nested (loopDepth: int) (e: Expr) : Expr =
            match e.Kind with
            | Let _
            | Do _ -> sequence loopDepth e
            | If(condition, ifTrue, ifFalse) -> { e with Kind = If(condition, sequence loopDepth ifTrue, sequence loopDepth ifFalse) }
            | Match(scrutinees, arms) ->
                { e with Kind = Match(scrutinees, arms |> List.map (fun arm -> { arm with Body = sequence loopDepth arm.Body })) }
            | ForEach loop -> { e with Kind = ForEach { loop with Body = sequence (loop.Depth + 1) loop.Body } }
            | While loop ->
                { e with Kind = While { loop with Condition = sequence (loop.Depth + 1) loop.Condition; Body = sequence (loop.Depth + 1) loop.Body } }
            | _ -> e

        let result = sequence 0 body
        result, changed

/// The unit of each of `functions` that is of one, by name: the source module of the definition it was lowered from,
/// which its name starts with (see `Nanyx.Name`). A specialisation is the unit's that asked for it, which may be any,
/// and a function the compiler made for no definition is no module's: neither has one.
let private unitsOf (functions: Function list) : Dictionary<string, string> =
    let units = Dictionary<string, string>()
    for f in functions do
        match Nanyx.Name.tryOfText f.Source with
        | Some name when f.TypeArguments.IsEmpty -> units.[f.Name] <- $"{name.Package}/{name.Module}"
        | _ -> ()
    units

/// A function inlined into with its temporaries (see `CoreIrSimplify.withTemporaries`), kept with it (see `FunctionMemo`):
/// a function the inline cache gave back is the same object, and so is this.
let private withTemporaries =
    FunctionMemo.Memo(fun f -> { f with Body = CoreIrSimplify.withTemporaries f.Body })

/// Whether a build that keeps nothing inlines into its functions ahead of their turn, several at once (see
/// `inlineCalls`): off only for a test that compares the two ways.
let mutable internal Apart = true

/// How many functions were taken as they were inlined into ahead of their turn, and how many inlined into ahead
/// were not, for the tests.
let mutable internal TakenAhead = 0
let mutable internal NotTaken = 0

/// The fewest functions worth inlining into ahead of their turn, and the fewest worth starting threads for at once.
let private fewestApart = 64
let private fewestAtOnce = 8

/// `functions` with calls inlined into each. The start function, `start`, is never inlined itself, and nor are the
/// functions in `kept`: a cached value's (see `CoreIrCachedValues`), which a call reads rather than computes.
///
/// With a start, only the functions it, and the functions a component exports (`exported`), reach once calls are inlined
/// into them are gone over, and the others are left as
/// they are, for `CoreIrReach` to leave out. A host's instance makes a closure over each member of its contexts, which
/// inlining shows most programs never call: hello world reaches 1 function of the 44 it is lowered to. A function is
/// inlined into before any call to it is looked at, so each is inlined into as it would be if all were.
///
/// `withinModules` has a function inlined only into functions of its own source module (see `unitsOf`): a development
/// build's, which is compiled a module at a time.
let inlineCalls (withinModules: bool) (start: string option) (exported: string list) (kept: Set<string>) (functions: Function list) : Function list =
    let byName = functions |> List.map (fun f -> f.Name, f) |> Map.ofList
    // What each function refers to, and what it calls, by its name: read once and more for every function, so by the
    // names' hashes, where a table in the names' order compares names that begin alike, a package's and a module's.
    let edges, callEdges = Dictionary<string, string list>(), Dictionary<string, string list>()
    for KeyValue(name, f) in byName do
        let written = written.Of f
        edges.[name] <- written.References
        callEdges.[name] <- written.Calls
    let cyclic = inCycles byName edges + kept + Set.ofList (Option.toList start)
    let exportedNames = Set.ofList exported
    let once = calledOnce exportedNames byName
    let placed = HashSet<string>()
    let current = Dictionary<string, Function>()
    for f in functions do
        current.[f.Name] <- f
    let inlined = HashSet<string>()
    // What inlining into each function reads of the module (see `InlineCache`); its `Prepare` is `prepare` below.
    let preparing = ref ignore
    let moduleRead: InlineCache.Module =
        { Functions = current
          Cyclic = HashSet<string>(cyclic)
          CalledOnce = HashSet<string>(once)
          Placed = placed
          Exported = HashSet<string>(exportedNames)
          Units = (if withinModules then unitsOf functions else Dictionary<string, string>())
          Shown = HashSet<string>(if withinModules then functions |> List.filter (fun f -> (written.Of f).Shown) |> List.map _.Name else [])
          Prepare = fun name -> preparing.Value name }
    // What inlining into each function ahead of its turn gave (see `inlineAhead`): the function inlined into, what
    // the inlining read, and the result.
    let ahead = Dictionary<string, Function * InlineCache.Read list * Function>()
    let rec inlineInto (name: string) =
        if inlined.Add name then
            let f = current.[name]
            current.[name] <-
                match ahead.TryGetValue name with
                // Taken where the module answers now what it answered then, read again in the same order, which
                // asks for the same functions to be inlined into first and places the same ones.
                | true, (lowered, reads, result) when obj.ReferenceEquals(lowered, f) && InlineCache.readsAgain moduleRead name reads ->
                    System.Threading.Interlocked.Increment &TakenAhead |> ignore
                    InlineCache.keep f reads result
                    result
                | found, _ ->
                    if found then System.Threading.Interlocked.Increment &NotTaken |> ignore
                    InlineCache.inlined moduleRead f (inlinedInto f)
    // `f` with calls inlined into it, reading the module through `reads`.
    and inlinedInto (f: Function) (reads: InlineCache.Reads) =
        let inliner = Inliner(reads, f)
        let mutable body = f.Body
        let mutable round = 0
        // Whether the body is settled (see `CoreIrSimplify.simplify`) and nothing was inlined into it since: another
        // round would then simplify nothing and inline nothing, so it is gone over no more (#2579).
        let mutable settled = false
        while not settled && round < rounds do
            let simplified, simplifiedSettled = CoreIrSimplify.simplify reads.Shape { f with Body = body }
            let next, didInline = inliner.Round simplified
            body <- next
            settled <- simplifiedSettled && not didInline
            round <- round + 1
        let body = if settled then body else fst (CoreIrSimplify.simplify reads.Shape { f with Body = body })
        { f with Body = body }
    // The functions `name` calls are inlined into first, in order, so that a long chain of calls is not gone down
    // recursively.
    and prepare (name: string) =
        if current.ContainsKey name && not (inlined.Contains name) then
            let wanted (callee: string) = current.ContainsKey callee && not (inlined.Contains callee)
            match callEdges.TryGetValue name with
            // Most are asked for once all they call are inlined into: nothing is to be put in order.
            | true, callees when not (List.exists wanted callees) -> inlineInto name
            | _ ->
                for callee in calleesFirst wanted callEdges [ name ] do
                    inlineInto callee
    preparing.Value <- prepare

    // A build that keeps nothing inlines into its functions ahead of their turn, several at once. A function is
    // inlined into once those it calls are, so the functions are taken a depth of the call graph at a time: those
    // that call nothing that is not yet inlined into, together, each reading the module as the depths before left it,
    // with nothing placed but what it places itself, and what it reads written down. Its turn comes as it always did
    // (see `inlineInto`), and takes the result where the module then answers each read as it was answered here:
    // otherwise the function is inlined into in its turn, as where a function it inlines was placed by another
    // first. A function in a cycle of calls is never inlined, so none waits for one.
    let inlineAhead () =
        let within =
            match start with
            | None -> HashSet<string>(byName.Keys)
            | Some start ->
                // What the start function and the exports refer to, however far, before anything is inlined: more
                // than they reach once it is.
                let reached = HashSet<string>()
                let pending = Stack<string>(start :: exported)
                while pending.Count > 0 do
                    let name = pending.Pop()
                    if edges.ContainsKey name && reached.Add name then
                        edges.[name] |> List.iter pending.Push
                reached
        let waitsFor (name: string) =
            callEdges.[name] |> List.filter (fun callee -> callee <> name && within.Contains callee && not (cyclic.Contains callee)) |> List.distinct
        let waiting = Dictionary<string, int>()
        let callers = Dictionary<string, ResizeArray<string>>()
        for name in within do
            let callees = waitsFor name
            waiting.[name] <- callees.Length
            for callee in callees do
                match callers.TryGetValue callee with
                | true, found -> found.Add name
                | false, _ -> callers.[callee] <- ResizeArray [ name ]
        let state = Dictionary<string, Function>(current)
        let mutable depth = [| for name in within do if waiting.[name] = 0 then name |]
        while depth.Length > 0 do
            let results: (InlineCache.Read list * Function) option array = Array.create depth.Length None
            let one (index: int) =
                try
                    let f = state.[depth.[index]]
                    let reads = ResizeArray<InlineCache.Read>()
                    let alone = { moduleRead with Functions = state; Placed = HashSet<string>(); Prepare = ignore }
                    let result = inlinedInto f (InlineCache.Reads.Recording(alone, f.Name, reads))
                    results.[index] <- Some(List.ofSeq reads, result)
                // What can't be inlined into here is inlined into, and reported, in its turn.
                with _ -> ()
            if depth.Length < fewestAtOnce then
                for index in 0 .. depth.Length - 1 do
                    one index
            else Nanyx.LargeStack.forEachIndex depth.Length one
            let next = ResizeArray<string>()
            depth |> Array.iteri (fun index name ->
                match results.[index] with
                | Some(reads, result) ->
                    ahead.[name] <- (state.[name], reads, result)
                    state.[name] <- result
                    match callers.TryGetValue name with
                    | true, found ->
                        for caller in found do
                            waiting.[caller] <- waiting.[caller] - 1
                            if waiting.[caller] = 0 then next.Add caller
                    | false, _ -> ()
                // Those that call it wait for nothing more: they are inlined into in their turn.
                | None -> ())
            depth <- next.ToArray()
    // A process that keeps what inlining made takes most functions from what it kept, once it has kept any.
    if Apart && (not InlineCache.Enabled || InlineCache.isEmpty ()) && functions.Length >= fewestApart && System.Environment.ProcessorCount >= 2 then
        inlineAhead ()

    match start with
    | None ->
        for name in calleesFirst edges.ContainsKey edges byName.Keys do
            inlineInto name
    | Some start ->
        let reached = HashSet<string>()
        let pending = Stack<string>(start :: exported)
        while pending.Count > 0 do
            let name = pending.Pop()
            if current.ContainsKey name && reached.Add name then
                prepare name
                (written.Of current.[name]).References |> List.iter pending.Push
    // Only once nothing more is inlined: a temporary can be read only where it is computed, which would hide its value
    // from a caller that inlines the function.
    functions
    |> List.map (fun f -> if inlined.Contains f.Name then withTemporaries.Of current.[f.Name] else f)
