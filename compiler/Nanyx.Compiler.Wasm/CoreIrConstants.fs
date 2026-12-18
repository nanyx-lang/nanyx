/// What an instruction on constants gives, worked out while the core IR is simplified (see "Constants" in
/// `docs/src/content/deep-dives/inlining.md`): an operator on literals, a string joined to another, and text made only of
/// literals. Two string literals joined by `++` are joined already when `++` is lowered. An instruction that would stop the program, as `+` on ints that overflows or `//` by zero does, is never
/// worked out: it is left to stop the program when it runs.
module internal Transpiler.Wasm.CoreIrConstants

open System
open NyxCompiler
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.WasmRuntime

/// Whether `atom` is a literal whose value the simplifier can work with: an int, a sized integer or `char`, a `bool` or a
/// string.
let isConstant (atom: Atom) =
    match atom with
    | AInt _
    | ASized _
    | ABool _
    | AString _ -> true
    | _ -> false

/// The value of a sized integer held as `bits`, as a number that compares as the type's values do: an unsigned type's
/// bits are its value, and a signed type's lowest bits are sign-extended.
let private sizedValue (integer: SizedInteger) (bits: int64) : Int128 =
    let width = SizedInteger.bits integer
    if SizedInteger.isSigned integer then
        let shift = 64 - width
        Int128.op_Implicit ((bits <<< shift) >>> shift)
    else
        let mask = if width = 64 then UInt64.MaxValue else (1UL <<< width) - 1UL
        Int128.op_Implicit (uint64 bits &&& mask)

/// The `bool` a comparison `op` gives for two values that compare as `order` says (negative, zero or positive).
let private compared (op: string) (order: int) : bool option =
    match op with
    | "==" -> Some(order = 0)
    | "!=" -> Some(order <> 0)
    | "<" -> Some(order < 0)
    | "<=" -> Some(order <= 0)
    | ">" -> Some(order > 0)
    | ">=" -> Some(order >= 0)
    | _ -> None

/// `a op b` on ints, unless it would stop the program: `+`, `-` and `*` that overflow, and `//` or `%` by zero or of the
/// smallest int by -1. `//` and `%` floor, as `DivisionCode.intHelper`'s helpers do.
let private intArithmetic (op: string) (a: int64) (b: int64) : int64 option =
    let within (exact: Int128) =
        if exact >= Int128.op_Implicit Int64.MinValue && exact <= Int128.op_Implicit Int64.MaxValue then Some(int64 exact) else None
    let a', b' = Int128.op_Implicit a, Int128.op_Implicit b
    match op with
    | "+" -> within (a' + b')
    | "-" -> within (a' - b')
    | "*" -> within (a' * b')
    | "//" | "%" when b = 0L || (a = Int64.MinValue && b = -1L) -> None
    | "//" ->
        let q = a / b
        Some(if (a % b <> 0L) && ((a < 0L) <> (b < 0L)) then q - 1L else q)
    | "%" ->
        let r = a % b
        Some(if r <> 0L && ((r < 0L) <> (b < 0L)) then r + b else r)
    | _ -> None

/// The atom `Prim(op, operands)` gives as a value of `ty`, when its operands are constants and it cannot stop the program.
/// Arithmetic on sized integers is left as it is, as are operators on floats, which are not atoms.
let operator (op: PrimOp) (operands: Atom list) (ty: IrType) : Atom option =
    match op, operands, ty with
    | Not, [ ABool value ], IrBool -> Some(ABool(not value))
    | Binary op, [ AInt a; AInt b ], IrBool -> compared op (compare a b) |> Option.map ABool
    | Binary op, [ AInt a; AInt b ], IrInt -> intArithmetic op a b |> Option.map AInt
    | Binary op, [ ASized(integer, a); ASized(other, b) ], IrBool when integer = other ->
        compared op (compare (sizedValue integer a) (sizedValue integer b)) |> Option.map ABool
    | Binary "and", [ ABool a; ABool b ], IrBool -> Some(ABool(a && b))
    | Binary "or", [ ABool a; ABool b ], IrBool -> Some(ABool(a || b))
    | Binary("==" | "!=" as op), [ ABool a; ABool b ], IrBool -> compared op (compare a b) |> Option.map ABool
    | _ -> None

/// The string `CallRuntime(name, args)` gives, when it joins two strings that are both literals.
let joined (name: string) (args: Atom list) : Atom option =
    match args with
    | [ AString a; AString b ] when name = Helpers.stringConcat -> Some(AString(a + b))
    | _ -> None

/// The text a hole of `holeType` holding `value` shows, when it is a literal shown as it is written: a string, a `bool`
/// or an int.
let holeText (holeType: HoleType) (value: Atom) : string option =
    match holeType, value with
    | HoleString, AString text -> Some text
    | HoleBool, ABool value -> Some(if value then "true" else "false")
    | HoleInt, AInt value -> Some(string value)
    | _ -> None
