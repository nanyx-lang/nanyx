---
title: "prelude: conversions"
description: Converting between int, float and the sized number types
order: 6
---

Conversions between `int`, `float` and the [sized number types](../language-guide/sized-numbers), and reading the sized number types from text. They are in the [prelude](prelude), so no import is needed. A conversion that cannot hold every value gives back `#outOfRange` for one it cannot.

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `int.toInt8`

```nanyx fragment
def int.toInt8: int -> #some(Int8) | #outOfRange
```

## `int.toInt16`

```nanyx fragment
def int.toInt16: int -> #some(Int16) | #outOfRange
```

## `int.toInt32`

```nanyx fragment
def int.toInt32: int -> #some(Int32) | #outOfRange
```

## `int.toUInt8`

```nanyx fragment
def int.toUInt8: int -> #some(UInt8) | #outOfRange
```

## `int.toUInt16`

```nanyx fragment
def int.toUInt16: int -> #some(UInt16) | #outOfRange
```

## `int.toUInt32`

```nanyx fragment
def int.toUInt32: int -> #some(UInt32) | #outOfRange
```

## `int.toUInt64`

```nanyx fragment
def int.toUInt64: int -> #some(UInt64) | #outOfRange
```

## `int.toFloat32`

```nanyx fragment
def int.toFloat32: int -> Float32
```

## `Int8.toInt`

```nanyx fragment
def Int8.toInt: Int8 -> int
```

## `Int8.toInt16`

```nanyx fragment
def Int8.toInt16: Int8 -> Int16
```

## `Int8.toInt32`

```nanyx fragment
def Int8.toInt32: Int8 -> Int32
```

## `Int8.toUInt8`

```nanyx fragment
def Int8.toUInt8: Int8 -> #some(UInt8) | #outOfRange
```

## `Int8.toUInt16`

```nanyx fragment
def Int8.toUInt16: Int8 -> #some(UInt16) | #outOfRange
```

## `Int8.toUInt32`

```nanyx fragment
def Int8.toUInt32: Int8 -> #some(UInt32) | #outOfRange
```

## `Int8.toUInt64`

```nanyx fragment
def Int8.toUInt64: Int8 -> #some(UInt64) | #outOfRange
```

## `Int8.toFloat`

```nanyx fragment
def Int8.toFloat: Int8 -> float
```

## `Int8.toFloat32`

```nanyx fragment
def Int8.toFloat32: Int8 -> Float32
```

## `Int16.toInt`

```nanyx fragment
def Int16.toInt: Int16 -> int
```

## `Int16.toInt8`

```nanyx fragment
def Int16.toInt8: Int16 -> #some(Int8) | #outOfRange
```

## `Int16.toInt32`

```nanyx fragment
def Int16.toInt32: Int16 -> Int32
```

## `Int16.toUInt8`

```nanyx fragment
def Int16.toUInt8: Int16 -> #some(UInt8) | #outOfRange
```

## `Int16.toUInt16`

```nanyx fragment
def Int16.toUInt16: Int16 -> #some(UInt16) | #outOfRange
```

## `Int16.toUInt32`

```nanyx fragment
def Int16.toUInt32: Int16 -> #some(UInt32) | #outOfRange
```

## `Int16.toUInt64`

```nanyx fragment
def Int16.toUInt64: Int16 -> #some(UInt64) | #outOfRange
```

## `Int16.toFloat`

```nanyx fragment
def Int16.toFloat: Int16 -> float
```

## `Int16.toFloat32`

```nanyx fragment
def Int16.toFloat32: Int16 -> Float32
```

## `Int32.toInt`

```nanyx fragment
def Int32.toInt: Int32 -> int
```

## `Int32.toInt8`

```nanyx fragment
def Int32.toInt8: Int32 -> #some(Int8) | #outOfRange
```

## `Int32.toInt16`

```nanyx fragment
def Int32.toInt16: Int32 -> #some(Int16) | #outOfRange
```

## `Int32.toUInt8`

```nanyx fragment
def Int32.toUInt8: Int32 -> #some(UInt8) | #outOfRange
```

## `Int32.toUInt16`

```nanyx fragment
def Int32.toUInt16: Int32 -> #some(UInt16) | #outOfRange
```

## `Int32.toUInt32`

```nanyx fragment
def Int32.toUInt32: Int32 -> #some(UInt32) | #outOfRange
```

## `Int32.toUInt64`

```nanyx fragment
def Int32.toUInt64: Int32 -> #some(UInt64) | #outOfRange
```

## `Int32.toFloat`

```nanyx fragment
def Int32.toFloat: Int32 -> float
```

## `Int32.toFloat32`

```nanyx fragment
def Int32.toFloat32: Int32 -> Float32
```

## `UInt8.toInt`

```nanyx fragment
def UInt8.toInt: UInt8 -> int
```

## `UInt8.toInt8`

```nanyx fragment
def UInt8.toInt8: UInt8 -> #some(Int8) | #outOfRange
```

## `UInt8.toInt16`

```nanyx fragment
def UInt8.toInt16: UInt8 -> Int16
```

## `UInt8.toInt32`

```nanyx fragment
def UInt8.toInt32: UInt8 -> Int32
```

## `UInt8.toUInt16`

```nanyx fragment
def UInt8.toUInt16: UInt8 -> UInt16
```

## `UInt8.toUInt32`

```nanyx fragment
def UInt8.toUInt32: UInt8 -> UInt32
```

## `UInt8.toUInt64`

```nanyx fragment
def UInt8.toUInt64: UInt8 -> UInt64
```

## `UInt8.toFloat`

```nanyx fragment
def UInt8.toFloat: UInt8 -> float
```

## `UInt8.toFloat32`

```nanyx fragment
def UInt8.toFloat32: UInt8 -> Float32
```

## `UInt16.toInt`

```nanyx fragment
def UInt16.toInt: UInt16 -> int
```

## `UInt16.toInt8`

```nanyx fragment
def UInt16.toInt8: UInt16 -> #some(Int8) | #outOfRange
```

## `UInt16.toInt16`

```nanyx fragment
def UInt16.toInt16: UInt16 -> #some(Int16) | #outOfRange
```

## `UInt16.toInt32`

```nanyx fragment
def UInt16.toInt32: UInt16 -> Int32
```

## `UInt16.toUInt8`

```nanyx fragment
def UInt16.toUInt8: UInt16 -> #some(UInt8) | #outOfRange
```

## `UInt16.toUInt32`

```nanyx fragment
def UInt16.toUInt32: UInt16 -> UInt32
```

## `UInt16.toUInt64`

```nanyx fragment
def UInt16.toUInt64: UInt16 -> UInt64
```

## `UInt16.toFloat`

```nanyx fragment
def UInt16.toFloat: UInt16 -> float
```

## `UInt16.toFloat32`

```nanyx fragment
def UInt16.toFloat32: UInt16 -> Float32
```

## `UInt32.toInt`

```nanyx fragment
def UInt32.toInt: UInt32 -> int
```

## `UInt32.toInt8`

```nanyx fragment
def UInt32.toInt8: UInt32 -> #some(Int8) | #outOfRange
```

## `UInt32.toInt16`

```nanyx fragment
def UInt32.toInt16: UInt32 -> #some(Int16) | #outOfRange
```

## `UInt32.toInt32`

```nanyx fragment
def UInt32.toInt32: UInt32 -> #some(Int32) | #outOfRange
```

## `UInt32.toUInt8`

```nanyx fragment
def UInt32.toUInt8: UInt32 -> #some(UInt8) | #outOfRange
```

## `UInt32.toUInt16`

```nanyx fragment
def UInt32.toUInt16: UInt32 -> #some(UInt16) | #outOfRange
```

## `UInt32.toUInt64`

```nanyx fragment
def UInt32.toUInt64: UInt32 -> UInt64
```

## `UInt32.toFloat`

```nanyx fragment
def UInt32.toFloat: UInt32 -> float
```

## `UInt32.toFloat32`

```nanyx fragment
def UInt32.toFloat32: UInt32 -> Float32
```

## `UInt64.toInt`

```nanyx fragment
def UInt64.toInt: UInt64 -> #some(int) | #outOfRange
```

## `UInt64.toInt8`

```nanyx fragment
def UInt64.toInt8: UInt64 -> #some(Int8) | #outOfRange
```

## `UInt64.toInt16`

```nanyx fragment
def UInt64.toInt16: UInt64 -> #some(Int16) | #outOfRange
```

## `UInt64.toInt32`

```nanyx fragment
def UInt64.toInt32: UInt64 -> #some(Int32) | #outOfRange
```

## `UInt64.toUInt8`

```nanyx fragment
def UInt64.toUInt8: UInt64 -> #some(UInt8) | #outOfRange
```

## `UInt64.toUInt16`

```nanyx fragment
def UInt64.toUInt16: UInt64 -> #some(UInt16) | #outOfRange
```

## `UInt64.toUInt32`

```nanyx fragment
def UInt64.toUInt32: UInt64 -> #some(UInt32) | #outOfRange
```

## `UInt64.toFloat`

```nanyx fragment
def UInt64.toFloat: UInt64 -> float
```

## `UInt64.toFloat32`

```nanyx fragment
def UInt64.toFloat32: UInt64 -> Float32
```

## `float.toFloat32`

```nanyx fragment
def float.toFloat32: float -> Float32
```

`x` as the nearest `Float32`, or an infinity past the largest `Float32`.

## `Float32.toFloat`

```nanyx fragment
def Float32.toFloat: Float32 -> float
```

`x` as a `float`, which holds every `Float32` exactly.

## `float.toInt`

```nanyx fragment
def float.toInt: float, #truncate | #round | #floor | #ceil -> int
```

`x` as an `int`, made whole as `mode` says: `float.toInt(2.5, #round)` is 3. A value that is
NaN, infinite or past the range of `int` stops the program; see [`float.tryToInt`](#floattrytoint).

## `float.tryToInt`

```nanyx fragment
def float.tryToInt: float, #truncate | #round | #floor | #ceil -> #some(int) | #outOfRange
```

`x` as an `int`, made whole as `mode` says, or `#outOfRange` when it is NaN, infinite or past
the range of `int`.

## `Float32.toInt`

```nanyx fragment
def Float32.toInt: Float32, #truncate | #round | #floor | #ceil -> int
```

`x` as an `int`, as [`float.toInt`](#floattoint) makes it one.

## `Float32.tryToInt`

```nanyx fragment
def Float32.tryToInt: Float32, #truncate | #round | #floor | #ceil -> #some(int) | #outOfRange
```

`x` as an `int`, or `#outOfRange`, as [`float.tryToInt`](#floattrytoint) makes it one.

## `float.format`

```nanyx fragment
def float.format: (float, decimals: int) -> string
```

`x` in decimal with `decimals` digits after the point, rounded to the nearest such decimal with
halves away from zero, as [`float.toInt`](#floattoint) rounds with `#round`: `float.format(2.5, decimals = 0)`
is `"3"` and `float.format(-1.875, decimals = 2)` is `"-1.88"`. It is a shorthand for
[`format`](prelude-format#format-1) with the spec `"z.{decimals}f"`, and how an interpolation hole writes a float to a given
precision: `"{price \float.format(decimals = 2)}"`.

It rounds `x` as it is held, which is often a little above or below the decimal it was written
as: `1.005` is held as 1.00499999…, so with 2 decimals it is `"1.00"`. Digits past the 15th or so
significant one are written as zeros. A value that rounds to zero has no sign: `-0.001` with 2
decimals is `"0.00"`. With `decimals` of 0 or less there is no point. NaN and the infinities are
written as [`float.toString`](prelude-contexts#floattostring) writes them.

## `Int8.fromString`

```nanyx fragment
def Int8.fromString: string -> #some(Int8) | #invalidInt8
```

The `Int8` `s` writes in decimal, or `#invalidInt8` for anything else, a number past the range of
`Int8` included.

## `Int16.fromString`

```nanyx fragment
def Int16.fromString: string -> #some(Int16) | #invalidInt16
```

The `Int16` `s` writes in decimal, or `#invalidInt16` for anything else, a number past the range of
`Int16` included.

## `Int32.fromString`

```nanyx fragment
def Int32.fromString: string -> #some(Int32) | #invalidInt32
```

The `Int32` `s` writes in decimal, or `#invalidInt32` for anything else, a number past the range of
`Int32` included.

## `UInt8.fromString`

```nanyx fragment
def UInt8.fromString: string -> #some(UInt8) | #invalidUInt8
```

The `UInt8` `s` writes in decimal, or `#invalidUInt8` for anything else, a leading `-` or a number
past the range of `UInt8` included.

## `UInt16.fromString`

```nanyx fragment
def UInt16.fromString: string -> #some(UInt16) | #invalidUInt16
```

The `UInt16` `s` writes in decimal, or `#invalidUInt16` for anything else, a leading `-` or a number
past the range of `UInt16` included.

## `UInt32.fromString`

```nanyx fragment
def UInt32.fromString: string -> #some(UInt32) | #invalidUInt32
```

The `UInt32` `s` writes in decimal, or `#invalidUInt32` for anything else, a leading `-` or a number
past the range of `UInt32` included.

## `UInt64.fromString`

```nanyx fragment
def UInt64.fromString: string -> #some(UInt64) | #invalidUInt64
```

The `UInt64` `s` writes in decimal, with an optional leading `+`, or `#invalidUInt64` for anything
else, a leading `-` or a number past 18446744073709551615 included. It reads its digits itself,
as the largest `UInt64`s are past the range of `int`.

## `Float32.fromString`

```nanyx fragment
def Float32.fromString: string -> #some(Float32) | #invalidFloat32
```

The `Float32` nearest the float `s` writes, as `float.fromString` reads it, or `#invalidFloat32` for
anything else. A number too large for a `Float32` is infinity.

<!-- End of the generated reference. -->
