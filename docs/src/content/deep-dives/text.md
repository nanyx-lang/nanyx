---
title: "Text and graphemes"
description: "How Text indexes a string's graphemes, how slices and appends reuse the index, and what it costs"
order: 3.2
---

A `string` counts bytes: its `length`, its offsets and its slices are in bytes of UTF-8. A
[`Text`](../stdlib/text) counts graphemes, what a reader takes for each character, so code that lays text out, truncates
it or moves a cursor through it can change to graphemes once and stay there. This page is how `Text` is built on the
grapheme segmenter, whose tables are described under
[Unicode data](./standard-library-implementation#unicode-data). What is still open is on
[Text, and literals of any type](../work-in-progress/text-and-literals) in Work in progress.

# Graphemes

A grapheme is an extended grapheme cluster of Unicode's [UAX #29](https://www.unicode.org/reports/tr29/): "é" written as
an `e` and a combining accent, "👍🏽", an emoji and a skin tone, "🇬🇧", two regional indicators. `nanyx/string` finds them
(`string.graphemes.nyx`):

- `__graphemeFold(s, from, acc, step)` walks a string once from a grapheme's start and calls `step` with the start and
  end of each grapheme. It carries what the rules read from one grapheme to the next, and takes ASCII but CR and LF
  without decoding it, unless a Prepend is before it. `string.graphemes` and `Text`'s index are both built with it.
- `__graphemeEnd(s, start)` gives where the grapheme that starts at `start` ends, starting afresh there. Each grapheme
  boundary is a point where the rules start afresh, so walking from one boundary to the next gives the same graphemes as
  the fold, as `RunGraphemeBreakTests.fs` checks against every case of Unicode's `GraphemeBreakTest.txt`.
- A [`Grapheme`](../stdlib/string-graphemes#grapheme) is `private string`, the string of its bytes. It compares, hashes
  and orders as that string does without allocating, and `Grapheme.toString` gives the string back without a copy. Two
  graphemes that look the same but are written with different code points, "é" as one and as two, are different, as
  their strings are.

# The index

A text is its string and an index of where each of its graphemes starts:

```nanyx fragment
export type Text = private (bytes: string, index: Lazy(Index))
```

The index is in chunks of 64 graphemes, so grapheme `i` is in chunk `i / 64`, and each chunk is stored as whichever of
four kinds takes fewest bytes (`text.nyx`):

| Chunk | When | Holds | Grapheme `k` starts at |
|---|---|---|---|
| `#uniform(start, width)` | every grapheme is `width` bytes | two ints | `start + k × width` |
| `#exceptions(start, width, positions, extra)` | most are `width` bytes | two ints, a byte and a signed 16-bit sum for each other grapheme | `start + k × width`, plus the sum of the last exception before `k`, found by halves |
| `#mixed(start, offsets)` | widths vary | an int and a 16-bit offset for each grapheme | `start + offsets[k]` |
| `#wide(offsets)` | the chunk spans more than 64 KB | an int for each grapheme | `offsets[k]` |

ASCII and CJK make uniform chunks. Latin with a few accents, Cyrillic between its ASCII spaces and text with the odd
emoji make exceptions chunks, whose sums are negative where a grapheme is shorter than the chunk's width. Scripts whose
graphemes vary from one to the next, as Devanagari's do, make mixed chunks, and a chunk of graphemes so long that its
offsets don't fit 16 bits makes a wide one. So `Text.at` takes about the same work wherever the grapheme is: the chunk is
`i / 64`, and within it a multiplication, or a search of at most 64 exceptions by halves, or one read.

The index is a [`Lazy`](../stdlib/prelude-lazy) value. `Text.fromString` builds a function that builds it, and the first
`length`, `at`, `slice` or `append` reads it, which builds it and keeps it. A text that is only walked or shown never
builds one: `Text.graphemes` segments its bytes as it goes, since an index makes a walk no cheaper.
`Text.indexedNow` builds the index at once, with `Lazy.ready`, for a text that will be looked up straight away.

# Slices and appends

A slice is a range of the text's graphemes, so its own graphemes are the same graphemes: `Text.slice` works its index out
from the text's, from where each grapheme starts, without segmenting anything again. Where the slice starts on one of the
text's chunks, it shares those chunks, rebased by the slice's first byte: a chunk's offsets are from its own start, so
only its start changes and the arrays are shared.

An append can join graphemes where the two texts meet: "cafe" and a combining accent make "café", one grapheme fewer
than the two, and a regional indicator at the end of the first pairs with the first of a run in the second, so every
pair after it moves. `Text.append` keeps the first text's whole chunks, and segments only from the start of its last
grapheme, a boundary in the joined text too, since no rule looks further back than the grapheme it is in. It walks on
with `__graphemeEnd` until it ends a grapheme where one of the second text's graphemes starts. Every boundary of the
second text's after that is one of the joined text's, since the rules start afresh at each, so its starts are taken
from the second text's index, shifted. A run of regional indicators makes the seam as long as the run.

A text's `==`, `hash` and `compare` are its string's, so two texts with the same bytes are equal however they were made.

# What it costs

`RunTextTests.fs` counts the work, as Wasm fuel, about one for each instruction, on samples of a few hundred graphemes
each:

| | English | French | Russian | Chinese | Hindi | Chat with emoji |
|---|---|---|---|---|---|---|
| Building the index, a grapheme | 1,790 | 3,478 | 4,048 | 2,399 | 5,161 | 3,627 |
| A grapheme by number, its string made | 1,389 | 1,922 | 1,992 | 1,391 | 1,564 | 1,935 |

Building the index is segmenting (171 to 1,667 fuel a grapheme, see [Unicode data](./standard-library-implementation#unicode-data))
and building each chunk from a list of the starts. A lookup reads the lazy value, finds the chunk, finds the grapheme's
start and end in it, and makes the grapheme's string. Reading a lazy value that has been worked out costs about 97 fuel
more than reading a record's field ([#3904](https://github.com/nanyx-lang/nanyx/issues/3904)), so each operation reads
the index once.

# The layouts it was chosen over

The layout was chosen in a spike, [examples/text.spike](https://github.com/nanyx-lang/nanyx/tree/326f1910d41d7d83db3f29b6085d92d9ac261abf/examples/text.spike)
at that commit, whose Work in progress page has the measurements. Against the same samples:

- **A view over a string**, which finds grapheme `i` by segmenting the `i` before it, took 40,000 to a million fuel a
  lookup, growing with the text.
- **Checkpoints**, the byte at which every 64th grapheme starts, took up to a hundred times a chunked lookup's work on
  text that isn't ASCII, since each lookup segments 32 graphemes on average.
- **An array of strings**, a grapheme each, had the cheapest lookup and took 6 to 20 times the string's bytes.
- **Fixed width**, Python's layout applied to graphemes, every grapheme in a slot as wide as the widest, was cheap to
  look up, but one emoji widens every slot: a grapheme, unlike a code point, has no largest size.
- **Runs of graphemes of one width** were ideal for ASCII and CJK and grew to about a run per grapheme elsewhere, since
  spaces are ASCII. The uniform chunk keeps their good case.

The chunked index held a text in 1.04 to 1.55 times its string's bytes and looked a grapheme up in the same work wherever
it was, which is why it was built.

# What a text is not

- **Editable.** A `Text` is immutable. A `TextBuilder`, a rope of chunks like these, is planned.
- **A measure of width.** How many columns or pixels a grapheme takes depends on the terminal or the font, so the
  renderer measures it.
- **Normalised.** A text keeps the bytes it was given, so "é" as one code point and as two are different texts.
- **Stable across Unicode versions.** The rules change between versions, as GB9c did in 15.1 and again in 18.0, so a
  grapheme count or a grapheme's number shouldn't be kept beyond the program that found it.
