---
title: "Text: strings as graphemes"
description: "A spike of Text, an immutable sequence of graphemes for code that works in what a reader sees"
order: 42
---

> **Status: spike.** Nothing here is in the standard library. A prototype of `Text` and its grapheme segmenter is the
> example package [examples/text.spike](https://github.com/nanyx-lang/nanyx/tree/main/examples/text.spike): `nanyx run`
> there prints the sizes of its chunks, and `nanyx test` runs its tests. `TextSpikeWork.fs`, in the Wasm tests, measures
> it against other layouts. This page says what is decided, how the prototype stores text, what it measured, and what is
> still open.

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

A `Text` holds its string and an index of where each grapheme starts, in chunks of 64 graphemes. The index is a
[`Lazy`](../stdlib/prelude-lazy) value: `Text.fromString` segments nothing, and the first `length`, `at` or slice builds
it (see [Building the index lazily](#building-the-index-lazily)). A chunk is stored as whichever of three kinds takes
fewest bytes:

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

# How it compares with other layouts

The spike builds four other layouts beside the chunked one, and works out the size of two more:

- **A view over a `string`** keeps nothing, and finds grapheme *i* by segmenting the *i* before it (`views.graphemeAt`).
  It is what a `graphemes` function on `string` would be.
- **Checkpoints** keep the byte at which every 64th grapheme starts, 4 bytes each, and walk from the one before
  (`CheckpointText`): 32 graphemes on average.
- **An array of strings** holds each grapheme as a string of its own (`GraphemeArray`).
- **Fixed width** is Python's layout applied to graphemes (`FixedText`). Python keeps a string's code points at one
  width, 1, 2 or 4 bytes, whichever its largest needs, so finding one by number is a multiplication. A grapheme has no
  largest size, so every slot is as wide as the text's widest grapheme, padded, with each one's length beside it.
- **Python by code point**, only measured: what Python itself holds, which finds a code point by number, not a grapheme.
- **Raku's Normal Form Grapheme**, only measured: 4 bytes for each grapheme, and a table entry for each different one of
  more than one code point. Raku normalises text to NFC first, so it does not keep the bytes it was given.

## The work

`TextSpikeWork.fs` compiles the spike as one program and counts the work of each layout as Wasm fuel, about one for each
instruction run. Segmenting and building are per grapheme, and so is the first lookup in a lazily indexed text, which
builds its index. A lookup is the work of finding one grapheme at a scattered index and making its string. Every layout
but the view and the lazy text copies the string's bytes into an array to segment it, 95 to 360 fuel a grapheme of what
is below, which a real `Text` would not.

| Sample | Segment | Build: lazy | first lookup | checkpoints | array | fixed | Lookup: view | chunked | checkpoints | array | fixed |
|---|---|---|---|---|---|---|---|---|---|---|---|
| English | 464 | 0 | 1,436 | 709 | 1,873 | 3,441 | 39,962 | 1,422 | 4,566 | 239 | 547 |
| French | 526 | 0 | 3,133 | 781 | 1,936 | 3,775 | 86,243 | 2,286 | 8,682 | 239 | 547 |
| Russian | 2,294 | 0 | 5,033 | 2,613 | 3,705 | 5,367 | 992,347 | 2,929 | 111,681 | 239 | 547 |
| Chinese | 3,034 | 0 | 4,013 | 3,469 | 4,449 | 6,063 | 584,515 | 1,424 | 148,003 | 239 | 549 |
| Hindi | 3,451 | 0 | 6,686 | 3,961 | 4,872 | 6,795 | 668,119 | 1,897 | 138,950 | 239 | 556 |
| Chat with emoji | 936 | 0 | 3,588 | 1,234 | 2,350 | 4,287 | 173,253 | 2,385 | 27,327 | 239 | 549 |

A view needs no building. Making a lazily indexed text is a few allocations whatever its length, under one fuel a
grapheme here. Building its index at once, with `Text.indexedNow`, costs what the first lookup does, and its lookups
after cost the same as the lazy text's.

## The memory

The bytes each layout holds a text in. Those that keep the string count its bytes and their index; the others count what
they hold in its place.

| Sample | Graphemes | String | Chunked | Checkpoints | Array | Fixed | Fixed's width | Python, by code point | Raku |
|---|---|---|---|---|---|---|---|---|---|
| English | 632 | 632 | 712 | 672 | 12,652 | 1,264 | 1 | 632 | 2,528 |
| French | 672 | 736 | 1,016 | 780 | 13,452 | 2,016 | 2 | 672 | 2,688 |
| Russian | 568 | 1,008 | 1,464 | 1,044 | 11,372 | 1,704 | 2 | 1,136 | 2,272 |
| Chinese | 256 | 768 | 800 | 784 | 5,132 | 1,024 | 3 | 512 | 1,024 |
| Hindi | 304 | 1,152 | 1,789 | 1,172 | 6,668 | 3,040 | 9 | 896 | 1,548 |
| Chat with emoji | 408 | 632 | 832 | 660 | 8,428 | 3,672 | 8 | 1,728 | 1,704 |

## What they show

- **A view is no way to index.** A lookup costs 40,000 to a million fuel on these texts of a few hundred graphemes, and
  grows with the text. It is fine for walking, and for nothing else.
- **Checkpoints lose to chunks wherever the text is not ASCII.** A lookup from a checkpoint segments 32 graphemes, so it
  is 3.2 times a chunked one's work on English, which the fast path through ASCII segments cheaply, and 4 to 100 times
  on the rest. The chunks cost more to build, and win it back after one lookup on Chinese, 6 on Hindi, 13 on Russian,
  39 on the chat, about 150 on English and 250 on French.
- **The array of strings has the cheapest lookup and the worst memory.** A lookup hands back a string that already
  exists, 239 fuel, but each grapheme is a string of its own, with a size word, a count and a length: 6 to 20 times the
  bytes of the text.
- **Fixed width is cheap to look up but its memory depends on the widest grapheme.** One emoji with a skin tone makes
  every slot 8 bytes, so the chat sample takes nearly six times its string, and a single family emoji, 18 bytes, in a
  page of ASCII would take 19 times. That is the trouble with Python's layout for graphemes: a code point is at most 4
  bytes, but a grapheme has no limit.
- **Python by code point is compact but answers another question.** It is smaller than UTF-8 for CJK and Devanagari,
  but it finds code points, so `"👍🏽"` is still two of them.
- **Raku's layout is 4 bytes a grapheme** whatever the script, so 4 times the bytes of English, and it does not give
  back the bytes it was given.
- **The chunked layout is the balance.** It holds a text in 1.04 to 1.55 times its string's bytes, and looks one up in
  1,420 to 2,930 fuel whatever the script: three to five times fixed width's lookup and six to twelve times the
  array's, at a fraction of their memory. It is the layout to take forward.
- **The segmenter is still the cost.** The fast path through ASCII took English from 891 fuel a grapheme to 369, before
  the copy of its bytes, but every other script pays 2,000 to 3,000, mostly in the spike's reading each byte through
  `array.at` and looking up each code point in a table searched by halves. A real `Text` would read the string's bytes
  directly and look up a property in a two-level table, a few instructions each.

## Building the index lazily

Walking a text gains nothing from its index: `Text.graphemes` segments as it goes. A text that is only drawn never looks
a grapheme up by number. So the spike's `Text` holds its index as a [`Lazy`](../stdlib/prelude-lazy) value, built by the
first `length`, `at` or slice and kept:

```nanyx fragment
export type Text = private (bytes: string, index: Lazy(Index))

export def Text.fromString: string -> Text = { s ->
  Text(bytes = s, index = lazy { indexFor(s) })
}

export def Text.indexedNow: string -> Text = { s ->
  Text(bytes = s, index = Lazy.ready(indexFor(s)))
}
```

`indexFor` is pure, so the index is a value like any other, and the lazy text answers every question exactly as one
indexed at once would. What it changes is when the work is done:

- **Making a text costs nothing that grows with it**: the lazy cell, and the closure that captures the string, about 50
  bytes until the first lookup.
- **The first lookup pays for the index**, 1,400 to 6,700 fuel a grapheme, what building it at once would have.
- **Every lookup reads the lazy value**, which costs 97 fuel more than reading a record's field, even once it is worked
  out. That is why the lookups above cost about 170 more than when the index was a field. Lookups that come in a run, as
  a layout's do, would do better to read the index once and pass it on.
- **`length` builds the index too**, since counting graphemes is segmenting. A text whose length is asked for but which
  is never looked up pays for chunks it does not use; keeping the count apart, as a second lazy value, would let it
  stop at the segmenting.
- **`Text.indexedNow`** is for a text that will be looked up at once: it costs no closure.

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
- **It reads bytes from an array.** It copies a string's bytes into an `Array(U8)` to read them, where a real `Text`
  would read the string's own.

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
- **The price of reading a lazy value.** A read of one already worked out costs 97 fuel more than reading a field.
  [#3904](https://github.com/nanyx-lang/nanyx/issues/3904), one block per lazy value and thunks the compiler sees
  through, may bring that down; until it does, `Text` should read its index once per operation.
- **The Unicode version.** Should a `Text` record the version it was segmented with, so that one made by another
  compiler can be found and segmented again?
- **The name of the module.** The standard library's `nanyx/text` holds the functions on strings today.
