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

The layout was chosen in a spike that built five layouts as one program and counted each one's work as Wasm fuel, on six
samples of a few hundred graphemes, each repeated eight times. The spike was a prototype and is gone; its numbers are
kept here. They were measured before the segmenter read a string's bytes directly and looked properties up in its
two-level tables, so its segmenting costs more than today's, but the layouts compare the same way. The layouts:

- **A view over a string** keeps nothing, and finds grapheme `i` by segmenting the `i` before it.
- **Checkpoints** keep the byte at which every 64th grapheme starts, and walk from the one before: 32 graphemes on
  average.
- **An array of strings** holds each grapheme as a string of its own.
- **Fixed width** is Python's layout applied to graphemes: every grapheme in a slot as wide as the text's widest,
  padded, with its length beside it.
- **Width runs** break the text into runs of graphemes of one width in bytes, as `"Did you send a👍🏽?"` is three: 14
  graphemes of 1 byte, 1 of 8 and 1 of 1. A grapheme is found by searching the runs and multiplying within its run.
- **Python by code point** and **Raku's Normal Form Grapheme**, 4 bytes a grapheme and a table entry for each one of
  more than one code point, were only measured for their size.

The work, in fuel. Segmenting and building are per grapheme, and so is the first lookup in a lazily indexed text, which
builds its index. A lookup finds one grapheme at a scattered index and makes its string:

| Sample | Segment | Build: lazy | first lookup | checkpoints | array | fixed | Lookup: view | chunked | checkpoints | array | fixed |
|---|---|---|---|---|---|---|---|---|---|---|---|
| English | 464 | 0 | 1,436 | 709 | 1,873 | 3,441 | 39,962 | 1,422 | 4,566 | 239 | 547 |
| French | 526 | 0 | 3,133 | 781 | 1,936 | 3,775 | 86,243 | 2,286 | 8,682 | 239 | 547 |
| Russian | 2,294 | 0 | 5,033 | 2,613 | 3,705 | 5,367 | 992,347 | 2,929 | 111,681 | 239 | 547 |
| Chinese | 3,034 | 0 | 4,013 | 3,469 | 4,449 | 6,063 | 584,515 | 1,424 | 148,003 | 239 | 549 |
| Hindi | 3,451 | 0 | 6,686 | 3,961 | 4,872 | 6,795 | 668,119 | 1,897 | 138,950 | 239 | 556 |
| Chat with emoji | 936 | 0 | 3,588 | 1,234 | 2,350 | 4,287 | 173,253 | 2,385 | 27,327 | 239 | 549 |

The bytes each layout holds a text in. Those that keep the string count its bytes and their index; the others count
what they hold in its place:

| Sample | Graphemes | String | Chunked | Checkpoints | Array | Fixed | Fixed's width | Python, by code point | Raku |
|---|---|---|---|---|---|---|---|---|---|
| English | 632 | 632 | 712 | 672 | 12,652 | 1,264 | 1 | 632 | 2,528 |
| French | 672 | 736 | 1,016 | 780 | 13,452 | 2,016 | 2 | 672 | 2,688 |
| Russian | 568 | 1,008 | 1,464 | 1,044 | 11,372 | 1,704 | 2 | 1,136 | 2,272 |
| Chinese | 256 | 768 | 800 | 784 | 5,132 | 1,024 | 3 | 512 | 1,024 |
| Hindi | 304 | 1,152 | 1,789 | 1,172 | 6,668 | 3,040 | 9 | 896 | 1,548 |
| Chat with emoji | 408 | 632 | 832 | 660 | 8,428 | 3,672 | 8 | 1,728 | 1,704 |

The chunked index against width runs, in bytes, taking a run as 12 bytes:

| Sample | Chunks: uniform / exceptions / mixed | Index | Width runs | Their index |
|---|---|---|---|---|
| English | 10 / 0 / 0 | 80 | 1 | 12 |
| French | 0 / 11 / 0 | 280 | 129 | 1,548 |
| Russian | 0 / 9 / 0 | 456 | 208 | 2,496 |
| Chinese | 4 / 0 / 0 | 32 | 1 | 12 |
| Hindi | 0 / 1 / 4 | 637 | 272 | 3,264 |
| Chat with emoji | 0 / 7 / 0 | 200 | 81 | 972 |

What they show:

- **A view is no way to index.** A lookup costs 40,000 to a million fuel, and grows with the text. It is fine for
  walking, and for nothing else.
- **Checkpoints lose to chunks wherever the text is not ASCII.** A lookup segments 32 graphemes, 3.2 times a chunked
  one's work on English and 4 to 100 times on the rest. The chunks cost more to build, and win it back after one lookup
  on Chinese, 6 on Hindi, 13 on Russian, 39 on the chat, about 150 on English and 250 on French.
- **The array of strings has the cheapest lookup and the worst memory**: 239 fuel, but 6 to 20 times the text's bytes.
- **Fixed width depends on the widest grapheme.** One emoji with a skin tone makes every slot 8 bytes, so the chat
  sample takes nearly six times its string. A code point is at most 4 bytes, but a grapheme has no limit.
- **Width runs win only where the whole text is one run**, as in English and Chinese, where both are small. Spaces are
  ASCII, so other scripts start runs at every space, and Devanagari has about one a grapheme. The uniform chunk keeps
  their good case.
- **Python by code point** is compact but finds code points, so `"👍🏽"` is still two. **Raku's** is 4 bytes a grapheme
  whatever the script, and does not give back the bytes it was given.

The chunked index held a text in 1.04 to 1.55 times its string's bytes and looked a grapheme up in 1,420 to 2,930 fuel
whatever the script, which is why it was built.

# What a text is not

- **Editable.** A `Text` is immutable. A `TextBuilder`, a rope of chunks like these, is planned.
- **A measure of width.** How many columns or pixels a grapheme takes depends on the terminal or the font, so the
  renderer measures it.
- **Normalised.** A text keeps the bytes it was given, so "é" as one code point and as two are different texts.
- **Stable across Unicode versions.** The rules change between versions, as GB9c did in 15.1 and again in 18.0, so a
  grapheme count or a grapheme's number shouldn't be kept beyond the program that found it.
