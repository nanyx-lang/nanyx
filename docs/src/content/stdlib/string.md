---
title: string
description: Functions on strings
order: 10
---

Its functions are attached to `string`, so they need no import (see [Extending a type](../language-guide/attached-definitions#extending-a-type)); `import nanyx/string as t` reaches them as `t.string.trim`. `string.length` is also a built-in property of strings and lists, so `s.length` is the string's length, as `string.length(s)` is. `string.toString`, which gives back the string itself, is in the prelude rather than in this module, with the `toString` of the other built-in types: see [Converting to text](prelude-contexts#converting-to-text).

```nanyx
import nanyx/text

println("a,b,c" \split(on = ","))
println("7" \padStart(width = 3, fill = "0"))
println(["Hello", "World"] \string.join(", "))
println("héllo" \chars)
-- [a, b, c]
-- 007
-- Hello, World
-- [h, é, l, l, o]
```

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Functions on strings.

Each is attached to `string`, so it is in scope wherever strings are, without an import, and is called as `string.trim(s)`, or as
`s \trim` when `s` is known to be a string. A dot on a value never reaches an attached definition:
`s.trim` is an error.

Strings are UTF-8. Most of these functions work byte by byte: `length` counts bytes (not
characters or grapheme clusters), indices and widths are byte offsets, `uppercase` and `lowercase`
only change ASCII letters, and the trimming and `words` functions only treat ASCII whitespace as
whitespace. Multi-byte characters pass through unchanged. `padStart` and `padEnd` pad to a width in
characters, so that padded text lines up in columns. `chars`, `reverse` and
`codePoints` work by character, where a character is one Unicode scalar value, a `char`: they read
each UTF-8 sequence's lead byte, so they never cut a character in half. `fromChars` and
`fromCodePoint` turn characters back into a string. `toUtf8` gives a string's bytes as an array, and `fromUtf8` turns bytes
back into a string, checking that they are well-formed UTF-8.

Every function here is stack-safe: each one that walks a string calls itself only in tail
position, so it works on a string of any length.

## `string.length`

```nanyx fragment
def string.length: string -> int
```

The number of bytes in `s`.

## `string.substring`

```nanyx fragment
def string.substring: (string, start: int, length: int) -> string
```

The `length` bytes of `s` starting at byte `start`. Out-of-range values are clamped, so the result
is never longer than what `s` actually holds.

## `string.take`

```nanyx fragment
def string.take: string, int -> string
```

The first `n` bytes of `s`, or all of `s` when it is shorter. A negative `n` takes none. Bytes are
counted as `substring` and `indexOf` count them, so `s \take(i)` cuts at an index `indexOf` gave.

## `string.skip`

```nanyx fragment
def string.skip: string, int -> string
```

All but the first `n` bytes of `s`, or `""` when it is shorter. A negative `n` skips none.

## `string.startsWith`

```nanyx fragment
def string.startsWith: string, string -> bool
```

Whether `s` begins with `prefix`.

## `string.endsWith`

```nanyx fragment
def string.endsWith: string, string -> bool
```

Whether `s` ends with `suffix`.

## `string.indexOf`

```nanyx fragment
def string.indexOf: string, string -> #some(int) | #notFound
```

The byte index of the first occurrence of `needle` in `s`. An empty `needle` is found at 0.

## `string.lastIndexOf`

```nanyx fragment
def string.lastIndexOf: string, string -> #some(int) | #notFound
```

The byte index of the last occurrence of `needle` in `s`. An empty `needle` is found at the end.

## `string.contains`

```nanyx fragment
def string.contains: string, string -> bool
```

Whether `needle` occurs anywhere in `s`.

## `string.count`

```nanyx fragment
def string.count: string, string -> int
```

The number of non-overlapping occurrences of `needle` in `s`. An empty `needle` is counted 0 times.

## `string.removePrefix`

```nanyx fragment
def string.removePrefix: string, string -> string
```

`s` without `prefix`, or `s` unchanged when it doesn't start with `prefix`.

## `string.removeSuffix`

```nanyx fragment
def string.removeSuffix: string, string -> string
```

`s` without `suffix`, or `s` unchanged when it doesn't end with `suffix`.

## `string.uppercase`

```nanyx fragment
def string.uppercase: string -> string
```

`s` with every ASCII letter upper-cased, made in one allocation.

## `string.lowercase`

```nanyx fragment
def string.lowercase: string -> string
```

`s` with every ASCII letter lower-cased, made in one allocation.

## `string.trim`

```nanyx fragment
def string.trim: string -> string
```

`s` without leading and trailing whitespace.

## `string.trimStart`

```nanyx fragment
def string.trimStart: string -> string
```

`s` without leading whitespace.

## `string.trimEnd`

```nanyx fragment
def string.trimEnd: string -> string
```

`s` without trailing whitespace.

## `string.isEmpty`

```nanyx fragment
def string.isEmpty: string -> bool
```

Whether `s` has no bytes at all.

## `string.isBlank`

```nanyx fragment
def string.isBlank: string -> bool
```

Whether `s` is empty or only whitespace.

## `string.repeat`

```nanyx fragment
def string.repeat: string, int -> string
```

`s` repeated `times` times (the empty string when `times` is zero or negative). Stack-safe: it works
for any `times`.

## `string.padStart`

```nanyx fragment
def string.padStart: (string, width: int, fill: string) -> string
```

`s` with `fill` repeated in front of it until it is `width` characters long, where a character
is one Unicode scalar value, as [`string.chars`](#stringchars) counts them, so that padded strings line up in
columns. Longer strings are unchanged. The last repeat of `fill` is cut short where a whole one
would go past `width`.

```nanyx test
assert("7" \padStart(width = 3, fill = "0") == "007")
assert("£5" \padStart(width = 4, fill = " ") == "  £5")
assert("5" \padStart(width = 4, fill = "£") == "£££5")
assert("5" \padStart(width = 4, fill = "é-") == "é-é5")
```

## `string.padEnd`

```nanyx fragment
def string.padEnd: (string, width: int, fill: string) -> string
```

`s` with `fill` repeated after it until it is `width` characters long, counted as
[`string.padStart`](#stringpadstart) counts them. Longer strings are unchanged. The last repeat of `fill` is cut
short where a whole one would go past `width`.

```nanyx test
assert("ab" \padEnd(width = 5, fill = "xy") == "abxyx")
assert("£5" \padEnd(width = 4, fill = ".") == "£5..")
assert("5" \padEnd(width = 4, fill = "£") == "5£££")
```

## `string.split`

```nanyx fragment
def string.split: (string, on: string) -> list(string)
```

The pieces of `s` between occurrences of `on`, empty ones included, so that joining them with
`on` gives `s` back: `"a b c " \split(on = " ")` is `["a", "b", "c", ""]`. For the words of a
text, without the empty pieces that spaces at its ends or two spaces in a row give, use
[`string.words`](#stringwords). An empty `on` yields `[s]`. Stack-safe: it works however many pieces there are.

## `string.splitOnce`

```nanyx fragment
def string.splitOnce: (string, on: string) -> #some(string, string) | #notFound
```

The part of `s` before the first `on`, and the part after it, or `#notFound` when `s` does not
contain `on`. An empty `on` is found at the start, so it gives `("", s)`.

## `string.join`

```nanyx fragment
def string.join: [Iterable(c, elem = string, effect = [a]), a] c, string -> string
```

The `pieces` concatenated with `separator` between each pair, from any collection of strings: a
list, an array, a set or anything else `Iterable`. Each piece is copied once, so it takes time
in proportion to the length of the result.

## `string.concat`

```nanyx fragment
def string.concat: [Iterable(c, elem = string, effect = [a]), a] c -> string
```

The `pieces` concatenated end to end, from any collection of strings.

## `string.build`

```nanyx fragment
def string.build: [c] ([c, Emit(string)] () -> ()) -> string
```

The string of the pieces `block` emits, through `Emit`, in the order it emits them:
`string.build { for rows | row -> emit(row.name); emit(",") }`. `block` runs once, now, under a
handler that copies each piece into one buffer, of 64 bytes at first, and into one twice its size
when it is full, and then into a string of the length written. So it takes time in proportion to
the length of the result, and allocates a number of blocks that grows with the log of that length,
where joining the pieces one at a time with `++` copies the string so far for each of them.

## `string.replace`

```nanyx fragment
def string.replace: (string, pattern: string, replacement: string) -> string
```

`s` with every occurrence of `pattern` replaced by `replacement`. An empty `pattern` leaves `s` unchanged.

## `string.lines`

```nanyx fragment
def string.lines: string -> list(string)
```

The lines of `s`, split on line feeds, with any carriage return before a line feed dropped. A final
line break doesn't start another line, so "a\nb\n" has two lines and "" has none. Stack-safe: it
works however many lines there are.

## `string.words`

```nanyx fragment
def string.words: string -> list(string)
```

The runs of non-whitespace in `s`, in order. Stack-safe: it works however many words there are.

## `string.chars`

```nanyx fragment
def string.chars: string -> list(char)
```

Each character of `s`, in order. A character is one Unicode scalar value, a `char`, so "héllo"
has five though it is six bytes long. Stack-safe: it works on a string of any length.

## `string.fromChars`

```nanyx fragment
def string.fromChars: list(char) -> string
```

The string of `chars`, in order: `string.fromChars(["h", "é"])` is `"hé"`.

## `string.reverse`

```nanyx fragment
def string.reverse: string -> string
```

`s` with its characters (code points, not bytes) in reverse order, so it never cuts a character in
half. Stack-safe: it works on a string of any length.

## `string.codePoints`

```nanyx fragment
def string.codePoints: string -> list(int)
```

The Unicode code point of each character of `s`, in order: `"aé€" \codePoints` is
`[97, 233, 8364]`. It has one number for each of [`string.chars`](#stringchars), which gives the chars
themselves, each of whose code point [`char.toInt`](prelude-chars#chartoint) gives: prefer those. Stack-safe: it works on a
string of any length.

## `string.fromCodePoint`

```nanyx fragment
def string.fromCodePoint: int -> #some(string) | #invalidCodePoint
```

The character whose Unicode code point is `codePoint`, as a string: `string.fromCodePoint(233)` is
`#some("é")`. A negative number, a surrogate (55296 to 57343, `0xD800` to `0xDFFF`) or a number past
the last code point (1114111, `0x10FFFF`) gives `#invalidCodePoint`. [`char.fromInt`](prelude-chars#charfromint) gives the
char itself, which [`char.toString`](prelude-chars#chartostring) makes a string: prefer those.

## `string.toUtf8`

```nanyx fragment
def string.toUtf8: string -> array(UInt8)
```

The bytes of `s`, its UTF-8 encoding, in order: `"aé" \toUtf8` is `[97, 195, 169]`. Stack-safe:
it works on a string of any length.

## `string.fromUtf8`

```nanyx fragment
def string.fromUtf8: array(UInt8) -> #some(string) | #invalidUtf8
```

The string whose UTF-8 encoding is `bytes`: `string.fromUtf8([97, 195, 169])` is `#some("aé")`.
Bytes that aren't well-formed UTF-8 give `#invalidUtf8`: a continuation byte with no lead byte, a
sequence cut short, an overlong encoding, a surrogate (`0xD800` to `0xDFFF`) or a code point past
`0x10FFFF`. Stack-safe: it works on any number of bytes.

## `StringSlice`

```nanyx fragment
type StringSlice = private (text: string, start: int, length: int)
```

A view of a run of a string's bytes, which shares the string instead of copying it: the string,
the byte the run starts at and how many bytes it is. [`string.slice`](#stringslice-1) makes one, and a slice of a
slice is one too, each without copying, so a parser or a lexer can walk a text and look at its
tokens without making a substring of each. [`StringSlice.toString`](#stringslicetostring) copies the run into a string
of its own, which lets go of the larger one. Bytes are counted as [`string.substring`](#stringsubstring) counts them.

## `string.slice`

```nanyx fragment
def string.slice: string, Interval(int) -> StringSlice
```

The bytes of `s` at the indices `indices` takes, as a slice that shares `s`: `s \slice(4..<9)`
is the bytes from 4 up to but not including 9, and `s \slice(4..)` the rest from 4. The indices
are moved into `0` to the length of `s`, and the slice is empty when the end is before the start.

## `StringSlice.length`

```nanyx fragment
def StringSlice.length: StringSlice -> int
```

The number of bytes `s` views.

## `StringSlice.isEmpty`

```nanyx fragment
def StringSlice.isEmpty: StringSlice -> bool
```

Whether `s` views no bytes.

## `StringSlice.byteAt`

```nanyx fragment
def StringSlice.byteAt: StringSlice, int -> #some(int) | #none
```

The byte of `s` at `index`, counting from 0 at the start of `s`, or `#none` when `index` is
negative or past its end.

## `StringSlice.slice`

```nanyx fragment
def StringSlice.slice: StringSlice, Interval(int) -> StringSlice
```

The bytes of `s` at the indices `indices` takes, counting from the start of `s`, sharing the
same string. The indices clamp into `s`, as [`string.slice`](#stringslice-1)'s do.

## `StringSlice.startsWith`

```nanyx fragment
def StringSlice.startsWith: StringSlice, string -> bool
```

Whether the bytes `s` views begin with `prefix`, compared without copying them.

## `StringSlice.indexOf`

```nanyx fragment
def StringSlice.indexOf: StringSlice, string -> #some(int) | #notFound
```

The byte index, counting from 0 at the start of `s`, of the first occurrence of `needle` in the
bytes `s` views, found without copying them. An empty `needle` is found at 0.

## `StringSlice.toString`

```nanyx fragment
def StringSlice.toString: StringSlice -> string
```

A copy of the bytes `s` views, as a string of its own, which doesn't keep the string `s` views
alive.

<!-- End of the generated reference. -->
