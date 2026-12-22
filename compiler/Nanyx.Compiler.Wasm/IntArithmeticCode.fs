/// `+`, `-` and `*` on ints, written where they are used (#4306). Each is the instruction and a test of whether the
/// result fits; where the test fails, the helper for the operator (see `WasmRuntime.checkedIntHelper`) is called with the
/// same operands. The helper does the arithmetic again and stops the program if it overflowed, so a call is made only
/// on the way to an overflow, or for a product of large numbers, which the test here doesn't decide: the helper then
/// gives back the same result.
module internal Transpiler.Wasm.IntArithmeticCode

open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrEmitLocals
open Transpiler.Wasm.WasmRuntime
open Transpiler.Wasm.Wat

/// How an operand can be read.
type Operand =
    /// Its value is on the stack, and can be read once.
    | OnStack
    /// A local that holds it for as long as the operation takes.
    | Held of local: string
    | Constant of int64

/// The locals an operation keeps an operand from the stack in, and its result. A function's operations share them, since
/// nothing else runs while one does; each is asked for only where it is needed.
type Scratch =
    { Left: Lazy<string>
      Right: Lazy<string>
      Result: Lazy<string> }

/// A function's `Scratch`, its locals made by `freshLocal` from a prefix and a WebAssembly type.
let scratch (freshLocal: string -> string -> string) : Scratch =
    { Left = lazy (freshLocal "__checked_left" "i64")
      Right = lazy (freshLocal "__checked_right" "i64")
      Result = lazy (freshLocal "__checked" "i64") }

/// The helper that does `op`, `+`, `-` or `*`, and stops the program on an overflow.
let private helperOf (op: string) : string option =
    match op with
    | "+" -> Some Helpers.intAdd
    | "-" -> Some Helpers.intSub
    | "*" -> Some Helpers.intMul
    | _ -> None

let private read (operand: Operand) =
    match operand with
    | OnStack -> []
    | Held local -> [ $"local.get ${local}" ]
    | Constant value -> [ $"i64.const {value}" ]

/// The code that leaves 1 when the sum or difference `result` of `left` and `right` does not fit an int. With a constant
/// it is whether the result went the wrong way from the other operand; otherwise it is by the signs of the three.
let private addOverflowed (op: string) (left: Operand) (right: Operand) (result: string) =
    let wentPast (other: Operand) (rises: bool) =
        [ $"local.get ${result}"; yield! read other; (if rises then "i64.lt_s" else "i64.gt_s") ]
    match op, left, right with
    | "+", _, Constant value -> wentPast left (value >= 0L)
    | "+", Constant value, _ -> wentPast right (value >= 0L)
    | "-", _, Constant value -> wentPast left (value < 0L)
    | _ ->
        // The result's sign differs from both operands' of a sum, and from the first of a difference of two of
        // different signs.
        let compared = if op = "+" then [ $"local.get ${result}" ] else read left
        [ yield! read left
          $"local.get ${result}"
          "i64.xor"
          yield! compared
          yield! read right
          "i64.xor"
          "i64.and"
          "i64.const 0"
          "i64.lt_s" ]

/// The code that leaves 1 when the product of `left` and `right` may not fit an int: when either is outside an `Int32`'s
/// range, or, with a constant in that range, when the other is too large to be multiplied by it.
let private mayOverflowProduct (left: Operand) (right: Operand) =
    let outside (operand: Operand) (limit: int64) (range: uint64) =
        [ yield! read operand; $"i64.const {limit}"; "i64.add"; $"i64.const {int64 range}"; "i64.gt_u" ]
    match left, right with
    | other, Constant value
    | Constant value, other when value <> 0L && value > int64 System.Int32.MinValue && value <= int64 System.Int32.MaxValue ->
        let limit = System.Int64.MaxValue / abs value
        outside other limit (2UL * uint64 limit)
    | _ ->
        let shifted (operand: Operand) = [ yield! read operand; "i64.const 2147483648"; "i64.add" ]
        [ yield! shifted left; yield! shifted right; "i64.or"; "i64.const 4294967295"; "i64.gt_u" ]

/// The code of `op`, one of those `helperOf` has a helper for, on `left` and `right`, each given with the code that
/// evaluates it, which is run in order. `helper` gives the name of a helper, which the module then has.
let private checkedOperation (helper: string -> string) (scratch: Scratch) (op: string) (left: Operand * string) (right: Operand * string) : string list =
    let call = $"call ${helper (helperOf op).Value}"
    match left, right with
    // Worked out already unless it overflows (see `CoreIrConstants`).
    | (Constant _, first), (Constant _, second) -> [ first; second; call ]
    | (left, first), (right, second) ->
        // An operand held in a local is read there only if nothing that evaluates the other could change it.
        let left = match left, right with Held _, OnStack -> OnStack | _ -> left
        let kept (operand: Operand) (local: Lazy<string>) = match operand with OnStack -> Held local.Value | _ -> operand
        let keptLeft, keptRight = kept left scratch.Left, kept right scratch.Right
        let evaluated =
            [ if left = OnStack then first
              if right = OnStack then
                  second
                  $"local.set ${scratch.Right.Value}"
              if left = OnStack then $"local.set ${scratch.Left.Value}" ]
        let operands = read keptLeft @ read keptRight
        let result = scratch.Result.Value
        let instruction, mayNotFit =
            match op with
            | "*" -> "i64.mul", mayOverflowProduct keptLeft keptRight
            | "+" -> "i64.add", addOverflowed op keptLeft keptRight result
            | _ -> "i64.sub", addOverflowed op keptLeft keptRight result
        [ yield! evaluated
          yield! operands
          instruction
          $"local.set ${result}"
          yield! mayNotFit
          "if"
          yield! operands
          call
          "drop"
          "end"
          $"local.get ${result}" ]

/// How `atom` can be read, once the code that evaluates it has run.
let private operandOf (atom: Atom) : Operand =
    match atom with
    | AInt value -> Constant value
    | AVar v when v.Kind <> Temp && v.Type = IrInt -> Held(localName v)
    | _ -> OnStack

/// The code of the operator `op` on ints, given each operand with the code that leaves its value on the stack as an
/// `i64`. `helper` gives the name of a helper, which the module then has.
let operation (helper: string -> string) (scratch: Scratch) (op: string) (operands: (Atom * string) list) : string list =
    match operands with
    | [ left, leftCode; right, rightCode ] when (helperOf op).IsSome ->
        checkedOperation helper scratch op (operandOf left, leftCode) (operandOf right, rightCode)
    | _ ->
        let instruction =
            match DivisionCode.intHelper op, wasmIntInstruction op with
            | Some division, _ -> $"call ${helper division}"
            | None, Some instruction -> instruction
            | None, None -> internalError $"no instruction for the operator `{op}` on ints"
        List.map snd operands @ [ instruction ]
