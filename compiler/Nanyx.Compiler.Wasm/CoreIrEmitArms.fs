/// How the arms of a `match` are tested when it is emitted (#3649). The parser makes each alternative of an arm, `| "a" | "e" -> body`, an
/// arm of its own with the body they share; here such arms are tested together, with one condition, and the body is
/// emitted once. A set of int or `char` literals that alternatives test is one test of a range, or of a bit in a mask,
/// where that is less work than testing each.
module internal Transpiler.Wasm.CoreIrEmitArms

open NyxCompiler
open Transpiler.Wasm.CoreIr

/// The condition that always holds.
let always = "i32.const 1"

/// 1 when any of `conditions` is: `always` if one of them is.
let anyOf (conditions: string list) =
    if conditions |> List.contains always then always
    else
        match conditions with
        | [] -> "i32.const 0"
        | [ single ] -> single
        | first :: rest -> first + (rest |> List.map (fun condition -> $"\n      {condition}\n      i32.or") |> String.concat "")

/// The arms at the head of `arms` that are alternatives of one: those with the body of the first, whose patterns bind
/// nothing and have no guards, so that what runs is the same whichever matched; and the arms after them.
let alternatives (arms: Arm list) : Arm list * Arm list =
    let plain (arm: Arm) =
        arm.Patterns |> List.forall (fun pattern -> List.isEmpty (Pattern.binds pattern) && List.isEmpty (Pattern.guards pattern))
    match arms with
    | first :: rest when plain first ->
        let same = rest |> List.takeWhile (fun arm -> plain arm && arm.Body = first.Body)
        first :: same, List.skip same.Length rest
    | first :: rest -> [ first ], rest
    | [] -> [], []

/// When each of `alternatives` tests one and the same scrutinee against an int literal, and no other: the scrutinee's
/// index and the literals.
let literalSet (alternatives: Arm list) : (int * int64 list) option =
    let tested (arm: Arm) =
        arm.Patterns
        |> List.indexed
        |> List.filter (fun (_, pattern) -> pattern <> PWildcard)
    match alternatives |> List.map tested with
    | ([ index, _ ] :: _) as all when all |> List.forall (function [ at, PInt _ ] -> at = index | _ -> false) ->
        Some(index, all |> List.map (function [ _, PInt value ] -> value | _ -> 0L) |> List.distinct)
    | _ -> None

/// The WebAssembly type a scrutinee of `ty` is held in, when a set of its literals can be tested as a range or in a
/// mask: an int, or a sized integer or `char` but `UInt64`, whose order is not an `i64`'s.
let private heldForSets (ty: IrType) =
    match ty with
    | IrInt -> Some "i64"
    | IrSized SizedInteger.UInt64 -> None
    | IrSized _ -> Some(CoreIrLayout.valueType ty)
    | _ -> None

/// The fewest literals a mask tests rather than each in turn. Testing k literals takes 4k - 1 instructions (a read, a
/// constant and a comparison each, and an `or` between each two), and the mask 14 on an `i32` or 15 on an `i64`, so from
/// 4 on the mask is no more work; `Features/Matching/MatchArmTests.fs` counts the work of five.
let private maskFrom = 4

/// The test that the value `valueCode` leaves, of type `ty`, is one of `values`, as one test where that is less work
/// than testing each: a range, when they are every value from the least to the greatest, `value - least <= span`
/// unsigned; or a bit of a mask, when there are at least `maskFrom` of them within a mask's width,
/// `value - least < width` unsigned and bit `value - least` of the mask set.
let setTest (valueCode: string) (ty: IrType) (values: int64 list) : string option =
    match heldForSets ty with
    | Some held when values.Length >= 2 ->
        let least, greatest = List.min values, List.max values
        let span = uint64 greatest - uint64 least
        let width = if held = "i64" then 64UL else 32UL
        let offset = $"{valueCode}\n      {held}.const {least}\n      {held}.sub"
        let toI32 = if held = "i64" then "\n      i32.wrap_i64" else ""
        if span = uint64 (values.Length - 1) then
            Some $"{offset}\n      {held}.const {span}\n      {held}.le_u"
        elif values.Length >= maskFrom && span < width then
            let mask = values |> List.fold (fun mask value -> mask ||| (1UL <<< int (uint64 value - uint64 least))) 0UL
            let maskConst = if held = "i64" then string (int64 mask) else string (int32 (uint32 mask))
            Some(
                $"{offset}\n      {held}.const {span + 1UL}\n      {held}.lt_u"
                + $"\n      {held}.const {maskConst}\n      {offset}\n      {held}.shr_u\n      {held}.const 1\n      {held}.and{toI32}"
                + "\n      i32.and"
            )
        else None
    | _ -> None
