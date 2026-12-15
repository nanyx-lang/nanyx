---
title: "prelude: scan"
description: Reading a value back from text by the format spec that writes it
order: 5.95
---

`Scan` is [`Format`](prelude-format) the other way: `tryScan(text, spec)` gives the value `text` is by `spec`, as the
type's `tryFormat` writes it, or `#badScan` with where the text stops matching. A spec reads only what it writes. A hole
with a spec in a [string pattern](../language-guide/string-patterns), `"{n:05d}"`, reads its text this way. It is in the
[prelude](prelude), so no import is needed.

```nanyx
println(int.tryScan("00042", "05d"))
println(int.tryScan("7", "05d"))
println(float.tryScan("1,234.5", ",.1f"))
println(string.tryScan("ab   ", "<5"))

-- #some(42)
-- #badScan((at = 0, expected = a value of `int` written by `05d`, text = 7))
-- #some(1234.5)
-- #some(ab)
```

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `BadScan`

```nanyx fragment
type BadScan = (text: string, at: int, expected: string)
```

Why `text` doesn't read: the byte of it at which it stops matching, counting from 0, and what
could be there.

## `Scan`

```nanyx fragment
context Scan(a) = (
  tryScan: string, string -> #some(a) | #badScan(BadScan)
)
```

How a value of type `a` is read back from text by a format spec, as `Format` writes it:
`int.tryScan("00042", "05d")` is `#some(42)`, and `float.tryScan("3.14", ".2f")` is
`#some(3.14)`. Its one member gives `#badScan` for text the spec doesn't write.

A spec reads only what it writes: `"7"` doesn't read by `05d`, which writes `"00007"`, and
`"1234"` doesn't read by `,d`, which writes `"1,234"`. What a spec doesn't say isn't checked:
`f`, `e` and `%` with no precision read any number of digits after the point, so `"5"`, `"5.5"`
and `"5.000"` all read by `f`, and `"5.00"` only by `.2f`. What a spec writes may lose something, so
what it reads is the value it writes as the text: `"3.14"` reads by `.2f` as `3.14`, which may
not be the float that was written.

The prelude has an instance for `int`, `float`, the sized numbers, `string`, `char` and `bool`.
A hole with a spec in a string pattern, `"{n:05d}"`, reads its text through it.

## `int.tryScan`

```nanyx fragment
def int.tryScan: string, string -> #some(int) | #badScan(BadScan)
```

`text` read as the integer `spec` writes it as: `int.tryScan("00042", "05d")` is `#some(42)`,
`int.tryScan("0xff", "#x")` is `#some(255)`, and `int.tryScan("1,234", ",")` is `#some(1234)`.
Text `spec` doesn't write that way is `#badScan` (see [`Scan`](#scan)).

## `Int8.tryScan`

```nanyx fragment
def Int8.tryScan: string, string -> #some(Int8) | #badScan(BadScan)
```

`text` read as the `Int8` `spec` writes it as, as an `int` is (see [`int.tryScan`](#inttryscan)).

## `Int16.tryScan`

```nanyx fragment
def Int16.tryScan: string, string -> #some(Int16) | #badScan(BadScan)
```

`text` read as the `Int16` `spec` writes it as, as an `int` is (see [`int.tryScan`](#inttryscan)).

## `Int32.tryScan`

```nanyx fragment
def Int32.tryScan: string, string -> #some(Int32) | #badScan(BadScan)
```

`text` read as the `Int32` `spec` writes it as, as an `int` is (see [`int.tryScan`](#inttryscan)).

## `UInt8.tryScan`

```nanyx fragment
def UInt8.tryScan: string, string -> #some(UInt8) | #badScan(BadScan)
```

`text` read as the `UInt8` `spec` writes it as, as an `int` is (see [`int.tryScan`](#inttryscan)).

## `UInt16.tryScan`

```nanyx fragment
def UInt16.tryScan: string, string -> #some(UInt16) | #badScan(BadScan)
```

`text` read as the `UInt16` `spec` writes it as, as an `int` is (see [`int.tryScan`](#inttryscan)).

## `UInt32.tryScan`

```nanyx fragment
def UInt32.tryScan: string, string -> #some(UInt32) | #badScan(BadScan)
```

`text` read as the `UInt32` `spec` writes it as, as an `int` is (see [`int.tryScan`](#inttryscan)).

## `UInt64.tryScan`

```nanyx fragment
def UInt64.tryScan: string, string -> #some(UInt64) | #badScan(BadScan)
```

`text` read as the `UInt64` `spec` writes it as, as an `int` is (see [`int.tryScan`](#inttryscan)), up to the
largest `int`.

## `float.tryScan`

```nanyx fragment
def float.tryScan: string, string -> #some(float) | #badScan(BadScan)
```

`text` read as the float `spec` writes it as: `float.tryScan("3.14", ".2f")` is `#some(3.14)`,
`float.tryScan("25%", ".0%")` is `#some(0.25)`, and `float.tryScan("1.235e+04", ".3e")` is
`#some(12350.0)`. What it reads is the float `spec` writes as `text`, which may not be the one that
was written, since a precision rounds. Text `spec` doesn't write that way is `#badScan` (see
[`Scan`](#scan)).

## `Float32.tryScan`

```nanyx fragment
def Float32.tryScan: string, string -> #some(Float32) | #badScan(BadScan)
```

`text` read as the `Float32` `spec` writes it as, as a `float` is (see [`float.tryScan`](#floattryscan)).

## `string.tryScan`

```nanyx fragment
def string.tryScan: string, string -> #some(string) | #badScan(BadScan)
```

`text` read as the string `spec` writes it as: `string.tryScan("ab   ", "<5")` is
`#some("ab")`, and `string.tryScan("**ab**", "*^6")` is `#some("ab")`. Spaces at a string's own
ends read as padding, so `" ab"` written by `<5` reads back as `"ab"`.

## `char.tryScan`

```nanyx fragment
def char.tryScan: string, string -> #some(char) | #badScan(BadScan)
```

`text` read as the char `spec` writes it as, as a string of it is (see [`string.tryScan`](#stringtryscan)).

## `bool.tryScan`

```nanyx fragment
def bool.tryScan: string, string -> #some(bool) | #badScan(BadScan)
```

`text` read as the bool `spec` writes it as, `"true"` or `"false"` as a string is (see
[`string.tryScan`](#stringtryscan)): `bool.tryScan("  true", ">6")` is `#some(true)`.

## `ScanHole`

```nanyx fragment
type ScanHole = (text: string, at: int)
```

The text a hole of a string pattern, or of a `scan`'s template, ran over, and the byte of the
whole text it starts at.

<!-- End of the generated reference. -->
