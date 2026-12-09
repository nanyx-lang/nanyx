/// Tidying a function's WebAssembly text once it is emitted (#3650): the emitter gives every unit a value, `i32.const 0`,
/// and moves values through locals, and a pair of instructions that only undo each other is left where those meet.
///
/// - A value pushed only to be dropped, `i32.const`, `i64.const` or `local.get` followed by `drop`, is neither pushed nor
///   dropped: a write's unit in a `do`, or the string a `keepAlive` holds. So is one with only the drops of other values
///   between it and its `drop` (`local.get $s` and `call $__nanyx_drop_string`, which leave the stack as it was), as
///   a unit is where the values it was computed from are dropped after it.
/// - `local.tee $x` followed by `drop` is `local.set $x`.
/// - `local.set $x` followed by `local.get $x` leaves the value on the stack, as `local.tee $x`, or with neither
///   instruction when nothing else in the function reads `$x`.
/// - `local.set $x` of a local nothing in the function reads is `drop`.
///
/// Only instructions next to each other are paired, with nothing but place markers (`;;@`) between them, so no value
/// moves past anything. A debug build's probes read the locals they write with `local.get`, so a local a probe shows is
/// read elsewhere and is kept.
module internal Transpiler.Wasm.WatPeephole

open System.Collections.Generic
open System.Text.RegularExpressions

let private readOf = Regex(@"local\.(?:get|tee) (\$[^\s()]+)", RegexOptions.Compiled)

/// How often each local is read in `lines`, by `local.get` or `local.tee`.
let private readsIn (lines: string[]) =
    let counts = Dictionary<string, int>()
    for line in lines do
        for found in readOf.Matches line do
            let name = found.Groups.[1].Value
            counts.[name] <- (match counts.TryGetValue name with | true, n -> n + 1 | _ -> 1)
    counts

/// Whether `instruction` only pushes a value, with no effect: a constant or a local's value.
let private onlyPushes (instruction: string) =
    instruction.StartsWith "i32.const " || instruction.StartsWith "i64.const " || instruction.StartsWith "local.get "

/// `code` with the pairs above taken out, in one pass over it.
let private tidyOnce (code: string) : string =
    let lines = code.Split '\n'
    let reads = readsIn lines
    let kept = Array.copy lines |> Array.map Some
    // The index of the next line after `index` that is an instruction, not a place marker or blank.
    let nextInstruction (index: int) =
        let mutable next = index + 1
        while next < lines.Length && (let t = lines.[next].Trim() in t = "" || t.StartsWith ";;") do
            next <- next + 1
        if next < lines.Length then Some next else None
    // The `drop` that drops the value `index` pushes, when only pairs of a `local.get` and a call of a drop function,
    // which leave the stack as it was, come between them.
    let rec droppedAt (index: int) =
        match nextInstruction index with
        | Some next when lines.[next].Trim() = "drop" -> Some next
        | Some next when lines.[next].Trim().StartsWith "local.get " ->
            match nextInstruction next with
            | Some call when lines.[call].Trim().StartsWith "call $" && CoreIrDrop.isTypeDrop (lines.[call].Trim().Substring "call $".Length) ->
                droppedAt call
            | _ -> None
        | _ -> None
    let mutable index = 0
    while index < lines.Length do
        let instruction = lines.[index].Trim()
        let indent = lines.[index].Substring(0, lines.[index].Length - lines.[index].TrimStart().Length)
        match nextInstruction index with
        | _ when kept.[index].IsSome && instruction.StartsWith "local.set " && not (reads.ContainsKey(instruction.Substring "local.set ".Length)) ->
            kept.[index] <- Some(indent + "drop")
            index <- index + 1
        | Some _ when kept.[index].IsSome && onlyPushes instruction && (droppedAt index).IsSome ->
            let dropped = (droppedAt index).Value
            kept.[index] <- None
            kept.[dropped] <- None
            index <- index + 1
        | Some next when kept.[index].IsSome ->
            let following = lines.[next].Trim()
            if following = "drop" && onlyPushes instruction then
                kept.[index] <- None
                kept.[next] <- None
                index <- next + 1
            elif following = "drop" && instruction.StartsWith "local.tee " then
                kept.[index] <- Some(indent + "local.set " + instruction.Substring "local.tee ".Length)
                kept.[next] <- None
                index <- next + 1
            elif instruction.StartsWith "local.set " && following = "local.get " + instruction.Substring "local.set ".Length then
                let name = instruction.Substring "local.set ".Length
                if reads.[name] = 1 then kept.[index] <- None
                else kept.[index] <- Some(indent + "local.tee " + name)
                kept.[next] <- None
                index <- next + 1
            else index <- index + 1
        | _ -> index <- index + 1
    kept |> Array.choose id |> String.concat "\n"

/// The body `code` of a function (its lines, without the `(func` line and the closing parenthesis), with the pairs
/// above taken out, again until none is left: taking one out can make another, as a `local.set` of a local nothing
/// reads, which becomes `drop`, does of the unit before it.
let tidy (code: string) : string =
    let mutable current = code
    let mutable next = tidyOnce code
    while next <> current do
        current <- next
        next <- tidyOnce current
    next
