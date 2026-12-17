---
title: mlist
description: Mutable lists that grow at the end
order: 10.8
---

Import it from [`nanyx/collections.mutable`](collections-mutable), with `import nanyx/collections.mutable`. Reach for an `MList` to build up a list inside a `memory` block: `add` puts an element at the end in constant time, and `set` changes one in place. Like an [`MRef`](mref), it belongs to the block it was made in, and can't leave it, so give back `MList.toList` of it.

```nanyx
import nanyx/collections.mutable

def squares = memory {
  def items: MList(int) = MList.empty()
  for 1..4 | n -> items \add(n * n)
  def changed = items \set(0, 0) -- #ok
  MList.toList(items) -- [0, 4, 9, 16]
}
```

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Mutable lists: lists that grow at the end, changed in place.

An `MList(a)` is a list that [`MList.add`](#mlistadd) grows at the end, in constant time, and whose
elements [`MList.set`](#mlistset) changes in place. It holds its cells in [`MRef`](mref)s, so it
belongs to the `memory` block it was made in: every operation requires that block's `Memory`,
and the list can't leave the block, so give back [`MList.toList`](#mlisttolist) of it, which takes no time
when the `MList` isn't used afterwards. [`MList.at`](#mlistat) and [`MList.set`](#mlistset) walk to the element, as
`list.at` does, so code that reads or changes elements by index wants an [`MArray`](marray),
whose `at` and `set` take constant time; an `MList` is for building a list.

Each function is attached to `MList`, so with `import nanyx/collections.mutable` it is called as
`MList.add(items, 5)`, or as `items \add(5)`, and `items += 5` adds too.

## `MList`

```nanyx fragment
type MList(a) = [Memory] private (first: MRef(list(a)), last: MRef(list(a)), count: MRef(int))
```

## `MList.empty`

```nanyx fragment
def MList.empty: [Memory] () -> MList(a)
```

A new list with nothing in it.

## `MList.fromList`

```nanyx fragment
def MList.fromList: [Memory] list(a) -> MList(a)
```

A new list holding `xs`, in order.

## `MList.fromArray`

```nanyx fragment
def MList.fromArray: [Memory] array(a) -> MList(a)
```

A new list holding `xs`, in order. What a literal builds a list with, `MList[1, 2, 3]`, or
`[1, 2, 3]` where an `MList` is expected.

## `MList.fromSeq`

```nanyx fragment
def MList.fromSeq: [Memory, c] ([c] seq(a)) -> MList(a)
```

A new list holding the elements of `s`, pulled now, in order. It requires the contexts the
sequence's steps do.

## `MList.build`

```nanyx fragment
def MList.build: [Memory, c] ([c, Emit(a)] () -> ()) -> MList(a)
```

A new list of what `block` emits, through `Emit`: each value is added at the end as it comes.

## `MList.add`

```nanyx fragment
def MList.add: [Memory] MList(a), a -> ()
```

Adds `value` at the end of `items`.

## `` MList.`+=` ``

```nanyx fragment
def MList.`+=`: [Memory] MList(a), a -> ()
```

Adds `value` at the end of `items`, as [`MList.add`](#mlistadd) does: `items += 5`.

## `MList.at`

```nanyx fragment
def MList.at: [Memory] MList(a), int -> #some(a) | #notFound
```

The element of `items` at `index`, counting from 0, or `#notFound` when `index` is negative or
past the end. It walks to the element, in time proportional to `index`: use an `MArray` to index
often.

## `MList.set`

```nanyx fragment
def MList.set: [Memory] MList(a), int, a -> #ok | #outOfRange
```

Changes the element of `items` at `index`, counting from 0, to `value`: `#ok`, or `#outOfRange`
when `index` is negative or past the end, and `items` is left as it was.

## `MList.length`

```nanyx fragment
def MList.length: [Memory] MList(a) -> int
```

How many elements `items` holds.

## `MList.isEmpty`

```nanyx fragment
def MList.isEmpty: [Memory] MList(a) -> bool
```

Whether `items` holds no elements.

## `MList.fold`

```nanyx fragment
def MList.fold: [Memory, c] MList(a), b, ([c] (b, a) -> b) -> b
```

`step` applied to `initial` and the first element of `items`, then to that and the second, and
so on to the last. It walks the list's own cells, copying none.

## `MList.find`

```nanyx fragment
def MList.find: [Memory, c] MList(a), ([c] a -> bool) -> #some(a) | #notFound
```

The first element of `items` that `matches` holds for, or `#notFound`.

## `MList.findIndex`

```nanyx fragment
def MList.findIndex: [Memory, c] MList(a), ([c] a -> bool) -> #some(int) | #notFound
```

The position of the first element of `items` that `matches` holds for, counting from 0, as
[`MList.at`](#mlistat) does, or `#notFound`.

## `MList.selectOne`

```nanyx fragment
def MList.selectOne: [Memory, c, d] MList(a), ([c] a -> [d] seq(b)) -> #some(b) | #notFound
```

The first value `f` yields, running it on the elements of `items` in turn, or `#notFound` when
it yields none. `f` gives a lazy sequence, as `{ x -> seq { ... } }` does (see `Yield`), so this
stops at the first yield: `f` runs on no element after the one it yields for.

## `MList.any`

```nanyx fragment
def MList.any: [Memory, c] MList(a), ([c] a -> bool) -> bool
```

Whether `test` holds for any element of `items` (so `false` for an empty list).

## `MList.all`

```nanyx fragment
def MList.all: [Memory, c] MList(a), ([c] a -> bool) -> bool
```

Whether `test` holds for every element of `items` (so `true` for an empty list).

## `MList.contains`

```nanyx fragment
def MList.contains: [Memory, Eq(a)] MList(a), a -> bool
```

Whether an element of `items` is equal to `x`. Elements are compared with `==`, by their
structure.

## `MList.fill`

```nanyx fragment
def MList.fill: [Memory] MList(a), a -> ()
```

Sets every element of `items` to `value`, in place.

## `MList.reverse`

```nanyx fragment
def MList.reverse: [Memory] MList(a) -> ()
```

Reverses the order of the elements of `items`, in place.

## `MList.sortWith`

```nanyx fragment
def MList.sortWith: [Memory, c] MList(a), ([c] (a, a) -> #less | #equal | #greater) -> ()
```

Sorts the elements of `items` in the order `order` gives, in place: `order(x, y)` is `#less` when
`x` goes before `y`. The sort is stable, [`MArray.sortWith`](mslice#marraysortwith)'s merge sort on an array of the
elements, which are then written back into the list's cells.

## `MList.sort`

```nanyx fragment
def MList.sort: [Memory, Ord(a)] MList(a) -> ()
```

Sorts the elements of `items` from least to greatest by their `Ord`, in place. The sort is
stable, as [`MList.sortWith`](#mlistsortwith) is.

## `MList.sortBy`

```nanyx fragment
def MList.sortBy: [Memory, Ord(b), c] MList(a), ([c] a -> b) -> ()
```

Sorts the elements of `items` in ascending order of `key`, in place. The sort is stable: elements
with the same key keep their order.

## `MList.toSeq`

```nanyx fragment
def MList.toSeq: [Memory] MList(a) -> seq(a)
```

The elements of `items` now, in order, as a sequence: adding to `items` later doesn't change
it.

## `MList.begin`

```nanyx fragment
def MList.begin: [Memory] MList(a) -> list(a)
```

The elements of `items` as they are now, as [`MList.toList`](#mlisttolist) gives them, where a walk of it
through its `Iterable` starts: a walk doesn't see what is changed after it starts.

## `MList.step`

```nanyx fragment
def MList.step: MList(a), list(a) -> #next(a, list(a)) | #done
```

The first of the elements in `cursor` and the rest, or `#done` when there are none left. A
mutable list is `Iterable` by [`MList.begin`](#mlistbegin) and it, with `Memory` as its `effect`, so a `for`
loop walks one.

## `MList.loop`

```nanyx fragment
def MList.loop: [Memory, k] MList(a), ([k] a -> #continue | r) -> #done | r
```

`f` called on each element `items` holds now, in order, until it gives something other than
`#continue`, which is the result; `#done` when it reaches the end. Adding to `items` in `f`
doesn't change which elements it is called on.

## `MList.toList`

```nanyx fragment
def MList.toList: [Memory] MList(a) -> list(a)
```

The elements of `items`, in order, as a list. When `items` isn't used afterwards, this takes no
time: the list is the cells `items` built. Otherwise it copies them, so that adding to `items`
later leaves the list as it is.

## `MList.reduce`

```nanyx fragment
def MList.reduce: [Memory, c] MList(a), ([c] (a, a) -> a) -> #some(a) | #empty
```

The elements of `xs` combined with `f`, in order, starting from the first: an `MList` of `1` to
`5` reduced with `{ * }` is `#some(120)`, and an empty one, having no first element, gives
`#empty`. To start from another value, use [`list.fold`](prelude-lists#listfold).

<!-- End of the generated reference. -->
