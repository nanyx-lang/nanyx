---
title: "string: graphemes"
description: Grapheme, what a reader takes for one character, and a string's graphemes
order: 10.1
---

A grapheme is what a reader takes for one character: "é", whether it is written as one code point or as an `e` and a
combining accent, "👍🏽", an emoji and a skin tone, or "🇬🇧", two regional indicators. A [`char`](prelude-chars) is one code
point, so `"👍🏽" \chars` is two chars but `"👍🏽" \graphemes` is one `Grapheme`. These are part of
[`nanyx/string`](string), and work by the rules of Unicode's [UAX #29](https://www.unicode.org/reports/tr29/), extended
grapheme clusters, at Unicode 18.0.0. How the segmenter and its tables are built is on
[The standard library's implementation](../deep-dives/standard-library-implementation#unicode-data).

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `Grapheme`

```nanyx fragment
type Grapheme = private string
```

One grapheme: what a reader takes for one character, as UAX #29's extended grapheme clusters
have it. "é" is one, whether it is written as one code point or as an `e` and a combining accent,
and so is "👍🏽", an emoji and a skin tone, or "🇬🇧", two regional indicators.

A grapheme holds its UTF-8 bytes as a string does: [`Grapheme.toString`](#graphemetostring) gives that string back
without copying it, and two graphemes compare, hash and order as their strings do, which
allocates nothing. Make one with [`string.graphemes`](#stringgraphemes) or [`Grapheme.fromString`](#graphemefromstring).

```nanyx test
import nanyx/string

def letters = "e\u{301}🇬🇧" \graphemes

assert(letters.length == 2)
assert(letters \list.map { g -> g \Grapheme.toString } == ["e\u{301}", "🇬🇧"])

match Grapheme.fromString("🇬🇧")
  | #some(flag) -> assert(letters \list.contains(flag))
  | #notOneGrapheme -> assert(false)
```

## `Grapheme.fromString`

```nanyx fragment
def Grapheme.fromString: string -> #some(Grapheme) | #notOneGrapheme
```

The grapheme `s` is, when `s` is exactly one: `#some(g)`. An empty string, or one of more than
one grapheme, is `#notOneGrapheme`.

```nanyx test
import nanyx/string

assert(Grapheme.fromString("e\u{301}") \isSome)
assert(Grapheme.fromString("ab") == #notOneGrapheme)
assert(Grapheme.fromString("") == #notOneGrapheme)
```

## `Grapheme.toString`

```nanyx fragment
def Grapheme.toString: Grapheme -> string
```

The string of `g`'s bytes, which it holds, so nothing is copied.

## `` Grapheme.`==` ``

```nanyx fragment
def Grapheme.`==`: Grapheme, Grapheme -> bool
```

Whether `g` and `h` are the same grapheme: the same bytes. "é" written as one code point and "é"
written as an `e` and a combining accent are two graphemes, as they are two strings: compare
normalised text where that matters.

## `Grapheme.hash`

```nanyx fragment
def Grapheme.hash: Grapheme -> int
```

The hash of `g`'s bytes, which agrees with [`Grapheme.==`](#grapheme-1).

## `Grapheme.compare`

```nanyx fragment
def Grapheme.compare: Grapheme, Grapheme -> #less | #equal | #greater
```

`g` and `h` in the order of their strings, by code point.

## `Grapheme.chars`

```nanyx fragment
def Grapheme.chars: Grapheme -> list(char)
```

The characters of `g`, the Unicode scalar values it is made of: one for "é" written as one code
point, two for "👍🏽".

```nanyx test
import nanyx/string

assert("👍🏽" \graphemes \list.map { g -> g \Grapheme.chars } \list.map { cs -> cs.length } == [2])
```

## `string.graphemes`

```nanyx fragment
def string.graphemes: string -> list(Grapheme)
```

Each grapheme of `s`, in order: what a reader takes for each of its characters (see
[`Grapheme`](#grapheme)). It reads the string once, and is stack-safe: it works on a string of any length.

```nanyx test
assert(
  "e\u{301}👍🏽🇬🇧!" \graphemes \list.map { g -> g \Grapheme.toString } ==
    ["e\u{301}", "👍🏽", "🇬🇧", "!"]
)

assert("e\u{301}👍🏽🇬🇧!" \chars \list.length == 7)
```

<!-- End of the generated reference. -->
