---
title: text
description: Text, an immutable sequence of graphemes, counted and found by number in graphemes
order: 10.2
---

Import it with `import nanyx/text`. A [`Text`](#text) holds a string and counts it in graphemes, what a reader takes for
each character (see [string: graphemes](string-graphemes)), where a `string`'s length and offsets count bytes. Its
length, a grapheme by number and a slice all count graphemes, so code that lays text out, truncates it or moves a cursor
through it can make a `Text` once and work in graphemes from there on. A text finds a grapheme by number in the same
time wherever it is, through an index it builds the first time it needs one, which
[Text and graphemes](../deep-dives/text) describes.

The module also re-exports [`nanyx/string`](string), whose old name `nanyx/text` was, so that code that imports
`nanyx/text` for the functions on strings still builds.

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

`Text`, an immutable sequence of graphemes: what a reader takes for each character. Where a
`string`'s length and offsets count bytes, a text's count graphemes, so code that lays text out,
truncates it or moves a cursor through it can change to graphemes once and stay there.

A text keeps the bytes of the string it was made from as they are, so [`Text.toString`](#texttostring) gives
them back without a copy, and an index of where each of its graphemes starts. The index is built
the first time something asks for a grapheme by number, its length or a slice, and kept: a text
that is only walked, or only shown, never builds it. With it, a grapheme is found in the same
time wherever it is.

This module also re-exports `nanyx/string`, whose old name it was, so that packages that import
`nanyx/text` for the functions on strings still build. That goes once they have moved.

## `Text`

```nanyx fragment
type Text = private (bytes: string, index: Lazy(Index))
```

Text: the bytes of a string, and the index of its graphemes, built when it is first needed.

## `Text.fromString`

```nanyx fragment
def Text.fromString: string -> Text
```

The text of `s`. Nothing is segmented until a grapheme is asked for by number, or the text's
length or a slice of it, or an append to it.

```nanyx test
import nanyx/text

def t = Text.fromString("e\u{301}👍🏽!")

assert(t \Text.length == 3)
assert(t \Text.toString == "e\u{301}👍🏽!")
```

## `Text.indexedNow`

```nanyx fragment
def Text.indexedNow: string -> Text
```

The text of `s`, with its index built now: for a text that will be looked up by number straight
away, where a lazy index would build a function only to call it at once.

## `Text.toString`

```nanyx fragment
def Text.toString: Text -> string
```

The bytes `t` was made from, as a string, without a copy.

## `Text.length`

```nanyx fragment
def Text.length: Text -> int
```

How many graphemes `t` has: what a reader would count as its characters.

```nanyx test
import nanyx/text

assert(Text.fromString("🇬🇧🇫🇷") \Text.length == 2)
assert(Text.fromString("") \Text.length == 0)
```

## `Text.isEmpty`

```nanyx fragment
def Text.isEmpty: Text -> bool
```

Whether `t` has no graphemes.

## `Text.at`

```nanyx fragment
def Text.at: Text, int -> #some(Grapheme) | #notFound
```

Grapheme `i` of `t`, counting from 0, or `#notFound` when `t` has none at `i`. It takes the same
time wherever the grapheme is.

```nanyx test
import nanyx/text

def t = Text.fromString("a👍🏽b")

match t \Text.at(1)
  | #some(g) -> assert(g \Grapheme.toString == "👍🏽")
  | #notFound -> assert(false)

assert(t \Text.at(3) == #notFound)
```

## `Text.graphemes`

```nanyx fragment
def Text.graphemes: Text -> list(Grapheme)
```

Each grapheme of `t`, in order. It segments `t` as it goes, so it builds no index.

## `Text.slice`

```nanyx fragment
def Text.slice: Text, int, int -> Text
```

The graphemes of `t` from `from` up to, not including, `until`, each held to `0` and `t`'s length.
The slice's index is worked out from `t`'s, which this builds, without segmenting anything again;
where the slice starts on a chunk of `t`'s, it shares `t`'s chunks.

```nanyx test
import nanyx/text

def t = Text.fromString("a👍🏽é🇬🇧z")

assert(Text.slice(t, 1, 4) \Text.toString == "👍🏽é🇬🇧")
assert(Text.slice(t, 1, 4) \Text.length == 3)
assert(Text.slice(t, -5, 2) \Text.toString == "a👍🏽")
```

## `Text.append`

```nanyx fragment
def Text.append: Text, Text -> Text
```

`a` and then `b`. Graphemes can join where they meet: "e" and then a combining accent is one
grapheme, "é", and so are two regional indicators, so the text can have fewer graphemes than the
two. Only the seam is segmented again: from the start of `a`'s last grapheme to the first grapheme
of `b`'s that the walk ends at too. `a`'s whole chunks before it are shared.

```nanyx test
import nanyx/text

def joined = Text.append(Text.fromString("cafe"), Text.fromString("\u{301}!"))

assert(joined \Text.toString == "cafe\u{301}!")
assert(joined \Text.length == 5)
```

## `` Text.`==` ``

```nanyx fragment
def Text.`==`: Text, Text -> bool
```

Whether `t` and `u` are the same text: the same bytes.

## `Text.hash`

```nanyx fragment
def Text.hash: Text -> int
```

The hash of `t`'s bytes, which agrees with [`Text.==`](#text-1).

## `Text.compare`

```nanyx fragment
def Text.compare: Text, Text -> #less | #equal | #greater
```

`t` and `u` in the order of their strings, by code point.

<!-- End of the generated reference. -->
