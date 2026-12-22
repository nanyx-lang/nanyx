/// What hovering a built-in type's name shows, in a type or before a dot (see `Hover.builtInTypeAt`): what the type is,
/// from one table, and for a shorthand what it stands for, as `int` is `Int64`. A capitalised name, `List` or `Int64`, is
/// looked up by its alias (see `BuiltinTypeNames.aliasOf`), so both spellings show the same. `ok`, which is `#some()`,
/// shows what it stands for too (see `Hover.okAt`).
module internal NyxCompiler.BuiltInTypeHover

open Parser.Program

/// The docs page on the sized numbers, and the one on the other built-in types.
let private sizedNumbers = "[Sized numbers](https://nanyx.dev/docs/language-guide/sized-numbers)"
let private types = "[Types](https://nanyx.dev/docs/tour/types)"
let private tags = "[Tags](https://nanyx.dev/docs/tour/tags)"

/// A sized integer's description: how many bits it has and whether it is signed.
let private sizedInteger (integer: SizedInteger) =
    let name = SizedInteger.name integer
    let sign = if SizedInteger.isSigned integer then "signed" else "unsigned"
    let article = if SizedInteger.bits integer = 8 then "An" else "A"
    let shorthand = if ShorthandNames.typeOf ShorthandNames.byte = Some name then $", also written `{ShorthandNames.byte}`" else ""
    name, $"type {name}", $"{article} {SizedInteger.bits integer}-bit {sign} integer{shorthand}. See {sizedNumbers}."

/// Each built-in type, by the name the compiler works with: what hover writes for it, and what it says after.
let private descriptions : Map<string, string * string> =
    [ "int", $"type int = {WideNumberNames.int64}", $"`int` is another name for `{WideNumberNames.int64}`, a 64-bit signed integer on every target: an `int` is an `{WideNumberNames.int64}`, not converted to one. See {sizedNumbers}."
      "float", $"type float = {WideNumberNames.float64}", $"`float` is another name for `{WideNumberNames.float64}`, a 64-bit floating-point number: a `float` is a `{WideNumberNames.float64}`. See {sizedNumbers}."
      Float32.name, $"type {Float32.name}", $"A 32-bit floating-point number. See {sizedNumbers}."
      "bool", "type bool = Boolean", $"`bool` is another name for `Boolean`: `true` or `false`. See {types}."
      "string", "type string = Utf8String", $"`string` is another name for `Utf8String`: text, as UTF-8. See {types}."
      Chars.name, $"type {Chars.name}", $"One Unicode scalar value, written `'a'`. See {types}."
      "unit", "type ()", $"The type of `()`, the value that says nothing. See {types}."
      Lists.typeName, $"type {Lists.typeName}(a) = List(a)", $"`list` is another name for `List`, the built-in list type: `list(int)` is `List(int)`. See {types}."
      Maps.typeName, "type Map(k, v)", $"The built-in map type. See {types}."
      Sets.typeName, "type Set(a)", $"The built-in set type. See {types}."
      Arrays.typeName, $"type {Arrays.typeName}(a) = Array(a)", $"`{Arrays.typeName}` is another name for `Array`, the built-in array type. See {types}."
      Seqs.alias, $"type {Seqs.alias}(a) = {Seqs.typeName}(a)", $"`{Seqs.alias}` is another name for `{Seqs.typeName}`, the prelude's lazy sequence. See {types}."
      ShorthandNames.byte, $"type {ShorthandNames.byte} = UInt8", $"`{ShorthandNames.byte}` is another name for `UInt8`, an 8-bit unsigned integer. See {sizedNumbers}." ]
    @ (SizedInteger.all |> List.map sizedInteger)
    |> List.map (fun (name, written, note) -> name, (written, note))
    |> Map.ofList

/// What hover writes for the built-in type `written` names, as `int` or `Int64`, and what it says after, if it is one.
let describe (written: string) : (string * string) option =
    descriptions |> Map.tryFind (BuiltinTypeNames.aliasOf written |> Option.defaultValue written)

/// What hover writes for `ok` in a value or a pattern, `ok = #some()`, or in a type, and what it says after.
let describeOk (inType: bool) : string * string =
    let written = $"{OkSyntax.keyword} = #{OkSyntax.tag}()"
    (if inType then $"type {written}" else written), $"`{OkSyntax.keyword}` is another name for `#{OkSyntax.tag}()`: success, with nothing to give. See {tags}."
