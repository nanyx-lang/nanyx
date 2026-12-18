---
title: mvector
description: Mutable arrays that grow at the end
order: 10.555
---

Import it from [`nanyx/collections.mutable`](collections-mutable), with `import nanyx/collections.mutable`. Reach for an `MVector` when you want an array whose length you don't know up front: `add` puts an element at the end in constant time on average, and `at` and `set` reach any element in constant time, as an [`MArray`](marray)'s do. Like an `MArray`, it belongs to the `memory` block it was made in, and can't leave it, so give back `MVector.toList` or `MVector.toArray` of it. `toArray` at the vector's last use copies nothing: the `Array` is the block the elements are in.

```nanyx
import nanyx/collections.mutable

def squares = memory {
  def items: MVector(int) = MVector.empty()
  for 1..4 | n -> items += n * n
  def changed = items \set(0, 0) -- #ok
  def last = items \pop -- #some(16)
  MVector.toArray(items) -- [0, 4, 9]
}
```

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Mutable vectors: arrays that grow at the end, changed in place.

An `MVector(a)` holds its elements in an [`MArray`](marray) with room to spare, so [`MVector.add`](#mvectoradd)
puts an element at the end in constant time but when the room runs out, when it moves them to an
array twice as long: adding `n` elements copies fewer than `2 * n` of them in all.
[`MVector.at`](#mvectorat) and [`MVector.set`](#mvectorset) reach any element in the same time, as an `MArray`'s do. It
belongs to the `memory` block it was made in: every operation requires that block's `Memory`, and
the vector can't leave the block, so give back [`MVector.toList`](#mvectortolist) or [`MVector.toArray`](#mvectortoarray) of it,
which takes no time when the `MVector` isn't used afterwards.

An `MArray` keeps the length it was made with, and an [`MSlice`](mslice) of one views its storage
directly; an `MVector` is the one to use when the length isn't known up front. An
[`MList`](mlist) grows at the end too, but walks to the element it reads or changes by index. An
index out of range is `#notFound` or `#outOfRange`, never a trap.

Each function is attached to `MVector`, so with `import nanyx/collections.mutable` it is called as
`MVector.add(items, 5)`, or as `items \add(5)`, and `items += 5` adds too.

## `MVector`

```nanyx fragment
type MVector(a) = [Memory] private (items: MRef(MArray(a)), count: MRef(int))
```

## `MVector.empty`

```nanyx fragment
def MVector.empty: [Memory] () -> MVector(a)
```

A new vector with nothing in it.

## `MVector.fromList`

```nanyx fragment
def MVector.fromList: [Memory] list(a) -> MVector(a)
```

A new vector holding `xs`, in order.

## `MVector.fromArray`

```nanyx fragment
def MVector.fromArray: [Memory] array(a) -> MVector(a)
```

A new vector holding a copy of the elements of `xs`, in order. What a literal builds a vector
with, `MVector[1, 2, 3]`, or `[1, 2, 3]` where an `MVector` is expected.

## `MVector.fromSeq`

```nanyx fragment
def MVector.fromSeq: [Memory, c] ([c] seq(a)) -> MVector(a)
```

A new vector holding the elements of `s`, pulled now, in order. It requires the contexts the
sequence's steps do.

## `MVector.build`

```nanyx fragment
def MVector.build: [Memory, c] ([c, Emit(a)] () -> ()) -> MVector(a)
```

A new vector of what `block` emits, through `Emit`: each value is added at the end as it
comes.

## `MVector.add`

```nanyx fragment
def MVector.add: [Memory] MVector(a), a -> ()
```

Adds `value` at the end of `items`. When the array the elements are in is full, they move to one
twice as long first, so adding takes constant time on average.

```nanyx test
import nanyx/collections.mutable

def v = memory {
  def items = MVector.empty()
  for 1..5 | i -> items += i * i
  (MVector.length(items), MVector.at(items, 4))
}

assert(v == (5, #some(25)))
```

## `` MVector.`+=` ``

```nanyx fragment
def MVector.`+=`: [Memory] MVector(a), a -> ()
```

Adds `value` at the end of `items`, as [`MVector.add`](#mvectoradd) does: `items += 5`.

## `MVector.pop`

```nanyx fragment
def MVector.pop: [Memory] MVector(a) -> #some(a) | #empty
```

Takes the last element of `items` off it, or `#empty` when it has none.

## `MVector.last`

```nanyx fragment
def MVector.last: [Memory] MVector(a) -> #some(a) | #empty
```

The last element of `items`, left where it is, or `#empty` when it has none.

## `MVector.clear`

```nanyx fragment
def MVector.clear: [Memory] MVector(a) -> ()
```

Takes every element off `items`, letting go of the array they were in.

## `MVector.at`

```nanyx fragment
def MVector.at: [Memory] MVector(a), int -> #some(a) | #notFound
```

The element of `items` at `index`, counting from 0, or `#notFound` when `index` is negative or
past the end. It takes the same time for any `index`.

## `MVector.set`

```nanyx fragment
def MVector.set: [Memory] MVector(a), int, a -> #ok | #outOfRange
```

Changes the element of `items` at `index`, counting from 0, to `value`: `#ok`, or `#outOfRange`
when `index` is negative or past the end, and `items` is left as it was.

## `MVector.swap`

```nanyx fragment
def MVector.swap: [Memory] MVector(a), int, int -> #ok | #outOfRange
```

Swaps the elements of `items` at `i` and `j`: `#ok`, or `#outOfRange` when either is negative or
past the end, and `items` is left as it was.

## `MVector.length`

```nanyx fragment
def MVector.length: [Memory] MVector(a) -> int
```

How many elements `items` holds.

## `MVector.isEmpty`

```nanyx fragment
def MVector.isEmpty: [Memory] MVector(a) -> bool
```

Whether `items` holds no elements.

## `MVector.fold`

```nanyx fragment
def MVector.fold: [Memory, c] MVector(a), b, ([c] (b, a) -> b) -> b
```

`step` applied to `initial` and the first element of `items`, then to that and the second, and
so on to the last. It reads the elements where they are, copying none.

## `MVector.reduce`

```nanyx fragment
def MVector.reduce: [Memory, c] MVector(a), ([c] (a, a) -> a) -> #some(a) | #empty
```

The elements of `xs` combined with `f`, in order, starting from the first: an `MVector` of `1`
to `5` reduced with `{ * }` is `#some(120)`, and an empty one, having no first element, gives
`#empty`. To start from another value, use [`MVector.fold`](#mvectorfold).

## `MVector.find`

```nanyx fragment
def MVector.find: [Memory, c] MVector(a), ([c] a -> bool) -> #some(a) | #notFound
```

The first element of `items` that `matches` holds for, or `#notFound`.

## `MVector.findIndex`

```nanyx fragment
def MVector.findIndex: [Memory, c] MVector(a), ([c] a -> bool) -> #some(int) | #notFound
```

The position of the first element of `items` that `matches` holds for, counting from 0, as
[`MVector.at`](#mvectorat) does, or `#notFound`.

## `MVector.selectOne`

```nanyx fragment
def MVector.selectOne: [Memory, c, d] MVector(a), ([c] a -> [d] seq(b)) -> #some(b) | #notFound
```

The first value `f` yields, running it on the elements of `items` in turn, or `#notFound` when
it yields none. `f` gives a lazy sequence, as `{ x -> seq { ... } }` does (see `Yield`), so this
stops at the first yield: `f` runs on no element after the one it yields for.

## `MVector.any`

```nanyx fragment
def MVector.any: [Memory, c] MVector(a), ([c] a -> bool) -> bool
```

Whether `test` holds for any element of `items` (so `false` for an empty vector).

## `MVector.all`

```nanyx fragment
def MVector.all: [Memory, c] MVector(a), ([c] a -> bool) -> bool
```

Whether `test` holds for every element of `items` (so `true` for an empty vector).

## `MVector.contains`

```nanyx fragment
def MVector.contains: [Memory, Eq(a)] MVector(a), a -> bool
```

Whether an element of `items` is equal to `x`. Elements are compared with `==`, by their
structure.

## `MVector.fill`

```nanyx fragment
def MVector.fill: [Memory] MVector(a), a -> ()
```

Sets every element of `items` to `value`, in place.

## `MVector.reverse`

```nanyx fragment
def MVector.reverse: [Memory] MVector(a) -> ()
```

Reverses the order of the elements of `items`, in place.

## `MVector.sortWith`

```nanyx fragment
def MVector.sortWith: [Memory, c] MVector(a), ([c] (a, a) -> #less | #equal | #greater) -> ()
```

Sorts the elements of `items` in the order `order` gives, in place: `order(x, y)` is `#less` when
`x` goes before `y`. The sort is stable, as [`MArray.sortWith`](mslice#marraysortwith) is.

## `MVector.sort`

```nanyx fragment
def MVector.sort: [Memory, Ord(a)] MVector(a) -> ()
```

Sorts the elements of `items` from least to greatest by their `Ord`, in place. The sort is
stable, as [`MVector.sortWith`](#mvectorsortwith) is.

## `MVector.sortBy`

```nanyx fragment
def MVector.sortBy: [Memory, Ord(b), c] MVector(a), ([c] a -> b) -> ()
```

Sorts the elements of `items` in ascending order of `key`, in place. The sort is stable: elements
with the same key keep their order.

## `MVector.toList`

```nanyx fragment
def MVector.toList: [Memory] MVector(a) -> list(a)
```

The elements of `items` now, in order, as a list, which later changes to `items` leave as it is.

## `MVector.toArray`

```nanyx fragment
def MVector.toArray: [Memory] MVector(a) -> array(a)
```

The elements of `items` now, in order, as an `Array`. When `items` isn't used afterwards, this
takes no time but to let go of the room it had to spare: the `Array` is the block the elements are
in. Otherwise it copies them, so that later changes to `items` leave the `Array` as it is.

## `MVector.toSeq`

```nanyx fragment
def MVector.toSeq: [Memory] MVector(a) -> seq(a)
```

The elements of `items` now, in order, as a sequence: changing `items` later doesn't change it.

## `MVector.begin`

```nanyx fragment
def MVector.begin: [Memory] MVector(a) -> list(a)
```

The elements of `items` as they are now, as [`MVector.toList`](#mvectortolist) gives them, where a walk of it
through its `Iterable` starts: a walk doesn't see what is changed after it starts.

## `MVector.step`

```nanyx fragment
def MVector.step: MVector(a), list(a) -> #next(a, list(a)) | #done
```

The first of the elements in `cursor` and the rest, or `#done` when there are none left. A
mutable vector is `Iterable` by [`MVector.begin`](#mvectorbegin) and it, with `Memory` as its `effect`, so a
`for` loop walks one.

## `MVector.loop`

```nanyx fragment
def MVector.loop: [Memory, k] MVector(a), ([k] a -> #continue | r) -> #done | r
```

`f` called on each element `items` holds now, in order, until it gives something other than
`#continue`, which is the result; `#done` when it reaches the end. Adding to `items` in `f`
doesn't change which elements it is called on.

<!-- End of the generated reference. -->
