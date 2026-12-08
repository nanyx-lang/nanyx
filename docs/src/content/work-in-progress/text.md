---
title: "Text: what is still open"
description: "What is undecided or planned for Text: TextBuilder, the Unicode version, what string keeps, reading a lazy index"
order: 44
---

> **Status: Text is built; these are open.** [`Text`](../stdlib/text), [`Grapheme`](../stdlib/string-graphemes) and the
> grapheme segmenter are built, and [Text and graphemes](../deep-dives/text) in Deep dives describes them, with the
> layouts the spike compared. This page is what is undecided or still to come.

# What is decided

- **`string` stays the common currency.** Literals are strings, and libraries that are not about display take and give
  strings. Bytes that are not text are `array(U8)`.
- **`Text` is an immutable sequence of graphemes** in `nanyx/text`, and keeps the bytes it was given, not normalised.
- **A grapheme is a type of its own**, [`Grapheme`](../stdlib/string-graphemes#grapheme).
- **Editing is a `TextBuilder`'s job**, not `Text`'s.
- **Display width is not `Text`'s job.** How many columns or pixels a grapheme takes depends on the terminal or the
  font, so the renderer measures it.

# Open

## `TextBuilder`

Inserting in the middle of a large text wants a rope: a balanced tree of chunks like `Text`'s, each node holding the
grapheme and byte counts below it, so that an edit or a lookup by number takes O(log n). An edit re-segments only
around the edit, as `Text.append` does at its seam (see [Slices and appends](../deep-dives/text#slices-and-appends)).
Still to decide: its API, how it gives back a `Text`, and whether a `Text`'s chunks are shared with it.

## The Unicode version

The segmenter follows Unicode 18.0.0's rules. They change between versions, as GB9c did in 15.1 and 18.0, so a text
segmented by one compiler can have another number of graphemes under the next. Should a `Text` record the version its
index was built with, so that one kept from an older compiler is found and segmented again? While a text's index is only
built and read within one program, it can't meet another version's.

## What `string` keeps

With `Text` for graphemes, does `string` keep a bare `length` in bytes, as Rust's does, or lose it for views that each
name their unit, such as `s \bytes` and `s \chars`? And does it keep `padStart` and `padEnd`? Padding lines text up on
screen, which is `Text`'s and the renderer's job, and on a `string` it pads to a width in bytes
([#3878](https://github.com/nanyx-lang/nanyx/issues/3878)) and can cut a multi-byte fill in half
([#3893](https://github.com/nanyx-lang/nanyx/issues/3893)).

## The cost of reading a lazy index

Reading a lazy value that has been worked out costs about 97 fuel more than reading a record's field, so `Text` reads
its index once in each operation, and a lookup pays it once.
[#3904](https://github.com/nanyx-lang/nanyx/issues/3904), one block per lazy value and thunks the compiler sees through,
may bring that down.

## Sets of texts

A set of texts doesn't compile yet: the backend derives an order from a `Text`'s fields, though it has its own `compare`,
and the lazy index holds a function, which has none
([#4020](https://github.com/nanyx-lang/nanyx/issues/4020)). A list of texts sorts, and texts compare with `==`.
