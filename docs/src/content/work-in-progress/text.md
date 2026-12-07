---
title: "Text: strings as graphemes"
description: "A spike of Text, an immutable sequence of graphemes for code that works in what a reader sees"
order: 42
---

> **Status: spike.** Nothing here is in the standard library. A prototype of `Text` and its grapheme segmenter is the
> example package [examples/text.spike](https://github.com/nanyx-lang/nanyx/tree/main/examples/text.spike): `nanyx run`
> there prints the sizes below, and `nanyx test` runs its tests. `TextSpikeWork.fs`, in the Wasm tests, counts the
> work. This page says what is decided, how the prototype stores text, what it measured, and what is still open.

# Why a second type

A `string` is UTF-8 and always well-formed, and its `length`, `substring` offsets and the widths of `padStart` and
`padEnd` are counted in bytes. Code on a server mostly wants bytes: a body's size, a field of a binary format, an offset
a search found. Code that lays out a user interface wants what a reader sees as one character, an extended grapheme
cluster (Unicode's [UAX #29](https://www.unicode.org/reports/tr29/)), and those two counts differ on almost any text
that is not ASCII:

| Text | Bytes | Chars (`\chars`) | Graphemes |
|---|---|---|---|
| `"£5"` | 3 | 2 | 2 |
| `"é"`, an `e` and a combining accent | 3 | 2 | 1 |
| `"👍🏽"` | 8 | 2 | 1 |
| `"🇬🇧"` | 8 | 2 | 1 |

A grapheme view over a `string` would find its graphemes again each time it is asked, so indexing one by number is
O(n), and a loop that does it is O(n²). Code that works only in graphemes, such as a UI's layout, should be able to
change to them once and stay there.

# What is decided

- **`string` stays the common currency.** Literals are strings, and libraries that are not about display (files,
  HTTP, JSON, logging) take and give strings. Bytes that are not text are `array(U8)`, as they are today.
- **`Text` is an immutable sequence of graphemes.** Its operations give `Text` back, so code that has made one never
  needs a byte or a char. It keeps the UTF-8 bytes it was made from exactly, without normalising them, so turning it
  back into a `string` costs nothing and gives the same bytes.
- **Editing is a `TextBuilder`'s job**, not `Text`'s, as a `string` is built with `string.build`.
- **Display width is not `Text`'s job.** How many columns or pixels a grapheme takes depends on the terminal or the
  font: `"日本"` is two graphemes and four columns in most terminals. The renderer measures it.

# How the prototype stores text

`Text.fromString` segments the string once and records where each grapheme starts, in chunks of 64 graphemes. A chunk
is stored as whichever of three kinds takes fewest bytes:

| Chunk | When | What it holds | Finding grapheme *k* |
|---|---|---|---|
| `#uniform(start, width)` | every grapheme is `width` bytes | 8 bytes | `start + k × width` |
| `#exceptions(start, width, positions, extra)` | most are `width` bytes | 8 bytes, and 3 for each grapheme that isn't | `start + k × width`, plus the extra bytes of the exceptions before *k* |
| `#mixed(offsets)` | widths are all over | 4 bytes, and 2 for each grapheme | `offsets[k]` |

So the chunk that holds grapheme *i* is `i // 64`, and `length`, `at` and the bounds of a slice take about the same time
wherever they are. ASCII and CJK are uniform chunks. Latin text with a few accents, Cyrillic between its ASCII spaces,
and text with the odd emoji are exceptions chunks. Scripts whose graphemes vary in width from one to the next, as
Devanagari's do, are mixed.

## Width runs, the layout it was compared with

The first idea was to break the text into runs of graphemes of one width in bytes, as `"Did you send a👍🏽?"` is three:
14 graphemes of 1 byte, 1 of 8, and 1 of 1. A grapheme is then found by searching the runs, in O(log runs), and
multiplying within its run. It is ideal for ASCII and for CJK, where the whole text is one run. But spaces and
punctuation are ASCII, so a script with two- or three-byte letters starts two runs at each space, an accented letter in
French splits a run into three, and Devanagari has about one run per grapheme. The chunked layout keeps the run's good
case, as uniform chunks, and bounds its bad one.

## What it measured

Each sample is repeated eight times, and the index is what a real implementation would hold, with 16-bit offsets
(`Text.indexBytes`). A width run is taken as 12 bytes: its width, its count, and where it starts.

| Sample | Bytes | Graphemes | Chunks: uniform / exceptions / mixed | Index | Width runs | Their index |
|---|---|---|---|---|---|---|
| English | 632 | 632 | 10 / 0 / 0 | 80 | 1 | 12 |
| French | 736 | 672 | 0 / 11 / 0 | 280 | 129 | 1,548 |
| Russian | 1,008 | 568 | 0 / 9 / 0 | 456 | 208 | 2,496 |
| Chinese | 768 | 256 | 4 / 0 / 0 | 32 | 1 | 12 |
| Hindi | 1,152 | 304 | 0 / 1 / 4 | 637 | 272 | 3,264 |
| Chat with emoji | 632 | 408 | 0 / 7 / 0 | 200 | 81 | 972 |

The chunked index is 4% of the text's bytes for Chinese, 13% for English, and 30% to 55% for the rest. Width runs win
only where the whole text is one run, and there both are small.

## What it costs

The other way to find a grapheme by number is to keep far less: the byte at which every 64th grapheme starts, 4 bytes
for each, and walk from the one before it, segmenting as it goes (`CheckpointText`, in the spike). Its index is under 2%
of the text, but each lookup segments 32 graphemes on average. `TextSpikeWork.fs` counts the work of each, as Wasm fuel,
about one for each instruction run. Each figure is per grapheme but for the lookups, which are per lookup of a grapheme
at a scattered index, and both lookups include making the grapheme's string.

| Sample | Segment | Build, chunked | Build, checkpoints | Lookup, chunked | Lookup, checkpoints | Walk, chunked |
|---|---|---|---|---|---|---|
| English | 891 | 1,859 | 1,136 | 1,252 | 20,819 | 1,484 |
| French | 913 | 3,514 | 1,167 | 2,117 | 21,304 | 2,320 |
| Russian | 2,389 | 5,122 | 2,708 | 2,760 | 111,767 | 2,946 |
| Chinese | 3,042 | 4,011 | 3,478 | 1,254 | 147,661 | 1,442 |
| Hindi | 3,591 | 6,818 | 4,104 | 1,728 | 138,216 | 1,920 |
| Chat with emoji | 1,316 | 3,970 | 1,615 | 2,216 | 39,493 | 2,402 |

What it shows:

- **Segmenting is the cost of everything.** A lookup from a checkpoint is 32 graphemes' segmenting, so it takes 15 to
  120 times the work of a chunked one, which multiplies and reads one offset whatever the text. That is the case for a
  chunked index.
- **The index pays for itself after a few lookups.** Building the chunks costs one and a half to four times what
  segmenting does.
  On the Russian sample, 568 graphemes, that is 1.4 million more fuel than finding the checkpoints, which 13 lookups
  win back. On the English one, about 23 do.
- **A walk gains nothing from the index.** Giving each grapheme in turn from the chunks takes about the work of
  segmenting them again. Code that only walks a text, as drawing a label does, needs no index at all.

So a `Text` would do best to segment once when it is made, to count its graphemes, and build its chunks the first time
something looks one up by number. Its segmenter's speed matters more than its layout: the spike's reads each byte through
`array.at` and looks up each code point's property in a table, where a real one would take ASCII, most of what most text
is, by a fast path.

# Graphemes are not array elements

Two things about graphemes shape any `Text`, whatever its layout:

- **Joining can merge graphemes at the seam.** `"cafe"` and a combining accent followed by `"!"` are four graphemes and
  two, but `café!` is five. So `(a + b).length` is not always `a.length + b.length`, and `Text.append` has to segment
  again where they meet. Only the last chunk of `a` and the first of `b` can change.
- **The rules change between Unicode versions.** Unicode 15.1 added GB9c, which joins Devanagari and other Indic
  conjuncts such as `क्ष` into one grapheme. Text segmented by one compiler can have another length under the next, so a
  count or an index into a `Text` should not be kept beyond the program that made it.

# What the prototype leaves out

- **Its segmenter is simplified.** It reads a grapheme break property from a small sorted table of ranges that covers
  combining marks of the common scripts, Hangul, regional indicators and emoji, not the whole of Unicode, and it leaves
  out GB9b (`Prepend`) and GB9c. A real one is generated from Unicode's data files, which as compact tables are a few
  tens of KB in the Wasm module of every program that uses `Text`.
- **`Text.slice` and `Text.append` segment their result again** from the start, where a real `Text` would share the
  chunks they cover and segment only the seam.
- **Its offsets are `int`s**, and it finds an exception by walking `positions` from the start, where a real one would
  hold 16-bit offsets and search by halves.
- **It has no fast path for ASCII**, where every byte but a CR before an LF is a grapheme of its own.

# Open questions

- **A grapheme's type.** The prototype gives a grapheme as a `string`. A `Grapheme` type would say what it is, and
  could be compared without allocating.
- **What `string` keeps.** With `Text` for graphemes, does `string` keep a bare `length` in bytes, as Rust's does, or
  lose it for views, `s \bytes` and `s \chars`, that each name their unit? And does it keep `padStart` and `padEnd`?
  Padding lines text up on screen, which is `Text`'s and the renderer's job, and on a `string` it pads to a width in
  bytes ([#3878](https://github.com/nanyx-lang/nanyx/issues/3878)) and can cut a multi-byte fill in half
  ([#3893](https://github.com/nanyx-lang/nanyx/issues/3893)).
- **`TextBuilder`'s layout.** Inserting in the middle of a large text wants a rope: a balanced tree of chunks like
  these, each node holding the grapheme and byte counts below it, so that an edit or a lookup takes O(log n).
- **Building the index lazily.** A `Text` is immutable, so building its chunks on the first lookup means caching them
  inside a value that does not change, as Swift's strings cache their breadcrumbs. Can a library type do that, or does it
  need the runtime's help?
- **The Unicode version.** Should a `Text` record the version it was segmented with, so that one made by another
  compiler can be found and segmented again?
- **The name of the module.** The standard library's `nanyx/text` holds the functions on strings today.
