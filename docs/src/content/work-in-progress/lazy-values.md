---
title: "Lazy values"
description: "Lazy(a): a pure value worked out the first time it is read, and kept, with no memory block"
order: 42
---

> **Status: decided; the type built.** The stages:
>
> 1. `Lazy(a)`, with `lazy`, `Lazy.ready` and `Lazy.value`, [#3901](https://github.com/nanyx-lang/nanyx/issues/3901):
>    built ([prelude: lazy values](../stdlib/prelude-lazy), and its representation in
>    [Memory management](../deep-dives/memory-management)).
> 2. A lazy value that refers to itself is a compile error, [#3903](https://github.com/nanyx-lang/nanyx/issues/3903):
>    built ([`NYX0337`](../standard-tools/errors#nyx0337)).
> 3. One block per lazy value, and thunks the compiler sees through,
>    [#3904](https://github.com/nanyx-lang/nanyx/issues/3904): open.
>
> Code in plain blocks is proposed syntax, which the compiler does not read.

Some work is better done when it is first needed, and only once: an index over a text that may never be looked up, a
table built from a configuration, a value that is costly and seldom read. A `Lazy(a)` holds such a computation. The
first read runs it and keeps what it gives back. Every later read gives back the same value.

```
def table = lazy { buildTable(config) }

def lookup = { key -> Map.get(table \Lazy.value, key) }
```

# Why it is not mutation

A library type can't do this today. Keeping what a computation gave means writing it into a cell, a cell needs
`Memory`, and a value that needs `Memory` can't leave its `memory` block ([Memory](../language-guide/memory)). So a lazy
value written in the library would be useless outside one block.

But running a pure computation once, when it is first needed, is not mutation in the sense `memory` controls. Nothing a
program can do tells a lazy value that has been read from one that hasn't, or a computation that ran once from one that
ran on every read: the value is the same whenever it is read. Top-level values already work this way. Each is built on
its first read and kept ([Memory management](../deep-dives/memory-management)), and none needs `Memory`. A
`Lazy(a)` is that, as a value that can be stored and passed around.

`memory` does two jobs, and neither is needed here:

- **It keeps a change from being seen.** No change to a lazy value can be seen.
- **It frees cycles.** Counting frees every immutable value because each refers only to values made before it
  ([Reference counting](../deep-dives/reference-counting#why-counting-is-enough)). That stays true. A lazy value's
  function can capture only values made before the lazy value, and what it gives back is made from those. The one way
  round it is a lazy value that refers to itself, which is an error ([below](#what-it-leaves-out)).

# The design

```
export type Lazy(a) = private ...
export def lazy: (() -> a) -> Lazy(a)
export def Lazy.ready: a -> Lazy(a)
export def Lazy.value: Lazy(a) -> a
```

- **`lazy { e }`** doesn't run `e`. **`Lazy.value(x)`** runs it the first time and gives back what it gave every
  time. **`Lazy.ready(v)`** is a lazy value already worked out. Nothing can tell it from `lazy { v }` read at once,
  and it costs no closure.
- **The function is pure.** Its type requires no contexts, so making or reading a lazy value needs none either. A
  function that prints, reads a file, waits or reads a `mut` would make the time of its first read observable, and that
  is what a context tracks. A `memory { }` block inside the function is fine, since it gives back a pure value: an index
  can be built by filling an array in place. `dbg` prints at the first read, as it does in a top-level value.
- **Reading is explicit.** `Lazy.value` is never inserted where an `a` is expected and a `Lazy(a)` is given, for the
  reasons a `list(a)` isn't turned into a `seq(a)` ([Lazy sequences](../deep-dives/lazy-sequences#taking-anything-that-can-be-iterated)):
  where it was inserted would depend on the order types become known, and it would hide where the cost is paid.
- **A crash leaves it unread.** If the function crashes, the lazy value is left as it was, and the next read runs the
  function again. A pure function crashes again, so this only matters after a crash boundary, where retrying is the
  useful thing.
- **It has no `==`, order, hash or `toString`.** Each would have to read the value, which a caller can do.

# What it leaves out

- **A lazy value that refers to itself** is a compile error ([`NYX0337`](../standard-tools/errors#nyx0337)).
  `def rec ones = lazy { #cons(1, ones) }` would hold the cell that holds it, a cycle counting never frees, and
  reading it while it is being worked out would never end. Haskell ties such knots and has a tracing collector to free
  them; Nanyx's lazy recursion goes through functions, as a [`seq`](../deep-dives/lazy-sequences)'s tails do.
- **Asking whether it has been read.** A `Lazy.peek: Lazy(a) -> #some(a) | #notRead` would let a `Text` slice reuse its
  parent's index when that has been built. It would also make the order of evaluation observable, so each new value
  starts unread and works out its own.
- **A `lazy` pattern**, as OCaml has. `match x \Lazy.value` is short enough.
- **Effects.** A function that needs a context may come later. Its effects would run once, at a first read that could be
  anywhere, so it needs a design of its own. One that waits needs more: a second task could read the value while the
  first is suspended in its function.
- **Storing a sequence's tails.** [Lazy sequences](../deep-dives/lazy-sequences#representation) explains why a `seq`
  works its tails out again on each walk. `Lazy(a)` doesn't change that. A `seq.cache` could now be written in the
  library, but it is still not planned ([#2705](https://github.com/nanyx-lang/nanyx/issues/2705)).

# A function, not a keyword

`lazy` is a prelude function called with a trailing lambda, as `memory { }` is, not a keyword such as `start!`
([#3902](https://github.com/nanyx-lang/nanyx/issues/3902) asked which):

- **It needs nothing new.** A `#delay` keyword is in scope only where its context is ([Workflows](../language-guide/workflows)),
  and `lazy` has none, so a keyword would have needed a word the language reserves or a new way to declare one.
- **The braces show what is put off.** A `#delay` keyword takes the whole expression after it, so
  `start! client.get(url) \orCrash("failed")` puts off the `orCrash` too. In `lazy { buildIndex(bytes) } \Lazy.value`,
  what is put off is what is in the braces.
- **It takes no word from programs.** A reserved `lazy` would break every local and field of that name; a prelude
  function is shadowed by them.

# Representation

Built ([#3901](https://github.com/nanyx-lang/nanyx/issues/3901)):

- **A built-in cell.** The type checker has a built-in `lazycell(s)`, declared as `box(a)` is (`Boxes`), with
  intrinsics to make, read and write one. None requires a context. The prelude declares
  `Lazy(a)` over a cell holding `#pending(() -> a) | #ready(a)` and writes `Lazy.value` in Nanyx. Variables in what a
  cell holds are not generalised, as a box's are not.
- **Not on a region.** A box is put on the innermost `memory` block's region, which frees it when the block ends
  (`CoreIrRegions.tracked`). A lazy cell is a record of one field that is written in place, and counting alone frees it,
  since no cycle runs through it. So a lazy value made inside a `memory` block can be given back from it.

Then ([#3904](https://github.com/nanyx-lang/nanyx/issues/3904)):

- **One block.** A state word and a slot that holds the closure until the first read and the value after, with the
  closure dropped once it is replaced. A read is a load and a branch. The first version is the record, the tag's block
  and the closure.
- **Thunks the compiler sees through.** `Lazy.ready` of a constant is static data. A lazy value that doesn't leave the
  function that made it and is read once there is the function's body, inlined. One never read is never made.

# The Text index

This design came from the spike of a [`Text`](../deep-dives/text) type, a string indexed by grapheme. A text indexes its graphemes in chunks, and building that index
segments the whole text, so a text that is only drawn or walked shouldn't pay for it:

```
export type Text = private (bytes: string, index: Lazy(Index))
```

The grapheme count goes in `Index`, since segmenting works it out anyway. The spike measured the index's first read at
1.4 to 7 times plain segmentation. It pays for itself after 1 to 240 lookups, depending on the script, and a read
index takes 1.04 to 1.55 times the string's bytes. The cost to watch is a short text's: an unread lazy value
is about the size of a 10 to 30 byte label, which is what `Lazy.ready` and the one-block layout are for.

# Prior art

- **OCaml**: `lazy e`, `Lazy.force`, and a `lazy p` pattern. Reading a value while it is being worked out raises
  `Undefined`, and an exception is kept and raised again on each read.
- **F#**: `lazy e` and `.Value`, with `Lazy<T>`'s thread-safety modes. An exception is kept, as in OCaml.
- **Scala**: `lazy val`, a field read implicitly. **Swift**: `lazy var`, a stored property. Both are top-level values
  for fields, not first-class values.
- **Haskell**: every value is lazy, and a tracing collector frees the knots that recursion ties.
