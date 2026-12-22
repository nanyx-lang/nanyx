---
title: "prelude: sized numbers"
description: Arithmetic, comparison, hashing and text for Int8 to UInt64 and Float32
order: 5
---

The definitions attached to the [sized number types](../language-guide/sized-numbers), `Int8`, `Int16`, `Int32`, `UInt8`, `UInt16`, `UInt32`, `UInt64` and `Float32`, that give each the operators and contexts `int` and `float` have, the wrapping arithmetic of `int` and the sized integers, and the bitwise functions of `UInt32` and `UInt64`. They are in the [prelude](prelude), so no import is needed. Converting between them is on the [conversions](prelude-conversions) page.

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `Int8.zero`

```nanyx fragment
def Int8.zero: Int8
```

## `Int8.maxValue`

```nanyx fragment
def Int8.maxValue: Int8
```

The largest `Int8`, `127` (`2 ** 7 - 1`). Arithmetic that goes past it stops the
program, and `int.toInt8` of a number past it gives `#outOfRange`.

## `Int8.minValue`

```nanyx fragment
def Int8.minValue: Int8
```

The smallest `Int8`, `-128` (`-(2 ** 7)`). Arithmetic that goes below it stops the
program, and `int.toInt8` of a number below it gives `#outOfRange`.

## `` Int8.`+` ``

```nanyx fragment
def Int8.`+`: Int8, Int8 -> Int8
```

## `` Int8.`-` ``

```nanyx fragment
def Int8.`-`: Int8, Int8 -> Int8
```

## `Int8.negate`

```nanyx fragment
def Int8.negate: Int8 -> Int8
```

## `` Int8.`*` ``

```nanyx fragment
def Int8.`*`: Int8, Int8 -> Int8
```

## `` Int8.`/` ``

```nanyx fragment
def Int8.`/`: Int8, Int8 -> float
```

## `` Int8.`//` ``

```nanyx fragment
def Int8.`//`: Int8, Int8 -> Int8
```

## `` Int8.`%` ``

```nanyx fragment
def Int8.`%`: Int8, Int8 -> Int8
```

## `Int8.fromInt`

```nanyx fragment
def Int8.fromInt: int -> Int8
```

## `Int8.isInteger`

```nanyx fragment
def Int8.isInteger: bool
```

## `Int8.compare`

```nanyx fragment
def Int8.compare: Int8, Int8 -> #less | #equal | #greater
```

## `Int8.hash`

```nanyx fragment
def Int8.hash: Int8 -> int
```

## `Int8.toString`

```nanyx fragment
def Int8.toString: Int8 -> string
```

## `Int16.zero`

```nanyx fragment
def Int16.zero: Int16
```

## `Int16.maxValue`

```nanyx fragment
def Int16.maxValue: Int16
```

The largest `Int16`, `32767` (`2 ** 15 - 1`). Arithmetic that goes past it stops the
program, and `int.toInt16` of a number past it gives `#outOfRange`.

## `Int16.minValue`

```nanyx fragment
def Int16.minValue: Int16
```

The smallest `Int16`, `-32768` (`-(2 ** 15)`). Arithmetic that goes below it stops the
program, and `int.toInt16` of a number below it gives `#outOfRange`.

## `` Int16.`+` ``

```nanyx fragment
def Int16.`+`: Int16, Int16 -> Int16
```

## `` Int16.`-` ``

```nanyx fragment
def Int16.`-`: Int16, Int16 -> Int16
```

## `Int16.negate`

```nanyx fragment
def Int16.negate: Int16 -> Int16
```

## `` Int16.`*` ``

```nanyx fragment
def Int16.`*`: Int16, Int16 -> Int16
```

## `` Int16.`/` ``

```nanyx fragment
def Int16.`/`: Int16, Int16 -> float
```

## `` Int16.`//` ``

```nanyx fragment
def Int16.`//`: Int16, Int16 -> Int16
```

## `` Int16.`%` ``

```nanyx fragment
def Int16.`%`: Int16, Int16 -> Int16
```

## `Int16.fromInt`

```nanyx fragment
def Int16.fromInt: int -> Int16
```

## `Int16.isInteger`

```nanyx fragment
def Int16.isInteger: bool
```

## `Int16.compare`

```nanyx fragment
def Int16.compare: Int16, Int16 -> #less | #equal | #greater
```

## `Int16.hash`

```nanyx fragment
def Int16.hash: Int16 -> int
```

## `Int16.toString`

```nanyx fragment
def Int16.toString: Int16 -> string
```

## `Int32.zero`

```nanyx fragment
def Int32.zero: Int32
```

## `Int32.maxValue`

```nanyx fragment
def Int32.maxValue: Int32
```

The largest `Int32`, `2147483647` (`2 ** 31 - 1`). Arithmetic that goes past it stops the
program, and `int.toInt32` of a number past it gives `#outOfRange`.

## `Int32.minValue`

```nanyx fragment
def Int32.minValue: Int32
```

The smallest `Int32`, `-2147483648` (`-(2 ** 31)`). Arithmetic that goes below it stops the
program, and `int.toInt32` of a number below it gives `#outOfRange`.

## `` Int32.`+` ``

```nanyx fragment
def Int32.`+`: Int32, Int32 -> Int32
```

## `` Int32.`-` ``

```nanyx fragment
def Int32.`-`: Int32, Int32 -> Int32
```

## `Int32.negate`

```nanyx fragment
def Int32.negate: Int32 -> Int32
```

## `` Int32.`*` ``

```nanyx fragment
def Int32.`*`: Int32, Int32 -> Int32
```

## `` Int32.`/` ``

```nanyx fragment
def Int32.`/`: Int32, Int32 -> float
```

## `` Int32.`//` ``

```nanyx fragment
def Int32.`//`: Int32, Int32 -> Int32
```

## `` Int32.`%` ``

```nanyx fragment
def Int32.`%`: Int32, Int32 -> Int32
```

## `Int32.fromInt`

```nanyx fragment
def Int32.fromInt: int -> Int32
```

## `Int32.isInteger`

```nanyx fragment
def Int32.isInteger: bool
```

## `Int32.compare`

```nanyx fragment
def Int32.compare: Int32, Int32 -> #less | #equal | #greater
```

## `Int32.hash`

```nanyx fragment
def Int32.hash: Int32 -> int
```

## `Int32.toString`

```nanyx fragment
def Int32.toString: Int32 -> string
```

## `UInt8.zero`

```nanyx fragment
def UInt8.zero: UInt8
```

## `UInt8.maxValue`

```nanyx fragment
def UInt8.maxValue: UInt8
```

The largest `UInt8`, `255` (`2 ** 8 - 1`). Arithmetic that goes past it stops the
program, and `int.toUInt8` of a number past it gives `#outOfRange`.

## `UInt8.minValue`

```nanyx fragment
def UInt8.minValue: UInt8
```

The smallest `UInt8`, `0`: it has no sign. Arithmetic that goes below it stops the program, and
`int.toUInt8` of a negative number gives `#outOfRange`.

## `` UInt8.`+` ``

```nanyx fragment
def UInt8.`+`: UInt8, UInt8 -> UInt8
```

## `` UInt8.`-` ``

```nanyx fragment
def UInt8.`-`: UInt8, UInt8 -> UInt8
```

## `UInt8.negate`

```nanyx fragment
def UInt8.negate: UInt8 -> UInt8
```

## `` UInt8.`*` ``

```nanyx fragment
def UInt8.`*`: UInt8, UInt8 -> UInt8
```

## `` UInt8.`/` ``

```nanyx fragment
def UInt8.`/`: UInt8, UInt8 -> float
```

## `` UInt8.`//` ``

```nanyx fragment
def UInt8.`//`: UInt8, UInt8 -> UInt8
```

## `` UInt8.`%` ``

```nanyx fragment
def UInt8.`%`: UInt8, UInt8 -> UInt8
```

## `UInt8.fromInt`

```nanyx fragment
def UInt8.fromInt: int -> UInt8
```

## `UInt8.isInteger`

```nanyx fragment
def UInt8.isInteger: bool
```

## `UInt8.compare`

```nanyx fragment
def UInt8.compare: UInt8, UInt8 -> #less | #equal | #greater
```

## `UInt8.hash`

```nanyx fragment
def UInt8.hash: UInt8 -> int
```

## `UInt8.toString`

```nanyx fragment
def UInt8.toString: UInt8 -> string
```

## `UInt16.zero`

```nanyx fragment
def UInt16.zero: UInt16
```

## `UInt16.maxValue`

```nanyx fragment
def UInt16.maxValue: UInt16
```

The largest `UInt16`, `65535` (`2 ** 16 - 1`). Arithmetic that goes past it stops the
program, and `int.toUInt16` of a number past it gives `#outOfRange`.

## `UInt16.minValue`

```nanyx fragment
def UInt16.minValue: UInt16
```

The smallest `UInt16`, `0`: it has no sign. Arithmetic that goes below it stops the program, and
`int.toUInt16` of a negative number gives `#outOfRange`.

## `` UInt16.`+` ``

```nanyx fragment
def UInt16.`+`: UInt16, UInt16 -> UInt16
```

## `` UInt16.`-` ``

```nanyx fragment
def UInt16.`-`: UInt16, UInt16 -> UInt16
```

## `UInt16.negate`

```nanyx fragment
def UInt16.negate: UInt16 -> UInt16
```

## `` UInt16.`*` ``

```nanyx fragment
def UInt16.`*`: UInt16, UInt16 -> UInt16
```

## `` UInt16.`/` ``

```nanyx fragment
def UInt16.`/`: UInt16, UInt16 -> float
```

## `` UInt16.`//` ``

```nanyx fragment
def UInt16.`//`: UInt16, UInt16 -> UInt16
```

## `` UInt16.`%` ``

```nanyx fragment
def UInt16.`%`: UInt16, UInt16 -> UInt16
```

## `UInt16.fromInt`

```nanyx fragment
def UInt16.fromInt: int -> UInt16
```

## `UInt16.isInteger`

```nanyx fragment
def UInt16.isInteger: bool
```

## `UInt16.compare`

```nanyx fragment
def UInt16.compare: UInt16, UInt16 -> #less | #equal | #greater
```

## `UInt16.hash`

```nanyx fragment
def UInt16.hash: UInt16 -> int
```

## `UInt16.toString`

```nanyx fragment
def UInt16.toString: UInt16 -> string
```

## `UInt32.zero`

```nanyx fragment
def UInt32.zero: UInt32
```

## `UInt32.maxValue`

```nanyx fragment
def UInt32.maxValue: UInt32
```

The largest `UInt32`, `4294967295` (`2 ** 32 - 1`). Arithmetic that goes past it stops the
program, and `int.toUInt32` of a number past it gives `#outOfRange`.

## `UInt32.minValue`

```nanyx fragment
def UInt32.minValue: UInt32
```

The smallest `UInt32`, `0`: it has no sign. Arithmetic that goes below it stops the program, and
`int.toUInt32` of a negative number gives `#outOfRange`.

## `` UInt32.`+` ``

```nanyx fragment
def UInt32.`+`: UInt32, UInt32 -> UInt32
```

## `` UInt32.`-` ``

```nanyx fragment
def UInt32.`-`: UInt32, UInt32 -> UInt32
```

## `UInt32.negate`

```nanyx fragment
def UInt32.negate: UInt32 -> UInt32
```

## `` UInt32.`*` ``

```nanyx fragment
def UInt32.`*`: UInt32, UInt32 -> UInt32
```

## `` UInt32.`/` ``

```nanyx fragment
def UInt32.`/`: UInt32, UInt32 -> float
```

## `` UInt32.`//` ``

```nanyx fragment
def UInt32.`//`: UInt32, UInt32 -> UInt32
```

## `` UInt32.`%` ``

```nanyx fragment
def UInt32.`%`: UInt32, UInt32 -> UInt32
```

## `UInt32.fromInt`

```nanyx fragment
def UInt32.fromInt: int -> UInt32
```

## `UInt32.isInteger`

```nanyx fragment
def UInt32.isInteger: bool
```

## `UInt32.compare`

```nanyx fragment
def UInt32.compare: UInt32, UInt32 -> #less | #equal | #greater
```

## `UInt32.hash`

```nanyx fragment
def UInt32.hash: UInt32 -> int
```

## `UInt32.toString`

```nanyx fragment
def UInt32.toString: UInt32 -> string
```

## `UInt64.zero`

```nanyx fragment
def UInt64.zero: UInt64
```

## `UInt64.maxValue`

```nanyx fragment
def UInt64.maxValue: UInt64
```

The largest `UInt64`, `18446744073709551615` (`2 ** 64 - 1`). Arithmetic that goes past it stops the
program. Every `int` of zero or more is below it.

## `UInt64.minValue`

```nanyx fragment
def UInt64.minValue: UInt64
```

The smallest `UInt64`, `0`: it has no sign. Arithmetic that goes below it stops the program, and
`int.toUInt64` of a negative number gives `#outOfRange`.

## `` UInt64.`+` ``

```nanyx fragment
def UInt64.`+`: UInt64, UInt64 -> UInt64
```

## `` UInt64.`-` ``

```nanyx fragment
def UInt64.`-`: UInt64, UInt64 -> UInt64
```

## `UInt64.negate`

```nanyx fragment
def UInt64.negate: UInt64 -> UInt64
```

## `` UInt64.`*` ``

```nanyx fragment
def UInt64.`*`: UInt64, UInt64 -> UInt64
```

## `` UInt64.`/` ``

```nanyx fragment
def UInt64.`/`: UInt64, UInt64 -> float
```

## `` UInt64.`//` ``

```nanyx fragment
def UInt64.`//`: UInt64, UInt64 -> UInt64
```

## `` UInt64.`%` ``

```nanyx fragment
def UInt64.`%`: UInt64, UInt64 -> UInt64
```

## `UInt64.fromInt`

```nanyx fragment
def UInt64.fromInt: int -> UInt64
```

## `UInt64.isInteger`

```nanyx fragment
def UInt64.isInteger: bool
```

## `UInt64.compare`

```nanyx fragment
def UInt64.compare: UInt64, UInt64 -> #less | #equal | #greater
```

## `UInt64.hash`

```nanyx fragment
def UInt64.hash: UInt64 -> int
```

## `UInt64.toString`

```nanyx fragment
def UInt64.toString: UInt64 -> string
```

## `Float32.zero`

```nanyx fragment
def Float32.zero: Float32
```

## `` Float32.`+` ``

```nanyx fragment
def Float32.`+`: Float32, Float32 -> Float32
```

## `` Float32.`-` ``

```nanyx fragment
def Float32.`-`: Float32, Float32 -> Float32
```

## `Float32.negate`

```nanyx fragment
def Float32.negate: Float32 -> Float32
```

## `` Float32.`*` ``

```nanyx fragment
def Float32.`*`: Float32, Float32 -> Float32
```

## `` Float32.`/` ``

```nanyx fragment
def Float32.`/`: Float32, Float32 -> Float32
```

## `` Float32.`//` ``

```nanyx fragment
def Float32.`//`: Float32, Float32 -> Float32
```

## `` Float32.`%` ``

```nanyx fragment
def Float32.`%`: Float32, Float32 -> Float32
```

## `Float32.fromInt`

```nanyx fragment
def Float32.fromInt: int -> Float32
```

## `Float32.isInteger`

```nanyx fragment
def Float32.isInteger: bool
```

## `Float32.compare`

```nanyx fragment
def Float32.compare: Float32, Float32 -> #less | #equal | #greater
```

## `Float32.hash`

```nanyx fragment
def Float32.hash: Float32 -> int
```

## `Float32.toString`

```nanyx fragment
def Float32.toString: Float32 -> string
```

## `int.wrappingAdd`

```nanyx fragment
def int.wrappingAdd: int, int -> int
```

`x` plus `y`, wrapping around past the largest or smallest `int`: `int.wrappingAdd(9_223_372_036_854_775_807, 1)`
is the smallest `int`. Each integer type has its own, `Int32.wrappingAdd` and the rest.

## `int.wrappingSub`

```nanyx fragment
def int.wrappingSub: int, int -> int
```

`x` minus `y`, wrapping around as [`int.wrappingAdd`](#intwrappingadd) does.

## `int.wrappingMul`

```nanyx fragment
def int.wrappingMul: int, int -> int
```

`x` times `y`, wrapping around as [`int.wrappingAdd`](#intwrappingadd) does.

## `Int8.wrappingAdd`

```nanyx fragment
def Int8.wrappingAdd: Int8, Int8 -> Int8
```

## `Int8.wrappingSub`

```nanyx fragment
def Int8.wrappingSub: Int8, Int8 -> Int8
```

## `Int8.wrappingMul`

```nanyx fragment
def Int8.wrappingMul: Int8, Int8 -> Int8
```

## `Int16.wrappingAdd`

```nanyx fragment
def Int16.wrappingAdd: Int16, Int16 -> Int16
```

## `Int16.wrappingSub`

```nanyx fragment
def Int16.wrappingSub: Int16, Int16 -> Int16
```

## `Int16.wrappingMul`

```nanyx fragment
def Int16.wrappingMul: Int16, Int16 -> Int16
```

## `Int32.wrappingAdd`

```nanyx fragment
def Int32.wrappingAdd: Int32, Int32 -> Int32
```

## `Int32.wrappingSub`

```nanyx fragment
def Int32.wrappingSub: Int32, Int32 -> Int32
```

## `Int32.wrappingMul`

```nanyx fragment
def Int32.wrappingMul: Int32, Int32 -> Int32
```

## `UInt8.wrappingAdd`

```nanyx fragment
def UInt8.wrappingAdd: UInt8, UInt8 -> UInt8
```

## `UInt8.wrappingSub`

```nanyx fragment
def UInt8.wrappingSub: UInt8, UInt8 -> UInt8
```

## `UInt8.wrappingMul`

```nanyx fragment
def UInt8.wrappingMul: UInt8, UInt8 -> UInt8
```

## `UInt16.wrappingAdd`

```nanyx fragment
def UInt16.wrappingAdd: UInt16, UInt16 -> UInt16
```

## `UInt16.wrappingSub`

```nanyx fragment
def UInt16.wrappingSub: UInt16, UInt16 -> UInt16
```

## `UInt16.wrappingMul`

```nanyx fragment
def UInt16.wrappingMul: UInt16, UInt16 -> UInt16
```

## `UInt32.wrappingAdd`

```nanyx fragment
def UInt32.wrappingAdd: UInt32, UInt32 -> UInt32
```

## `UInt32.wrappingSub`

```nanyx fragment
def UInt32.wrappingSub: UInt32, UInt32 -> UInt32
```

## `UInt32.wrappingMul`

```nanyx fragment
def UInt32.wrappingMul: UInt32, UInt32 -> UInt32
```

## `UInt64.wrappingAdd`

```nanyx fragment
def UInt64.wrappingAdd: UInt64, UInt64 -> UInt64
```

## `UInt64.wrappingSub`

```nanyx fragment
def UInt64.wrappingSub: UInt64, UInt64 -> UInt64
```

## `UInt64.wrappingMul`

```nanyx fragment
def UInt64.wrappingMul: UInt64, UInt64 -> UInt64
```

## `UInt32.bitAnd`

```nanyx fragment
def UInt32.bitAnd: UInt32, UInt32 -> UInt32
```

The bits set in both `x` and `y`: `UInt32.bitAnd(12, 10)` is 8.

## `UInt32.bitOr`

```nanyx fragment
def UInt32.bitOr: UInt32, UInt32 -> UInt32
```

The bits set in `x`, in `y` or in both: `UInt32.bitOr(12, 10)` is 14.

## `UInt32.bitXor`

```nanyx fragment
def UInt32.bitXor: UInt32, UInt32 -> UInt32
```

The bits set in one of `x` and `y` but not both: `UInt32.bitXor(12, 10)` is 6.

## `UInt32.bitNot`

```nanyx fragment
def UInt32.bitNot: UInt32 -> UInt32
```

`n` with each of its 32 bits flipped: `UInt32.bitNot(0)` is `UInt32.maxValue`.

## `UInt32.shiftLeft`

```nanyx fragment
def UInt32.shiftLeft: UInt32, int -> UInt32
```

`x` with its bits moved `count` places towards the high end, zeros coming in at the low end and the
bits that fall off lost: `UInt32.shiftLeft(1, 4)` is 16. Only the low five bits of `count` are read, so a
count is taken modulo 32.

## `UInt32.shiftRight`

```nanyx fragment
def UInt32.shiftRight: UInt32, int -> UInt32
```

`x` with its bits moved `count` places towards the low end, zeros coming in at the high end:
`UInt32.shiftRight(16, 2)` is 4. Only the low five bits of `count` are read, so a count is taken modulo 32.

## `UInt32.rotateLeft`

```nanyx fragment
def UInt32.rotateLeft: UInt32, int -> UInt32
```

`x` with its bits turned `count` places towards the high end, those that fall off coming in at the
low end: `UInt32.rotateLeft(2147483648, 1)` is 1. A count is taken modulo 32.

## `UInt32.rotateRight`

```nanyx fragment
def UInt32.rotateRight: UInt32, int -> UInt32
```

`x` with its bits turned `count` places towards the low end, those that fall off coming in at the
high end: `UInt32.rotateRight(1, 1)` is 2147483648. A count is taken modulo 32.

## `UInt64.bitAnd`

```nanyx fragment
def UInt64.bitAnd: UInt64, UInt64 -> UInt64
```

The bits set in both `x` and `y`: `UInt64.bitAnd(12, 10)` is 8.

## `UInt64.bitOr`

```nanyx fragment
def UInt64.bitOr: UInt64, UInt64 -> UInt64
```

The bits set in `x`, in `y` or in both: `UInt64.bitOr(12, 10)` is 14.

## `UInt64.bitXor`

```nanyx fragment
def UInt64.bitXor: UInt64, UInt64 -> UInt64
```

The bits set in one of `x` and `y` but not both: `UInt64.bitXor(12, 10)` is 6.

## `UInt64.bitNot`

```nanyx fragment
def UInt64.bitNot: UInt64 -> UInt64
```

`n` with each of its 64 bits flipped: `UInt64.bitNot(0)` is `UInt64.maxValue`.

## `UInt64.shiftLeft`

```nanyx fragment
def UInt64.shiftLeft: UInt64, int -> UInt64
```

`x` with its bits moved `count` places towards the high end, zeros coming in at the low end and the
bits that fall off lost: `UInt64.shiftLeft(1, 4)` is 16. Only the low six bits of `count` are read, so a
count is taken modulo 64.

## `UInt64.shiftRight`

```nanyx fragment
def UInt64.shiftRight: UInt64, int -> UInt64
```

`x` with its bits moved `count` places towards the low end, zeros coming in at the high end:
`UInt64.shiftRight(16, 2)` is 4. Only the low six bits of `count` are read, so a count is taken modulo 64.

## `UInt64.rotateLeft`

```nanyx fragment
def UInt64.rotateLeft: UInt64, int -> UInt64
```

`x` with its bits turned `count` places towards the high end, those that fall off coming in at the
low end: `UInt64.rotateLeft(9223372036854775808, 1)` is 1. A count is taken modulo 64.

## `UInt64.rotateRight`

```nanyx fragment
def UInt64.rotateRight: UInt64, int -> UInt64
```

`x` with its bits turned `count` places towards the low end, those that fall off coming in at the
high end: `UInt64.rotateRight(1, 1)` is 9223372036854775808. A count is taken modulo 64.

<!-- End of the generated reference. -->
