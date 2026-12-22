---
title: marray
description: Mutable arrays, fixed-length and changed in place
order: 10.55
---

Import it from [`nanyx/collections.mutable`](collections-mutable), with `import nanyx/collections.mutable`. Reach for an `MArray` inside a `memory` block when you change elements by index: `set` changes one in place, and `at` reads any of them in the same time. It has the length it was made with for good. Like an [`MRef`](mref), it belongs to the block it was made in and can't leave it, so give back an [`Array`](array) of it with `MArray.toArray`, which copies the elements unless the `MArray` isn't used afterwards.

```nanyx
import nanyx/collections.mutable

def xs = memory {
  def ys = MArray.init(3, { i -> i * 10 })
  def changed = ys \set(1, 99) -- ok
  MArray.toArray(ys) -- [0, 99, 20]
}
```

`MArray.defaults(n)` fills each slot with the [`Default`](prelude-contexts#default) of the element type, so it needs to know that type: `def zeros: MArray(int) = MArray.defaults(3)`. `set` and `swap` give `ok`, or `#outOfRange` for an index out of range, and leave the array as it was.

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Mutable arrays: fixed-length arrays whose elements are changed in place.

An `MArray(a)` holds its elements in one block, as an `Array` does, so [`MArray.at`](#marrayat) reads any of
them in the same time, and [`MArray.set`](#marrayset) changes one in place. It has the length it was made
with for good. It belongs to the `memory` block it was made in: every operation requires that
block's `Memory`, and the array can't leave the block, so give back [`MArray.toArray`](#marraytoarray) of it.

[`MArray.fromArray`](#marrayfromarray) copies, and [`MArray.toArray`](#marraytoarray) copies unless nothing uses the `MArray`
afterwards, so an `Array` never changes, whatever happens to the `MArray` it came from or went into. An index out of range is `#notFound` or `#outOfRange`,
never a trap. A mutable array has no `==`, order, hash or `toString`: compare or write what
[`MArray.toArray`](#marraytoarray) gives instead.

Each function is attached to `MArray`, so with `import nanyx/collections.mutable` it is called as
`MArray.set(xs, 1, 99)`, or as `xs \set(1, 99)`.

## `MArray`

```nanyx fragment
type MArray(a) = [Memory] private marray(a)
```

## `MArray.init`

```nanyx fragment
def MArray.init: [Memory, c] int, ([c] int -> a) -> MArray(a)
```

A new array of `count` elements, the one at each index `f` of it: `MArray.init(3, { i -> i * i })`
holds `0`, `1` and `4`. A `count` of 0 or less makes an empty array.

## `MArray.defaults`

```nanyx fragment
def MArray.defaults: [Memory, Default(a)] int -> MArray(a)
```

A new array of `count` elements, each the `Default` of its type: `MArray.defaults(3)` of ints
holds three `0`s. A `count` of 0 or less makes an empty array.

## `MArray.replicate`

```nanyx fragment
def MArray.replicate: [Memory] (a, count: int) -> MArray(a)
```

A new array of `count` elements, each of them `x`: `MArray.replicate(-1, count = 3)` holds three
`-1`s. A `count` of 0 or less makes an empty array.

## `MArray.fromList`

```nanyx fragment
def MArray.fromList: [Memory] list(a) -> MArray(a)
```

A new array of the elements of `xs`, in order.

## `MArray.fromSeq`

```nanyx fragment
def MArray.fromSeq: [Memory, c] ([c] seq(a)) -> MArray(a)
```

A new array of the elements of `s`, pulled now, in order. It requires the contexts the
sequence's steps do.

## `MArray.build`

```nanyx fragment
def MArray.build: [Memory, c] ([c, Emit(a)] () -> ()) -> MArray(a)
```

A new array of what `block` emits, through `Emit`. The same as `list.build(block) \MArray.fromList`.

## `MArray.fromArray`

```nanyx fragment
def MArray.fromArray: [Memory] array(a) -> MArray(a)
```

A new array of a copy of the elements of `xs`, in order: changing it leaves `xs` as it is.

## `MArray.toArray`

```nanyx fragment
def MArray.toArray: [Memory] MArray(a) -> array(a)
```

The elements of `xs` now, in order, as an `Array`. When `xs` isn't used afterwards, this takes no
time: the `Array` is the block the elements are in. Otherwise it copies them, so that later changes
to `xs` leave the `Array` as it is.

## `MArray.toSeq`

```nanyx fragment
def MArray.toSeq: [Memory] MArray(a) -> seq(a)
```

The elements of `xs` now, in order, as a sequence: changing `xs` later doesn't change it.

## `MArray.begin`

```nanyx fragment
def MArray.begin: [Memory] MArray(a) -> list(a)
```

The elements of `xs` as they are now, as [`MArray.toList`](#marraytolist) gives them, where a walk of it
through its `Iterable` starts: a walk doesn't see what is changed after it starts.

## `MArray.step`

```nanyx fragment
def MArray.step: MArray(a), list(a) -> #next(a, list(a)) | #done
```

The first of the elements in `cursor` and the rest, or `#done` when there are none left. A
mutable array is `Iterable` by [`MArray.begin`](#marraybegin) and it, with `Memory` as its `effect`, so a
`for` loop walks one.

## `MArray.loop`

```nanyx fragment
def MArray.loop: [Memory, k] MArray(a), ([k] a -> #continue | r) -> #done | r
```

`f` called on each element `xs` holds now, in order, until it gives something other than
`#continue`, which is the result; `#done` when it reaches the end. Changing `xs` in `f` doesn't
change which elements it is called on.

## `MArray.toList`

```nanyx fragment
def MArray.toList: [Memory] MArray(a) -> list(a)
```

The elements of `xs` now, in order, as a list.

## `MArray.reduce`

```nanyx fragment
def MArray.reduce: [Memory, c] MArray(a), ([c] (a, a) -> a) -> #some(a) | #empty
```

The elements of `xs` combined with `f`, in order, starting from the first: an `MArray` of `1` to
`5` reduced with `{ * }` is `#some(120)`, and an empty one, having no first element, gives
`#empty`. To start from another value, use [`list.fold`](prelude-lists#listfold).

## `MArray.fold`

```nanyx fragment
def MArray.fold: [Memory, c] MArray(a), b, ([c] (b, a) -> b) -> b
```

`step` applied to `initial` and the first element of `xs`, then to that and the second, and so
on to the last: `MArray.fold(xs, 0, { total, x -> total + x })` adds them up. It reads the
elements where they are, copying none.

## `MArray.find`

```nanyx fragment
def MArray.find: [Memory, c] MArray(a), ([c] a -> bool) -> #some(a) | #notFound
```

The first element of `xs` that `matches` holds for, or `#notFound`.

## `MArray.findIndex`

```nanyx fragment
def MArray.findIndex: [Memory, c] MArray(a), ([c] a -> bool) -> #some(int) | #notFound
```

The position of the first element of `xs` that `matches` holds for, counting from 0, as
[`MArray.at`](#marrayat) does, or `#notFound`.

## `MArray.selectOne`

```nanyx fragment
def MArray.selectOne: [Memory, c, d] MArray(a), ([c] a -> [d] seq(b)) -> #some(b) | #notFound
```

The first value `f` yields, running it on the elements of `xs` in turn, or `#notFound` when it
yields none. `f` gives a lazy sequence, as `{ x -> seq { ... } }` does (see `Yield`), so this
stops at the first yield: `f` runs on no element after the one it yields for.

## `MArray.any`

```nanyx fragment
def MArray.any: [Memory, c] MArray(a), ([c] a -> bool) -> bool
```

Whether `test` holds for any element of `xs` (so `false` for an empty array).

## `MArray.all`

```nanyx fragment
def MArray.all: [Memory, c] MArray(a), ([c] a -> bool) -> bool
```

Whether `test` holds for every element of `xs` (so `true` for an empty array).

## `MArray.contains`

```nanyx fragment
def MArray.contains: [Memory, Eq(a)] MArray(a), a -> bool
```

Whether an element of `xs` is equal to `x`. Elements are compared with `==`, by their structure.

## `MArray.isEmpty`

```nanyx fragment
def MArray.isEmpty: [Memory] MArray(a) -> bool
```

Whether `xs` holds no elements.

## `MArray.length`

```nanyx fragment
def MArray.length: [Memory] MArray(a) -> int
```

How many elements `xs` holds.

## `MArray.at`

```nanyx fragment
def MArray.at: [Memory] MArray(a), int -> #some(a) | #notFound
```

The element of `xs` at `index`, counting from 0, or `#notFound` when `index` is negative or past
the end.

## `MArray.set`

```nanyx fragment
def MArray.set: [Memory] MArray(a), int, a -> ok | #outOfRange
```

Changes the element of `xs` at `index`, counting from 0, to `value`: `ok`, or `#outOfRange`
when `index` is negative or past the end, and `xs` is left as it was.

## `MArray.swap`

```nanyx fragment
def MArray.swap: [Memory] MArray(a), int, int -> ok | #outOfRange
```

Swaps the elements of `xs` at `i` and `j`: `ok`, or `#outOfRange` when either is negative or
past the end, and `xs` is left as it was.

<!-- End of the generated reference. -->
