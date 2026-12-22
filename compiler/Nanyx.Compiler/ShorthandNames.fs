namespace NyxCompiler

/// The lowercase names of types whose own names the compiler works with: `seq(int)` is the prelude's `Sequence(int)`, and
/// `byte` is `UInt8`. `BuiltinTypeNames` writes the type's name for each before inference, in a type or before a dot, as
/// `byte.toInt` is `UInt8.toInt`. (`int`, `string`, `list` and the rest are the other way round: the compiler works with
/// the lowercase name.)
module ShorthandNames =
    /// `byte`, another name for `UInt8`.
    let byte = "byte"

    let private types = Map.ofList [ Seqs.alias, Seqs.typeName; byte, SizedInteger.name SizedInteger.UInt8 ]

    /// The type `written` is short for, `UInt8` for `byte`; none for any other name.
    let typeOf (written: string) : string option = types |> Map.tryFind written
