---
title: "Sized numbers"
description: "Numeric types of fixed widths, and what int and float mean"
order: 3.5
---

Nanyx has a few short built-in names for the types almost every program uses: `int`, `float`, `bool`, `string` and
`list`. Numbers also come in fixed widths, for binary data, compact records and talking to hosts, as ordinary named
types:

| Type | Values |
|------|--------|
| `Int8`, `Int16`, `Int32`, `Int64` | signed integers of 8, 16, 32 and 64 bits |
| `UInt8`, `UInt16`, `UInt32`, `UInt64` | unsigned integers of 8, 16, 32 and 64 bits |
| `Float32`, `Float64` | IEEE 754 floating-point numbers of 32 and 64 bits |

`int` is another name for `Int64`, `float` for `Float64` and `byte` for `UInt8`. They are the same types, not conversions of them:

```nanyx
def total: int = 42
def same: Int64 = total -- no conversion needed

def header: array(byte) = [137, 80, 78, 71]
def first: UInt8 = array.fold(header, 0, { _, b -> b })
```

The types were once written `I8` to `U64`, `F32` and `F64`, and the conversions to them named after those names,
`int.toI8`. A type written by its former name is the error
[`NYX0114`](../standard-tools/errors#nyx0114-not-a-built-in-type), with a fix that writes the type's name, and a
conversion called by its former name is an unknown function.

# The same width everywhere

`int` is 64 bits on every target the compiler supports, whatever the size of a pointer there. Nanyx has no
pointer-sized integer, like C#'s `nint` or Rust's `isize`:

- **A program computes the same results everywhere.** With a pointer-sized `int`, a sum that fits on a 64-bit
  target would overflow on a 32-bit one, such as WebAssembly today.
- **Nothing needs one.** Pointer-sized integers exist for pointer arithmetic and indexing raw memory, and Nanyx
  exposes neither.
- **32 bits are too few for a default.** They overflow at about 2.1 billion, which millisecond timestamps, file
  sizes and IDs all pass.

Sixty-four-bit arithmetic is native on every target, WebAssembly included, so the wider default costs little.

# Literals

A number literal takes the numeric type the code around it expects (an annotation, a parameter's type, the other
operand of an operator, a pattern's scrutinee), and is `int` (or `float`, with a decimal point) when nothing says
otherwise:

```nanyx
def small: UInt8 = 200 -- a UInt8
def big = 3_000_000_000 -- an int
def ratio: Float32 = 0.5 -- a Float32
```

A literal that does not fit its type is a compile error: `def small: UInt8 = 300` is rejected, with
`'300' does not fit in UInt8 (0 to 255)`. So is an integer literal past the largest `int` where nothing says otherwise.

An integer literal is only ever of an integer type, and a literal with a decimal point only of a floating-point type:
`def x: float = 1` is a type error, as in Rust, and the error says to write `1.0`.

A local def takes its literal's type where it is defined: `def n = 5` is an `int`, whatever the code after it does
with `n`.

# Arithmetic

Arithmetic and comparison work on two values of the same type, through the [`Add(a)`, `Sub(a)` and
`Num(a)`](./contexts) contexts, which every numeric type has. Nothing is converted implicitly, so adding an `Int32` to an
`int` is a type error until one side is [converted](#conversions).

## Division

`/` divides with a fraction, so on every integer type it gives a `float`, and on `Float32` a `Float32`: each type's
`fraction` ([Num(a)](./contexts#numa)). `//` divides to a whole number of the same type, rounding down, and `%` is what
is left, with the sign of the right operand. On an unsigned type the two never round, and are what they are on any
other; on a signed one, `-7 // 2` is `-4` and `-7 % 2` is `1`:

```nanyx
def a: Int8 = -7
def b: Int8 = 2
println("{a / b} {a // b} {a % b}") -- -3.5 -4 1
```

An `Int64` or `UInt64` past 2<sup>53</sup> is rounded to the nearest `float` before `/` divides it. `//` on a signed type
overflows when it divides the smallest value by -1, whose quotient does not fit, and stops the program as the overflow
below does. `x // 0` and `x % 0` stop the program on every integer type.

## Overflow

Integer arithmetic whose result does not fit its type stops the program with a runtime error, as division by zero
does. It never wraps around silently:

```nanyx
def big: Int32 = 2_000_000_000
def bigger = big + big -- runtime error: the sum does not fit in an Int32
```

`nanyx run` says what went wrong, `Runtime error: integer overflow: the result is out of the range of Int32`, and the
stack trace under it names the function the overflow was in, such as `grow`.

This holds for every integer type, unsigned ones included: subtracting a larger `UInt32` from a smaller one is an
overflow like any other, not a wrap to 4 billion. A program that needs a negative difference converts to a signed type
first.

Each integer type names its bounds, `maxValue` and `minValue`, beside its `zero`: `Int32.maxValue` is `2147483647`,
`int.minValue` is `-9223372036854775808` and `UInt8.minValue` is `0`. A program can check against them before it adds,
or start a running minimum at `int.maxValue`:

```nanyx
def fits: Int32, Int32 -> bool = { a, b ->
  Int32.toInt(a) + Int32.toInt(b) <= Int32.toInt(Int32.maxValue)
}

println(fits(2_000_000_000, 2_000_000_000))
-- false
```

Code that wants arithmetic that wraps on purpose, such as a hash function, asks for it by name: `Int32.wrappingAdd`,
`Int32.wrappingSub` and `Int32.wrappingMul`, on each integer type. That is the only way to get it, so a wrap is always
visible in the code:

```nanyx
def wrapped = Int32.wrappingAdd(2_000_000_000, 2_000_000_000) -- -294967296
```

Hashes, checksums and wire formats also work on a number's bits. `UInt32` and `UInt64` have `bitAnd`, `bitOr`, `bitXor`,
`bitNot`, `shiftLeft`, `shiftRight`, `rotateLeft` and `rotateRight`, each one machine instruction, with none of the
masking that keeping a 32-bit word in an `int` takes. `int` has [its own](../stdlib/prelude-numbers#bits), without the
rotates:

```nanyx
def word: UInt32 = 0x80000001

println(UInt32.rotateLeft(word, 1))
-- 3
```

Swift checks every operation in the same way; Rust checks in debug builds and wraps in release builds. Nanyx checks
in every build, so a program behaves the same however it was compiled. Checking costs a compare and a branch per
operation, which the [principles](../meta/principles) accept in exchange for never computing a wrong answer
silently.

Floating-point arithmetic does not stop: it follows IEEE 754, giving infinities and NaN.

# Conversions

Conversions are [attached definitions](./attached-definitions) on the type being converted, named after the type
converted to: `Int32.toInt`, `UInt8.toInt32`, `Int64.toFloat`, `Float64.toFloat32`. The target is named by its short name where it has
one (`toInt` and `toFloat`, not `toInt64` and `toFloat64`). Like any attached definition, a conversion can be called by its
qualified name or piped into:

```nanyx
def count: Int32 = 7
def wide = Int32.toInt(count)
def same = count \toInt
```

What a conversion takes and gives depends on what it can lose:

| Conversion | Example | Signature |
|------------|---------|-----------|
| Lossless: every value fits | `Int32` to `int`, `UInt8` to `Int32`, `Float32` to `float` | `Int32.toInt: Int32 -> int` |
| Integer to a narrower integer, or between signed and unsigned | `int` to `Int32`, `Int32` to `UInt32` | `Int64.toInt32: Int64 -> #some(Int32) \| #outOfRange` |
| Integer to floating point | `int` to `float` | `Int64.toFloat: Int64 -> float` |
| Floating point to integer | `float` to `int` | `Float64.toInt: Float64, #truncate \| #round \| #floor \| #ceil -> Int64` |
| Floating point to integer, checked | `float` to `int` | `Float64.tryToInt: Float64, #truncate \| #round \| #floor \| #ceil -> #some(Int64) \| #outOfRange` |
| Floating point to a narrower floating point | `float` to `Float32` | `Float64.toFloat32: Float64 -> Float32` |

- **A narrowing integer conversion** is the one that can fail outright, so it returns a tag union and the caller
  decides what to do when the value doesn't fit: `int.toUInt8(300)` is `#outOfRange`, and `int.toUInt8(30)` is
  `#some(30)`.
- **Integer to floating point** rounds to the nearest representable value. A `float` holds integers exactly up to
  2<sup>53</sup>; past that it rounds, as in every language with IEEE 754 floats.
- **Floating point to integer** takes a tag saying how to drop the fraction: `x \toInt(#round)`. A value that is
  NaN, infinite or out of the integer type's range is an overflow, and stops the program. For input that might be
  any of those, `tryToInt` takes the same tag and returns `#outOfRange` instead of stopping.
- **Floating point to a narrower floating point** rounds to the nearest `Float32`, and gives infinity past its range.

`int` is `Int64`, so `int` values have the conversions attached to `Int64`: `Int64.toFloat` is the same definition
whichever name the value's type was written with.

**Which conversions there are.** Every integer type, `int` among them, converts to every other: as the value where the
target holds every value of the source (`UInt8.toInt16`), and as `#some(T) | #outOfRange` where it may not (`int.toUInt8`,
`Int8.toUInt64`). Each also has `toFloat` and `toFloat32`. `float` and `Float32` convert to each other, and to `int` with `toInt`
and `tryToInt`; to reach a narrower integer type from a floating-point number, go through `int`. `nanyx/math`'s
`floor`, `ceil`, `round` and `truncate` are `float.toInt` with each mode.

Narrowing integer conversions have no wrapping form that keeps only the low bits, as `wrappingAdd` does for
arithmetic.

# Reading from text

Each sized type has an attached `fromString`, the mirror of its `toString`, with its own tag for text it cannot read,
as `int.fromString` has ([Reading from text](../stdlib/prelude-contexts#reading-from-text)):

```nanyx fragment
Int8.fromString: string -> #some(Int8) | #invalidInt8
Int16.fromString: string -> #some(Int16) | #invalidInt16
Int32.fromString: string -> #some(Int32) | #invalidInt32
UInt8.fromString: string -> #some(UInt8) | #invalidUInt8
UInt16.fromString: string -> #some(UInt16) | #invalidUInt16
UInt32.fromString: string -> #some(UInt32) | #invalidUInt32
UInt64.fromString: string -> #some(UInt64) | #invalidUInt64
Float32.fromString: string -> #some(Float32) | #invalidFloat32
```

The integer types read what `int.fromString` reads, and a number past the type's range is the type's tag:
`UInt8.fromString("256")` is `#invalidUInt8`. An unsigned type does not read a leading `-`, so `UInt32.fromString("-0")` is
`#invalidUInt32` too. `UInt64.fromString` reads up to `18446744073709551615`, past the range of `int`. `Float32.fromString`
reads what `float.fromString` reads and gives the nearest `Float32`, or infinity past its range. Each gives its type a
`FromString`, so a function that requires one works at the sized types.

How each of these types is held in memory is described in
[Memory management](../deep-dives/memory-management#value-representation).
