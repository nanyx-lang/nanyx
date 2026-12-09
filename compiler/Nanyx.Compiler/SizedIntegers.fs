namespace NyxCompiler

/// An integer type of a fixed width other than `int`, which is `Int64` (see the Sized numbers page of the docs). Each is
/// a primitive type of its name, `TyPrimitive "Int32"`.
[<RequireQualifiedAccess>]
type SizedInteger =
    | Int8
    | Int16
    | Int32
    | UInt8
    | UInt16
    | UInt32
    | UInt64

module SizedInteger =
    let all =
        [ SizedInteger.Int8; SizedInteger.Int16; SizedInteger.Int32; SizedInteger.UInt8; SizedInteger.UInt16; SizedInteger.UInt32; SizedInteger.UInt64 ]

    /// The type's name, as it is written and printed.
    let name (integer: SizedInteger) =
        match integer with
        | SizedInteger.Int8 -> "Int8"
        | SizedInteger.Int16 -> "Int16"
        | SizedInteger.Int32 -> "Int32"
        | SizedInteger.UInt8 -> "UInt8"
        | SizedInteger.UInt16 -> "UInt16"
        | SizedInteger.UInt32 -> "UInt32"
        | SizedInteger.UInt64 -> "UInt64"

    /// The name the type had before #3894, which is a warning with a fix that writes `name` (see `BuiltinTypeNames`).
    let formerName (integer: SizedInteger) =
        match integer with
        | SizedInteger.Int8 -> "I8"
        | SizedInteger.Int16 -> "I16"
        | SizedInteger.Int32 -> "I32"
        | SizedInteger.UInt8 -> "U8"
        | SizedInteger.UInt16 -> "U16"
        | SizedInteger.UInt32 -> "U32"
        | SizedInteger.UInt64 -> "U64"

    /// How many bits a value of the type has.
    let bits (integer: SizedInteger) =
        match integer with
        | SizedInteger.Int8
        | SizedInteger.UInt8 -> 8
        | SizedInteger.Int16
        | SizedInteger.UInt16 -> 16
        | SizedInteger.Int32
        | SizedInteger.UInt32 -> 32
        | SizedInteger.UInt64 -> 64

    /// Whether the type has negative values.
    let isSigned (integer: SizedInteger) =
        match integer with
        | SizedInteger.Int8
        | SizedInteger.Int16
        | SizedInteger.Int32 -> true
        | SizedInteger.UInt8
        | SizedInteger.UInt16
        | SizedInteger.UInt32
        | SizedInteger.UInt64 -> false

    /// The smallest value of the type.
    let minValue (integer: SizedInteger) : bigint = if isSigned integer then -(pown 2I (bits integer - 1)) else 0I

    /// The largest value of the type.
    let maxValue (integer: SizedInteger) : bigint =
        if isSigned integer then pown 2I (bits integer - 1) - 1I else pown 2I (bits integer) - 1I

    let private byName = all |> List.map (fun integer -> name integer, integer) |> Map.ofList

    /// The type `typeName` names, if it is one.
    let tryOfName (typeName: string) = byName |> Map.tryFind typeName

    /// The type as the checker has it.
    let ty (integer: SizedInteger) = TyPrimitive(name integer)

/// `Float32`, the floating-point type of 32 bits: a primitive type of its name. `float` is `Float64`.
module Float32 =
    let name = "Float32"

    /// The name the type had before #3894, which is a warning with a fix that writes `name` (see `BuiltinTypeNames`).
    let formerName = "F32"

    let ty = TyPrimitive name

/// `char`, one Unicode scalar value: a code point from 0 to 0x10FFFF that isn't a surrogate. A primitive type of its
/// name, 4 bytes at run time. A string literal is a `char` where one is expected (see `CharLiterals`).
module Chars =
    let name = "char"

    let ty = TyPrimitive name

    /// The one Unicode scalar value `text` is, if it is exactly one.
    let scalarOf (text: string) : int option =
        match text.EnumerateRunes() |> Seq.truncate 2 |> List.ofSeq with
        | [ rune ] when not (System.Char.IsSurrogate(text, 0)) || text.Length = 2 -> Some rune.Value
        | _ -> None

    /// The type `char`.
    let (|CharType|_|) (ty: Ty) =
        match ty with
        | TyPrimitive typeName when typeName = name -> Some ()
        | _ -> None

/// The names `int` and `float` are written by as the sized numbers they are, `Int64` and `Float64`. The compiler works
/// with `int` and `float`, and writes each of these as its alias before inference (see `BuiltinTypeNames`).
module WideNumberNames =
    let int64 = "Int64"
    let float64 = "Float64"

/// Whether `typeName` names a sized number type other than `int` and `float`: a sized integer or `Float32`.
module SizedNumber =
    let isName (typeName: string) = typeName = Float32.name || (SizedInteger.tryOfName typeName).IsSome

    /// Each name a sized number type had before #3894, `I32` or `F64`, and the name it has now, `Int32` or `Float64`. A
    /// former name is a warning with a fix that writes the new one (see `BuiltinTypeNames`).
    let formerNames : (string * string) list =
        (SizedInteger.all |> List.map (fun integer -> SizedInteger.formerName integer, SizedInteger.name integer))
        @ [ "I64", WideNumberNames.int64; Float32.formerName, Float32.name; "F64", WideNumberNames.float64 ]

    /// Each former name of a conversion to a sized number, `toI8`, and its name now, `toInt8`: a conversion is named after
    /// the type it converts to (`int.toInt8`). A former name, called on `int`, `float` or a sized number, is a warning
    /// with a fix that writes the new one (see `BuiltinTypeNames`).
    let formerConversionNames : (string * string) list =
        (SizedInteger.all |> List.map (fun integer -> "to" + SizedInteger.formerName integer, "to" + SizedInteger.name integer))
        @ [ "to" + Float32.formerName, "to" + Float32.name ]

/// Matches the types of the sized numbers.
[<AutoOpen>]
module SizedIntegerPatterns =
    /// The type of a sized integer.
    let (|SizedIntegerType|_|) (ty: Ty) =
        match ty with
        | TyPrimitive name -> SizedInteger.tryOfName name
        | _ -> None

    /// The type `Float32`.
    let (|Float32Type|_|) (ty: Ty) =
        match ty with
        | TyPrimitive typeName when typeName = Float32.name -> Some ()
        | _ -> None

    /// The type of a floating-point number: `float` or `Float32`.
    let (|FloatingType|_|) (ty: Ty) =
        match ty with
        | TyPrimitive "float"
        | Float32Type -> Some ()
        | _ -> None

    /// The type of a sized number other than `int` and `float`: a sized integer or `Float32`.
    let (|SizedNumberType|_|) (ty: Ty) =
        match ty with
        | TyPrimitive name when SizedNumber.isName name -> Some ty
        | _ -> None
