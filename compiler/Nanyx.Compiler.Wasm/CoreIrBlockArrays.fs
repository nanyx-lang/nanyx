/// The mutable arrays that can't outlive the `memory` block they are made in, made in one block of memory and freed when
/// it ends (see "Arrays that stay in their block" in `docs/src/content/deep-dives/memory-management.md`). An `MArray` is
/// otherwise two objects, a box and the array it holds, on a region, which is a third, and is counted.
///
/// An array is made so only when it is certain that nothing refers to it once the block ends, by following every
/// variable that may be it from where it is made to the block's end. It may be read, written, bound to another name,
/// matched whole, and passed to a function called by name that does only the same with it. Anything else, such as
/// storing it, capturing it, giving it back, passing it to a function value or handing its elements over as an `Array`,
/// leaves it as it was, and so does a kind of expression this doesn't know. Its elements are numbers or bools, so
/// nothing they hold has to be given up.
///
/// The array has a count of 0, as static data does, so a function it is passed to may count it and nothing comes of that,
/// and what asks whether it holds the only reference is told no. In the function that makes it, the locals known to be it
/// are `Uncounted`, so nothing is counted there.
module internal Transpiler.Wasm.CoreIrBlockArrays

open System.Collections.Generic
open NyxCompiler
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrRewrite

/// Whether an element of `ty` is a number or a bool, which holds nothing.
let private isPlain (ty: IrType) =
    match ty with
    | IrInt
    | IrSized _
    | IrBool
    | IrFloat
    | IrF32 -> true
    | _ -> false

/// Whether `ty` is a mutable array's whose elements are plain.
let private isPlainArray (ty: IrType) =
    match ty with
    | CoreIrRegions.RegionBox(IrArray element) -> isPlain element
    | _ -> false

/// The variables `e` reads itself, rather than in an expression inside it.
let private readBy (e: Expr) = directVars e @ (directAtoms e |> List.choose (function AVar var -> Some var | _ -> None))

/// Whether a value is the array being followed.
type private Given =
    | Never
    | Perhaps
    | Always

/// Whether a value is the array when it is one of two values' whichever way the code goes.
let private either (first: Given) (second: Given) = if first = second then first else Perhaps

/// What a function does with a parameter that is a mutable array.
type private Kept =
    /// It may keep it: store it, capture it, or something else that isn't known to let it go.
    | MayKeep
    /// It lets it go by the time it returns, save that its result may be the array, as `givesBack` says.
    | LetsGo of givesBack: Given

/// The intrinsics that read or write a mutable array, their first operand, and keep nothing of it.
let private readsOrWrites = set [ Intrinsics.arrayLength; Intrinsics.arrayGet; Intrinsics.arrayWrite; Intrinsics.marraySet ]

/// Raised where the array being followed may be kept.
exception private Escapes

/// Follows the array `array` holds through code. `keeps` says what a function called by name does with a parameter.
type private Follower(keeps: string -> int -> Kept, array: Var) =
    // The variables that may be the array, by whether they always are.
    let held = Dictionary<int, Given>()
    let givenBy (var: Var) =
        match held.TryGetValue var.Id with
        | true, given -> given
        | _ -> Never
    let isHeld (atom: Atom) =
        match atom with
        | AVar var -> held.ContainsKey var.Id
        | _ -> false
    do held.[array.Id] <- Always

    /// The variables that may be the array.
    member _.Held = held

    /// Follows the array into `var`, whose value is it as `given` says.
    member _.Bind(var: Var, given: Given) = if given <> Never then held.[var.Id] <- given

    /// Whether the value of `e` is the array. Raises `Escapes` where `e` may keep it.
    member this.Value(e: Expr) : Given =
        let links, last = Chain.split e
        links |> List.iter this.Link
        match last.Kind with
        | Atom(AVar var) -> givenBy var
        | CallRuntime(name, array :: rest, _) when readsOrWrites.Contains name && isHeld array ->
            if List.exists isHeld rest then raise Escapes
            Never
        | Call(name, args) ->
            let passed = args |> List.indexed |> List.filter (snd >> isHeld)
            let givenBack = passed |> List.map (fun (index, _) -> match keeps name index with LetsGo givesBack -> givesBack | MayKeep -> raise Escapes)
            match passed, givenBack with
            // A function that calls itself is taken to give its parameter back, whatever type its result is.
            | _ when not (isPlainArray last.Type) -> Never
            | [ _, AVar var ], [ Always ] -> givenBy var
            | _ -> if List.forall ((=) Never) givenBack then Never else Perhaps
        | If(_, ifTrue, ifFalse) -> either (this.Value ifTrue) (this.Value ifFalse)
        | Match(scrutinees, arms) ->
            arms
            |> List.map (fun arm ->
                for scrutinee, pattern in List.zip scrutinees arm.Patterns do
                    match givenBy scrutinee, pattern with
                    | Never, _
                    | _, PWildcard -> ()
                    | given, PBind var -> this.Bind(var, given)
                    | _ -> raise Escapes
                for guard in arm.Patterns |> List.collect Pattern.guards do
                    this.Unheld(snd guard)
                this.Value arm.Body)
            |> function [] -> Never | givens -> List.reduce either givens
        | ForEach loop ->
            this.Unread last
            this.Unheld loop.Body
            Never
        | While loop ->
            this.Unheld loop.Condition
            this.Unheld loop.Body
            Never
        | _ ->
            // An instruction on atoms, or an expression this doesn't know.
            this.Unread last
            Expr.children last |> List.iter this.Unheld
            Never

    /// Follows the array through what a link of a chain computes, and into the variable it binds.
    member this.Link(link: Expr) =
        match link.Kind with
        | Let(var, value, _) -> this.Bind(var, this.Value value)
        | Do(value, _) -> this.Value value |> ignore
        | _ -> raise Escapes

    /// Raises `Escapes` when `e` reads the array itself.
    member private _.Unread(e: Expr) = if readBy e |> List.exists (fun var -> held.ContainsKey var.Id) then raise Escapes

    /// Follows the array through `e`, whose value goes where it isn't followed.
    member private this.Unheld(e: Expr) = if this.Value e <> Never then raise Escapes

/// What each function of `functions` does with each parameter, worked out when it is asked. `machines` are those that
/// can stop and be resumed (see `CoreIrSplitPoints`), of which nothing is known. A function is taken at its word where
/// it calls itself, and one that calls it back while it is being worked out may keep what it is given.
let private keepsIn (machines: Set<string>) (functions: Function list) : string -> int -> Kept =
    let byName = Dictionary<string, Function>()
    for func in functions do
        byName.[func.Name] <- func
    let known = Dictionary<struct (string * int), Kept>()
    let asked = HashSet<struct (string * int)>()
    let rec keeps (name: string) (index: int) : Kept =
        match known.TryGetValue(struct (name, index)), byName.TryGetValue name with
        | (true, kept), _ -> kept
        | _, (true, func) when index < func.Params.Length && not (machines.Contains name) && asked.Add(struct (name, index)) ->
            let ofCallee (callee: string) (at: int) = if callee = name && at = index then LetsGo Always else keeps callee at
            let kept =
                try LetsGo(Follower(ofCallee, func.Params.[index]).Value func.Body)
                with Escapes -> MayKeep
            known.[struct (name, index)] <- kept
            kept
        | _ -> MayKeep
    keeps

/// The call of the runtime helper `name` that a link of a chain is, with its arguments.
let private (|RuntimeLink|_|) (name: string) (link: Expr) =
    match link.Kind with
    | Let(_, { Kind = CallRuntime(called, args, _) }, _)
    | Do({ Kind = CallRuntime(called, args, _) }, _) when called = name -> Some args
    | _ -> None

/// Where the block ends that the link `at` of `links` is in: the end of the innermost block started before it and not
/// ended, when both are links of the same chain.
let private blockEnd (links: Expr array) (at: int) : int option =
    let depthBefore =
        links |> Seq.take at |> Seq.fold (fun depth link ->
            match link with
            | RuntimeLink Intrinsics.regionEnter _ -> depth + 1
            | RuntimeLink Intrinsics.regionExit _ -> depth - 1
            | _ -> depth) 0
    let rec find (index: int) (inside: int) =
        if index = links.Length then None
        else
            match links.[index] with
            | RuntimeLink Intrinsics.regionEnter _ -> find (index + 1) (inside + 1)
            | RuntimeLink Intrinsics.regionExit _ when inside = 0 ->
                // One bound to a temporary would run where that is read.
                match links.[index].Kind with
                | Let({ Kind = Temp }, _, _) -> None
                | _ -> Some index
            | RuntimeLink Intrinsics.regionExit _ -> find (index + 1) (inside - 1)
            | _ -> find (index + 1) inside
    if depthBefore > 0 then find at 0 else None

/// A mutable array of plain elements that the link of a chain makes, as `CoreIrRegions.mutableArray` makes one: its box's
/// variable, and its count. The link binds the array to a variable. When that is a temporary, the array is made where
/// it is first read, so one whose count is a temporary too isn't given, for that would be worked out too soon.
let private madeBy (link: Expr) : (Var * Atom) option =
    match link.Kind with
    | Let(bound, value, _) ->
        match Chain.split value with
        | [ { Kind = Let(array, { Kind = CallRuntime(name, [ count ], _) }, _) }
            { Kind = Let(box, { Kind = MakeRecord fields }, _) }
            RuntimeLink WasmRegions.Names.regionTrack [ AVar tracked ] ],
          { Kind = Atom(AVar given) } when
            name = Intrinsics.arrayNew
            && box.Kind <> Temp
            && tracked.Id = box.Id
            && given.Id = box.Id
            && isPlainArray box.Type
            && fields = CoreIrRegions.boxFields (AVar array)
            ->
            match count with
            | AVar counted when bound.Kind = Temp && counted.Kind = Temp -> None
            | _ -> Some(box, count)
        | _ -> None
    | _ -> None

/// The variables that are `box`, made by the link `at`, when nothing can refer to it once the block that ends at the link
/// `ending` has ended: it isn't kept before that, and nothing after reads it, or a temporary that would read it there.
/// `None` when something may.
let private staysIn (keeps: string -> int -> Kept) (links: Expr array) (last: Expr) (box: Var) (at: int) (ending: int) : int list option =
    let follower = Follower(keeps, box)
    // The variables that nothing may read once the block has ended: those that may be the array, and each temporary whose
    // value reads one of these, since it is worked out where it is read.
    let gone = HashSet [ box.Id ]
    let readsGone (e: Expr) = e |> existsExpr (readBy >> List.exists (fun var -> gone.Contains var.Id))
    match links.[at].Kind with
    | Let(bound, _, _) ->
        follower.Bind(bound, Always)
        gone.Add bound.Id |> ignore
    | _ -> ()
    try
        for index in at + 1 .. ending do
            follower.Link links.[index]
            match links.[index].Kind with
            | Let(var, value, _) when follower.Held.ContainsKey var.Id || var.Kind = Temp && readsGone value -> gone.Add var.Id |> ignore
            | _ -> ()
        let after =
            seq {
                for index in ending + 1 .. links.Length - 1 do
                    match links.[index].Kind with
                    | Let(_, value, _)
                    | Do(value, _) -> value
                    | _ -> ()
                last
            }
        if after |> Seq.exists readsGone then None
        else Some [ for KeyValue(id, given) in follower.Held do if given = Always then id ]
    with Escapes -> None

/// `e` with each array that stays in its block made by `blockArrayNew`, and freed by `blockArrayFree` once the block has
/// ended. The variables that are one are added to `uncounted`.
let rec private rewrite (keeps: string -> int -> Kept) (uncounted: HashSet<int>) (e: Expr) : Expr =
    match Chain.split e with
    | [], last -> Expr.map (rewrite keeps uncounted) last
    | links, last ->
        let links = Array.ofList links
        let last = Expr.map (rewrite keeps uncounted) last
        // The arrays made so, by the link that makes each, and those each block's end frees.
        let made = Dictionary<int, Var * Atom>()
        let freed = Dictionary<int, Var list>()
        for at in 0 .. links.Length - 1 do
            match madeBy links.[at], blockEnd links at with
            | Some(box, count), Some ending ->
                match staysIn keeps links last box at ending with
                | Some same ->
                    uncounted.UnionWith same
                    made.[at] <- (box, count)
                    freed.[ending] <- box :: (match freed.TryGetValue ending with | true, boxes -> boxes | _ -> [])
                | None -> ()
            | _ -> ()
        let rec build (at: int) (following: Expr) : Expr =
            if at < 0 then following
            else
                let following =
                    match freed.TryGetValue at with
                    | true, boxes ->
                        List.foldBack
                            (fun box rest -> Expr.doThen (Expr.make (CallRuntime(WasmRegions.Names.blockArrayFree, [ AVar box ], false)) IrUnit) rest)
                            boxes
                            following
                    | _ -> following
                match made.TryGetValue at, links.[at].Kind with
                | (true, (box, count)), Let(bound, value, _) ->
                    let array = { value with Kind = CallRuntime(WasmRegions.Names.blockArrayNew, [ count ], true); Type = box.Type }
                    let named = { links.[at] with Kind = Let(bound, { value with Kind = Atom(AVar box) }, following) }
                    build (at - 1) { links.[at] with Kind = Let(box, array, named) }
                | _, kind ->
                    let link =
                        match kind with
                        | Let(var, value, next) -> { links.[at] with Kind = Let(var, rewrite keeps uncounted value, next) }
                        | Do(value, next) -> { links.[at] with Kind = Do(rewrite keeps uncounted value, next) }
                        | _ -> links.[at]
                    build (at - 1) (Chain.relink link following)
        build (links.Length - 1) last

/// Whether a function makes a mutable array of plain elements in a block of its own, and no debug build's probe, which
/// may read a variable after its last use, is in it, kept with it (see `FunctionMemo`).
let private mayMake =
    FunctionMemo.Memo(fun func ->
        let calls (name: string) = func.Body |> existsExpr (fun e -> match e.Kind with CallRuntime(called, _, _) -> called = name | _ -> false)
        let makes = func.Body |> existsExpr (fun e -> match e.Kind with MakeRecord _ -> isPlainArray e.Type | _ -> false)
        box (makes && calls Intrinsics.regionEnter && not (func.Body |> existsExpr (fun e -> match e.Kind with Probe _ -> true | _ -> false))))

/// Each function rewritten, kept with it for what it was told of the functions it passes arrays to (see `FunctionMemo`).
let private rewritten = FunctionMemo.MemoWhen<(string * int * Kept) list, Function>()

/// `functions`, a whole module's once inlining is done, each making the arrays that stay in their `memory` blocks in one
/// block of memory, which the `memory` block's end frees. A function in `machines` is left as it is: it can stop with
/// the array made.
let inBlocks (machines: Set<string>) (functions: Function list) : Function list =
    let keeps = keepsIn machines functions
    functions
    |> List.map (fun func ->
        if not (unbox<bool> (mayMake.Of func)) || machines.Contains func.Name then func
        else
            let passed =
                func.Body
                |> chooseExprs (fun e ->
                    match e.Kind with
                    | Call(name, args) -> args |> List.indexed |> List.filter (snd >> atomType >> isPlainArray) |> List.map (fun (index, _) -> name, index) |> Some
                    | _ -> None)
                |> List.concat
                |> List.distinct
                |> List.map (fun (name, index) -> name, index, keeps name index)
            rewritten.Of(func, passed, fun () ->
                let uncounted = HashSet<int>()
                let body = rewrite keeps uncounted func.Body
                if uncounted.Count = 0 then func
                else
                    let kindOf (var: Var) = if var.Kind = Local && uncounted.Contains var.Id then { var with Kind = Uncounted } else var
                    { func with Body = mapVars kindOf id body }))
