/// Overflow checks that can't fail, left out of a release build (see "Overflow checks that can't fail" in
/// `docs/src/content/deep-dives/inlining.md`). A `+`, `-` or `*` on ints is checked where it is used (see
/// `IntArithmeticCode`), unless the ranges its operands are known to be in show that the result fits: it then becomes
/// the intrinsic that wraps around (`Intrinsics.wrappingAdd` and the like), which is the instruction alone.
///
/// A function is walked once, with the range each of its int variables is in at each point. A range comes from what a
/// variable is given (a literal, a length, a remainder, the ints a `for` counts through) and from the tests on the way
/// to a point: where `i < n` held, `i` is below the largest int, so `i + 1` fits. What isn't known is any int. Nothing is
/// known of a cell, which can change, nor of what a parameter is given or a call gives back.
module internal Transpiler.Wasm.CoreIrIntRanges

open System
open System.Collections.Generic
open NyxCompiler
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrRewrite

/// The ints from `Low` to `High`, both included.
[<Struct>]
type private Range = { Low: int64; High: int64 }

/// Every int.
let private any = { Low = Int64.MinValue; High = Int64.MaxValue }

let private exactly (value: int64) = { Low = value; High = value }

/// The ints from 0 to `high`.
let private upTo (high: int64) = { Low = 0L; High = high }

/// The ints in either range, and those between them.
let private either (first: Range) (second: Range) = { Low = min first.Low second.Low; High = max first.High second.High }

/// The ints in both ranges, or `first` where there are none: code that never runs, of which nothing need be known.
let private both (first: Range) (second: Range) =
    let low, high = max first.Low second.Low, min first.High second.High
    if low <= high then { Low = low; High = high } else first

/// Whether no two ints of the ranges `a` and `b` overflow `op`, one of `+`, `-` and `*`, and the range its result is in,
/// which is an int whatever they are: one that overflows stops the program.
let private arithmetic (op: string) (a: Range) (b: Range) : struct (bool * Range) =
    let wide (value: int64) : Int128 = Int128.op_Implicit value
    let bounds =
        match op with
        | "+" -> [ wide a.Low + wide b.Low; wide a.High + wide b.High ]
        | "-" -> [ wide a.Low - wide b.High; wide a.High - wide b.Low ]
        | _ -> [ for x in [ a.Low; a.High ] do for y in [ b.Low; b.High ] -> wide x * wide y ]
    let low, high = List.min bounds, List.max bounds
    let least, greatest = wide Int64.MinValue, wide Int64.MaxValue
    let within (bound: Int128) = int64 (max least (min greatest bound))
    struct (low >= least && high <= greatest, { Low = within low; High = within high })

/// The intrinsic that does `op` without a check.
let private unchecked (op: string) : string option =
    match op with
    | "+" -> Some Intrinsics.wrappingAdd
    | "-" -> Some Intrinsics.wrappingSub
    | "*" -> Some Intrinsics.wrappingMul
    | _ -> None

/// The operator of the comparison that holds when `op`'s doesn't.
let private negated (op: string) =
    match op with
    | "<" -> ">="
    | "<=" -> ">"
    | ">" -> "<="
    | ">=" -> "<"
    | "==" -> "!="
    | "!=" -> "=="
    | other -> other

/// The operator that says of `b` and `a` what `op` says of `a` and `b`.
let private swapped (op: string) =
    match op with
    | "<" -> ">"
    | "<=" -> ">="
    | ">" -> "<"
    | ">=" -> "<="
    | other -> other

/// The ints of `a` for which `a op b` can hold.
let private holding (op: string) (a: Range) (b: Range) : Range =
    match op with
    | "<" when b.High > Int64.MinValue -> both a { any with High = b.High - 1L }
    | "<=" -> both a { any with High = b.High }
    | ">" when b.Low < Int64.MaxValue -> both a { any with Low = b.Low + 1L }
    | ">=" -> both a { any with Low = b.Low }
    | "==" -> both a b
    | "!=" when b.Low = b.High && a.Low < a.High ->
        if a.Low = b.Low then { a with Low = a.Low + 1L }
        elif a.High = b.Low then { a with High = a.High - 1L }
        else a
    | _ -> a

/// The range the ints of a sized integer type are in, those of them that are ints.
let private ofSized (integer: SizedInteger) : Range =
    let bits = SizedInteger.bits integer
    match SizedInteger.isSigned integer with
    | true when bits < 64 -> { Low = -(1L <<< (bits - 1)); High = (1L <<< (bits - 1)) - 1L }
    | false when bits < 64 -> upTo ((1L <<< bits) - 1L)
    | _ -> any

/// The ints that need no more bits than `high`, which is not negative.
let private asManyBits (high: int64) : Range =
    let used = 64 - Numerics.BitOperations.LeadingZeroCount(uint64 high)
    upTo (if used >= 63 then Int64.MaxValue else (1L <<< used) - 1L)

/// The range an intrinsic's result is in, given its arguments' types and ranges.
let private ofIntrinsic (name: string) (args: Atom list) (ranges: Range list) : Range =
    let notNegative (range: Range) = range.Low >= 0L
    match args, ranges with
    | [ _ ], _ when name = Intrinsics.arrayLength -> upTo (int64 UInt32.MaxValue)
    // Its helper gives an `i32`, which is sign-extended.
    | [ _ ], _ when name = Intrinsics.stringLength -> ofSized SizedInteger.Int32
    | [ arg ], _ when name = Intrinsics.intCast ->
        match atomType arg with
        | IrSized integer -> ofSized integer
        | _ -> any
    | _, [ a; b ] when name = Intrinsics.bitAnd ->
        match notNegative a, notNegative b with
        | true, true -> upTo (min a.High b.High)
        | true, false -> upTo a.High
        | false, true -> upTo b.High
        | false, false -> any
    | _, [ a; b ] when (name = Intrinsics.bitOr || name = Intrinsics.bitXor) && notNegative a && notNegative b -> asManyBits (max a.High b.High)
    // A count is taken modulo 64.
    | [ _; AInt count ], a :: _ when name = Intrinsics.shiftRight -> let count = int (count &&& 63L) in { Low = a.Low >>> count; High = a.High >>> count }
    | [ _; AInt count ], a :: _ when name = Intrinsics.shiftRightUnsigned && (count &&& 63L) > 0L && not (notNegative a) ->
        upTo (int64 (UInt64.MaxValue >>> int (count &&& 63L)))
    | [ _; AInt count ], a :: _ when name = Intrinsics.shiftRightUnsigned && notNegative a -> let count = int (count &&& 63L) in { Low = a.Low >>> count; High = a.High >>> count }
    | _, a :: _ when (name = Intrinsics.shiftRight || name = Intrinsics.shiftRightUnsigned) && notNegative a -> upTo a.High
    | _ -> any

/// The range `a // b` or `a % b` is in. Both round towards the smallest int, so a remainder has the divisor's sign.
let private ofDivision (op: string) (a: Range) (b: Range) : Range =
    if b.Low < 1L then any
    elif op = "%" then upTo (if a.Low >= 0L then min a.High (b.High - 1L) else b.High - 1L)
    else { Low = min a.Low 0L; High = max a.High 0L }

/// What is known at a point of a function: the range of each int variable, those not here being any int; what each bool
/// variable is worked out from; and, of each variable that is another by another name, which.
type private Known =
    { Ranges: Map<int, Range>
      Tests: Map<int, Expr>
      Names: Map<int, int> }

/// The walk of a function whose cells, the variables that are assigned, are `cells`.
type private Walk(cells: HashSet<int>) =
    let named (known: Known) (var: Var) = known.Names |> Map.tryFind var.Id |> Option.defaultValue var.Id

    let rangeOf (known: Known) (atom: Atom) : Range =
        match atom with
        | AInt value -> exactly value
        | AVar var -> known.Ranges |> Map.tryFind (named known var) |> Option.defaultValue any
        | _ -> any

    /// `known`, with `atom`, an int, in `range`.
    let narrowed (known: Known) (atom: Atom) (range: Range) : Known =
        match atom with
        | AVar var when not (cells.Contains var.Id) -> { known with Ranges = known.Ranges.Add(named known var, range) }
        | _ -> known

    /// What is known once `var` is bound to `value`, an int of which is in `range`.
    let bound (known: Known) (var: Var) (value: Expr) (range: Range) : Known =
        if cells.Contains var.Id then known
        else
            match var.Type, value.Kind with
            | (IrInt | IrBool), Atom(AVar other) when not (cells.Contains other.Id) -> { known with Names = known.Names.Add(var.Id, named known other) }
            | IrInt, _ -> { known with Ranges = known.Ranges.Add(var.Id, range); Names = known.Names.Remove var.Id }
            | IrBool, _ -> { known with Tests = known.Tests.Add(var.Id, value); Names = known.Names.Remove var.Id }
            | _ -> known

    /// The range the value of `e`, an int, is in, its own operators aside: what it is worked out from is left as it is.
    let rec valueRange (known: Known) (e: Expr) : Range =
        if e.Type <> IrInt then any
        else
            match e.Kind with
            | Atom atom -> rangeOf known atom
            | Prim(Binary op, [ a; b ]) ->
                let a, b = rangeOf known a, rangeOf known b
                match op with
                | "//"
                | "%" -> ofDivision op a b
                | "+"
                | "-"
                | "*" -> let struct (_, range) = arithmetic op a b in range
                | _ -> any
            | CallRuntime(name, args, _) -> ofIntrinsic name args (args |> List.map (rangeOf known))
            | _ -> any

    /// What is known where `e`, a bool, is `holds`.
    let rec assumed (known: Known) (e: Expr) (holds: bool) : Known =
        match e.Kind with
        | Atom(AVar var) ->
            match known.Tests |> Map.tryFind (named known var) with
            | Some test -> assumed known test holds
            | None -> known
        | Prim(Not, [ operand ]) -> assumed known (Expr.make (Atom operand) IrBool) (not holds)
        | Prim(Binary op, [ a; b ]) when atomType a = IrInt && atomType b = IrInt ->
            let op = if holds then op else negated op
            let ofA, ofB = rangeOf known a, rangeOf known b
            let known = narrowed known a (holding op ofA ofB)
            narrowed known b (holding (swapped op) ofB ofA)
        | Prim(Binary("and" | "or" as op), [ a; b ]) when (op = "and") = holds ->
            let ofAtom (known: Known) (atom: Atom) = assumed known (Expr.make (Atom atom) IrBool) holds
            ofAtom (ofAtom known a) b
        // `a and b`, and `a or b`, which work out `b` only where `a` doesn't decide it.
        | If(condition, onTrue, { Kind = Atom(ABool false) }) when holds -> assumed (assumed known (Expr.make (Atom condition) IrBool) true) onTrue true
        | If(condition, { Kind = Atom(ABool true) }, onFalse) when not holds -> assumed (assumed known (Expr.make (Atom condition) IrBool) false) onFalse false
        | Let(var, value, body) -> assumed (bound known var value (valueRange known value)) body holds
        | _ -> known

    /// What is known in the arm of a `match` that `patterns` match `scrutinees` in.
    let matched (known: Known) (scrutinees: Var list) (patterns: Pattern list) : Known =
        (known, List.zip scrutinees patterns)
        ||> List.fold (fun known (scrutinee, pattern) ->
            let atom = AVar scrutinee
            match scrutinee.Type, pattern with
            | IrInt, PInt value -> narrowed known atom (holding "==" (rangeOf known atom) (exactly value))
            | IrInt, PIntRange(first, last) when first <= last -> narrowed known atom (both (rangeOf known atom) { Low = first; High = last })
            | IrBool, PBool value -> assumed known (Expr.make (Atom atom) IrBool) value
            | (IrInt | IrBool), PBind var when not (cells.Contains var.Id || cells.Contains scrutinee.Id) -> { known with Names = known.Names.Add(var.Id, named known scrutinee) }
            | _ -> known)

    /// `e` with the operators in it that can't overflow unchecked, and the range its value is in, if it is an int; none
    /// where it never gives one.
    member this.Rewrite(known: Known, e: Expr) : Expr * Range option =
        let links, last = Chain.split e
        // A chain is as long as the function, so it is walked in a loop.
        let mutable known = known
        let rewritten =
            links
            |> List.map (fun link ->
                match link.Kind with
                | Let(var, value, following) ->
                    let value, range = this.Rewrite(known, value)
                    known <- bound known var value (range |> Option.defaultValue any)
                    { link with Kind = Let(var, value, following) }
                | Do(value, following) -> { link with Kind = Do(fst (this.Rewrite(known, value)), following) }
                | _ -> link)
        let last, range = this.Last(known, last)
        Chain.rebuild Chain.relink rewritten last, range

    member private this.Last(known: Known, e: Expr) : Expr * Range option =
        let inside (known: Known) (inner: Expr) = fst (this.Rewrite(known, inner))
        let joined (ranges: Range option list) = match List.choose id ranges with [] -> None | some -> Some(List.reduce either some)
        match e.Kind with
        | Prim(Binary op, [ a; b ]) when e.Type = IrInt && (unchecked op).IsSome ->
            let struct (fits, range) = arithmetic op (rangeOf known a) (rangeOf known b)
            (if fits then { e with Kind = CallRuntime((unchecked op).Value, [ a; b ], true) } else e), Some range
        | If(condition, onTrue, onFalse) ->
            let test = Expr.make (Atom condition) IrBool
            let onTrue, whenTrue = this.Rewrite(assumed known test true, onTrue)
            let onFalse, whenFalse = this.Rewrite(assumed known test false, onFalse)
            { e with Kind = If(condition, onTrue, onFalse) }, joined [ whenTrue; whenFalse ]
        | Match(scrutinees, arms) ->
            let arms, ranges =
                arms
                |> List.map (fun arm ->
                    let body, range = this.Rewrite(matched known scrutinees arm.Patterns, arm.Body)
                    { arm with Body = body }, range)
                |> List.unzip
            { e with Kind = Match(scrutinees, arms) }, joined ranges
        | ForEach loop ->
            let inBody =
                (known, loop.Streams)
                ||> List.fold (fun known stream ->
                    match stream.Source with
                    | OverRange(first, last, includesLast) ->
                        let first, last = rangeOf known first, rangeOf known last
                        // The body runs only where there is an int between the two.
                        let element = both (both any { any with Low = first.Low }) { any with High = last.High }
                        let element = if includesLast then element else holding "<" element last
                        { known with Ranges = known.Ranges.Add(stream.Element.Id, element) }
                    | OverRangeFrom first -> { known with Ranges = known.Ranges.Add(stream.Element.Id, { any with Low = (rangeOf known first).Low }) }
                    | _ -> known)
            { e with Kind = ForEach { loop with Body = inside inBody loop.Body } }, None
        | While loop ->
            let condition = inside known loop.Condition
            { e with Kind = While { loop with Condition = condition; Body = inside (assumed known loop.Condition true) loop.Body } }, None
        | Crash _
        | CrashWith _ -> e, None
        | _ -> Expr.map (inside known) e, Some(valueRange known e)

/// Whether a function adds, subtracts or multiplies ints, and so is worth walking.
let private hasArithmetic (func: Function) =
    func.Body |> existsExpr (fun e -> match e.Kind with Prim(Binary op, _) -> e.Type = IrInt && (unchecked op).IsSome | _ -> false)

/// Each function with the overflow checks that can't fail left out, kept with it (see `FunctionMemo`).
let private withoutNeedless =
    FunctionMemo.Memo(fun func ->
        if not (hasArithmetic func) then func
        else
            let cells = HashSet<int>()
            func.Body |> iterExprs (fun e -> match e.Kind with Assign(var, _) -> cells.Add var.Id |> ignore | _ -> ())
            let known = { Ranges = Map.empty; Tests = Map.empty; Names = Map.empty }
            { func with Body = fst (Walk(cells).Rewrite(known, func.Body)) })

/// `func` with its operators on ints that can't overflow unchecked.
let withoutNeedlessChecks (func: Function) : Function = withoutNeedless.Of func
