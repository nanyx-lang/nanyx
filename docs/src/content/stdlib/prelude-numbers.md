---
title: "prelude: numbers"
description: Arithmetic on int and float, powers, bitwise functions on ints, and reading numbers from text
order: 4
---

The number contexts, `Add(a)` and `Num(a)`, the arithmetic attached to `int` and `float` that the operators read through them, powers, bitwise functions on ints, and reading numbers from text. They are in the [prelude](prelude), so no import is needed. [`nanyx/math`](math) has more functions on numbers.

# Converting between numbers

Arithmetic doesn't mix `int` and `float`: `n * 1.5` is a type error when `n` is an `int`. [`int.toFloat`](#inttofloat) turns an `int` into a `float`, and never fails:

```nanyx fragment
def n = 3
def x = int.toFloat(n) * 1.5     -- 4.5
def half = (7 \toFloat) / 2.0    -- 3.5
```

To turn a `float` back into an `int`, choose how to drop the fraction with `floor`, `ceil`, `round` or `truncate` from [`nanyx/math`](math), or with [`float.toInt`](prelude-conversions#floattoint). Conversions to and from the sized number types are on the [conversions](prelude-conversions) page.

# Bits

Nanyx has no operators for bits, so they are functions attached to `int`: [`int.bitAnd`](#intbitand), [`int.bitOr`](#intbitor), [`int.bitXor`](#intbitxor) and [`int.bitNot`](#intbitnot), and the shifts [`int.shiftLeft`](#intshiftleft), [`int.shiftRight`](#intshiftright), which keeps the sign, and [`int.shiftRightUnsigned`](#intshiftrightunsigned), which fills with zeros:

```nanyx fragment
def flags = int.bitOr(1, 4)                 -- 5
def hasFour = int.bitAnd(flags, 4) != 0     -- true
def kilo = 1 \int.shiftLeft(10)             -- 1024
```

`UInt32` and `UInt64` have the same functions, but for `shiftRight`, which fills with zeros since they have no sign, and also [`UInt32.rotateLeft`](prelude-sized-numbers#uint32rotateleft) and [`UInt32.rotateRight`](prelude-sized-numbers#uint32rotateright), which hashes and ciphers are made of.

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `int.fromString`

```nanyx fragment
def int.fromString: string -> #some(int) | #invalidInt
```

The integer `s` writes in decimal, with an optional leading `-` or `+`, or `#invalidInt` for
anything else (an empty string, a sign alone, spaces, other characters, or a number past the range
of `int`).

## `int.toFloat`

```nanyx fragment
def int.toFloat: int -> float
```

`n` as a float: `int.toFloat(3)` is 3.0. Every `int` has an exact `float`. To go back, see
`floor`, `ceil`, `round` and `truncate` in `nanyx/math`.

## `Add`

```nanyx fragment
context Add(a) = (
  zero: a
  `+`: a, a -> a
)
```

The values of type `a` that add. `x + y` is read through it, and so is `0` beside a value of
type `a` in a function whose type requires it: `def total: [Add(a)] list(a) -> a`. A type gets
one by attaching the two members, `def Money.zero = ...` and `` def Money.`+` = ... ``.

## `Sub`

```nanyx fragment
context Sub(a) = (
  delta: type
  `-`: a, a -> delta
)
```

The values of type `a` that subtract. `x - y` is read through it, and gives their `delta`, the
type's associated type: the type itself for numbers and measured values, and a `Time` for two
`Instant`s. A type gets one by attaching `` def Money.`-` = ... ``. A function that subtracts
what a subtraction gives requires the two to be one type, as in `[Sub(a, delta = a)]`.

## `Negate`

```nanyx fragment
context Negate(a) = (
  negate: a -> a
)
```

The values of type `a` that have an opposite. `-x` is read through it. A type gets one by
attaching `def Money.negate = ...`.

## `Offset`

```nanyx fragment
context Offset(a) = (
  delta: type
  offset: a, delta -> a
  scale: delta, int -> delta
  stepsWithin: a, delta, a -> int
)
```

The values of type `a` that a difference moves: `offset(x, d)` is `x` moved by `d`, a `delta`,
`scale(d, n)` is `d` taken `n` times, and `stepsWithin(x, d, limit)`, for a `d` that moves
forward, is how many whole steps of `d` from `x` stay at or before `limit`: the largest `n` with
`offset(x, scale(d, n))` at or before it, or -1 when `limit` is before `x`. It is worked out
without moving past `limit`, so it can't overflow where the values in between don't. A number is
moved by a number and an `Instant` by a `Time`, so an interval of either can be counted through in
steps. A type gets one by attaching the three members, `def Day.offset = ...`,
`def Day.scale = ...` and `def Day.stepsWithin = ...`.

## `Num`

```nanyx fragment
context Num(a) = (
  fraction: type
  zero: a
  `+`: a, a -> a
  `-`: a, a -> a
  negate: a -> a
  `*`: a, a -> a
  `/`: a, a -> fraction
  `//`: a, a -> a
  `%`: a, a -> a
  fromInt: int -> a
  isInteger: bool
)
```

The numbers of type `a`: [`Add`](#add)'s, [`Sub`](#sub)'s and [`Negate`](#negate)'s members, and `x * y`, `x / y`,
`x // y` and `x % y`. In a function whose type requires it, any other integer literal beside a
value of type `a` is `fromInt` of it, so `def square: [Num(a)] a -> a = { x -> x * x }` and
`{ x -> x * 2 }` work at `int` and `float`. A function that requires `Num(a)` can call one that
requires `Add(a)`, `Sub(a)` or `Negate(a)`: a `Num` has every member they have.

`x / y` divides with a fraction, and gives a `fraction`, the type's associated type: `float` for
`int`, the sized integers and `float`, and `Float32` for `Float32`, so `7 / 2` is 3.5. `x // y` divides
and rounds down, toward negative infinity, and `x % y` is what is left, with the sign of `y`, so
`x == (x // y) * y + x % y`: `-7 // 2` is -4 and `-7 % 2` is 1. `isInteger` says which `a` is:
`true` for an integer type, so `x ** -1` stops the program on one.

## `int.zero`

```nanyx fragment
def int.zero: int
```

The `int` that adds nothing.

## `int.maxValue`

```nanyx fragment
def int.maxValue: int
```

The largest `int`, `9223372036854775807` (`2 ** 63 - 1`). Arithmetic that goes past it stops the program.

## `int.minValue`

```nanyx fragment
def int.minValue: int
```

The smallest `int`, `-9223372036854775808` (`-(2 ** 63)`). Arithmetic that goes below it stops the program.

## `` int.`+` ``

```nanyx fragment
def int.`+`: int, int -> int
```

`x` plus `y`.

## `` int.`-` ``

```nanyx fragment
def int.`-`: int, int -> int
```

`x` minus `y`.

## `int.negate`

```nanyx fragment
def int.negate: int -> int
```

`n` with its sign changed.

## `int.offset`

```nanyx fragment
def int.offset: int, int -> int
```

`n` moved by `d`: `n + d`. `int`'s [`Offset`](#offset).

## `int.scale`

```nanyx fragment
def int.scale: int, int -> int
```

`d` taken `times` times: `d * times`.

## `int.stepsWithin`

```nanyx fragment
def int.stepsWithin: int, int, int -> int
```

How many whole steps of `d`, above 0, from `x` stay at or before `limit`: `(limit - x) // d`,
or -1 when `limit` is before `x`. It is worked out in two parts when `x` is negative and `limit`
isn't, so that it doesn't overflow however far apart they are, and it is `int.maxValue` when the
steps are more than that. `int`'s [`Offset`](#offset).

## `` int.`*` ``

```nanyx fragment
def int.`*`: int, int -> int
```

`x` times `y`.

## `` int.`/` ``

```nanyx fragment
def int.`/`: int, int -> float
```

`x` divided by `y`, with the fraction: `7 / 2` is 3.5. Both are converted to `float` first, so an
`int` past `2 ** 53` is rounded to the nearest float, and `1 / 0` is infinity.

## `` int.`//` ``

```nanyx fragment
def int.`//`: int, int -> int
```

`x` divided by `y`, rounded down to a whole number: `7 // 2` is 3 and `-7 // 2` is -4. Dividing by
0 stops the program.

## `` int.`%` ``

```nanyx fragment
def int.`%`: int, int -> int
```

What is left of `x` after `x // y`, with the sign of `y`: `7 % 2` is 1 and `-7 % 2` is 1, so that
`x == (x // y) * y + x % y`. It wraps an index into a range: `-1 % 5` is 4. Dividing by 0 stops the
program.

## `int.fromInt`

```nanyx fragment
def int.fromInt: int -> int
```

`n` itself.

## `int.isInteger`

```nanyx fragment
def int.isInteger: bool
```

`true`: an `int` is an integer type.

## `int.bitAnd`

```nanyx fragment
def int.bitAnd: int, int -> int
```

The bits set in both `x` and `y`: `int.bitAnd(12, 10)` is 8.

## `int.bitOr`

```nanyx fragment
def int.bitOr: int, int -> int
```

The bits set in `x`, in `y` or in both: `int.bitOr(12, 10)` is 14.

## `int.bitXor`

```nanyx fragment
def int.bitXor: int, int -> int
```

The bits set in one of `x` and `y` but not both: `int.bitXor(12, 10)` is 6.

## `int.bitNot`

```nanyx fragment
def int.bitNot: int -> int
```

`n` with each of its bits flipped, which is `-n - 1`: `int.bitNot(0)` is -1.

## `int.shiftLeft`

```nanyx fragment
def int.shiftLeft: int, int -> int
```

`x` with its bits moved `count` places towards the high end, zeros coming in at the low end: `1 \int.shiftLeft(4)`
is 16. Only the low six bits of `count` are read, so a count is taken modulo 64.

## `int.shiftRight`

```nanyx fragment
def int.shiftRight: int, int -> int
```

`x` with its bits moved `count` places towards the low end, copies of the sign bit coming in at the high end, so
that the sign is kept: `int.shiftRight(-8, 1)` is -4. Only the low six bits of `count` are read, so a count is
taken modulo 64.

## `int.shiftRightUnsigned`

```nanyx fragment
def int.shiftRightUnsigned: int, int -> int
```

`x` with its bits moved `count` places towards the low end, zeros coming in at the high end, as if `x` had no
sign: `int.shiftRightUnsigned(-1, 60)` is 15. Only the low six bits of `count` are read, so a count is taken
modulo 64.

## `float.zero`

```nanyx fragment
def float.zero: float
```

The `float` that adds nothing.

## `` float.`+` ``

```nanyx fragment
def float.`+`: float, float -> float
```

`x` plus `y`.

## `` float.`-` ``

```nanyx fragment
def float.`-`: float, float -> float
```

`x` minus `y`.

## `float.negate`

```nanyx fragment
def float.negate: float -> float
```

`x` with its sign changed: `float.negate(0.0)` is negative zero.

## `float.offset`

```nanyx fragment
def float.offset: float, float -> float
```

`x` moved by `d`: `x + d`. `float`'s [`Offset`](#offset).

## `float.scale`

```nanyx fragment
def float.scale: float, int -> float
```

`d` taken `times` times: `d * times`, so a step taken ten times is ten steps, with one rounding.

## `float.stepsWithin`

```nanyx fragment
def float.stepsWithin: float, float, float -> int
```

How many whole steps of `d`, above 0, from `x` stay at or before `limit`, the `n`th step at
`x + d * n`, as [`float.offset`](#floatoffset) and [`float.scale`](#floatscale) work it out; -1 when `limit` is before `x`,
and `int.maxValue` when the steps are more than that. `float`'s [`Offset`](#offset).

## `` float.`*` ``

```nanyx fragment
def float.`*`: float, float -> float
```

`x` times `y`.

## `` float.`/` ``

```nanyx fragment
def float.`/`: float, float -> float
```

`x` divided by `y`.

## `` float.`//` ``

```nanyx fragment
def float.`//`: float, float -> float
```

`x` divided by `y`, rounded down to a whole number, as a float: `7.5 // 2.0` is 3.0 and
`-7.5 // 2.0` is -4.0.

## `` float.`%` ``

```nanyx fragment
def float.`%`: float, float -> float
```

What is left of `x` after `x // y`, with the sign of `y`, as Python's `%` is: `7.5 % 2.0` is 1.5
and `-7.5 % 2.0` is 0.5.

## `float.fromInt`

```nanyx fragment
def float.fromInt: int -> float
```

`n` as a float, as [`int.toFloat`](#inttofloat) gives it.

## `float.isInteger`

```nanyx fragment
def float.isInteger: bool
```

`false`: a `float` is not an integer type.

## `pow`

```nanyx fragment
def pow: [Num(a)] a, int -> a
```

`base ** exponent`, as a function that can be passed around.

## `float.pow`

```nanyx fragment
def float.pow: float, float -> float
```

`x` to the power `y`, which need not be a whole number: `float.pow(2.0, 0.5)` is the square root
of 2. A whole `y` is `x ** y`. Any other is `e ** (y * ln(x))`, within a unit in the last place of
the exact power: `y * ln(x)` is worked out with twice a float's precision, so that `e ** ...` is
given the bits a float can't hold. A negative `x` gives NaN.

## `float.fromString`

```nanyx fragment
def float.fromString: string -> #some(float) | #invalidFloat
```

The float `s` writes in decimal, or `#invalidFloat` for anything else (an empty string, a sign
alone, spaces, other characters, `"1.2.3"`). It reads an optional leading `-` or `+`, digits with
an optional `.` among them (`"3"`, `"0.25"`, `".5"` and `"5."` are all read), and an optional
exponent, `e` or `E` then an integer: `"1.0e-7"`. `NaN`, `Infinity` and `-Infinity` are read as
[`float.toString`](prelude-contexts#floattostring) writes them.

The result is the float nearest the decimal, however many digits it has, and of two equally
near, the one whose last bit is 0, as IEEE 754 rounds. So every float `float.toString` writes reads
back as itself, and `float.fromString("0.1")` is the float the literal `0.1` is. A number at least
halfway from the largest float to 2 ** 1024 is infinity, and one at most half the smallest float
above zero is 0. A decimal of at most 19 significant digits is read with a few multiplications of
64-bit whole numbers; one of more digits that is very near halfway between two floats is read with
exact arithmetic on whole numbers of any size, which takes longer.

<!-- End of the generated reference. -->
