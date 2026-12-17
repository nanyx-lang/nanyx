---
title: mstack
description: Mutable stacks, last in, first out
order: 10.7
---

Import it from [`nanyx/collections.mutable`](collections-mutable), with `import nanyx/collections.mutable`. Reach for an `MStack` to keep a stack inside a `memory` block: `push` and `pop` change it in place, each in constant time. Like an [`MRef`](mref), it belongs to the block it was made in, and can't leave it.

```nanyx
import nanyx/collections.mutable

def top = memory {
  def stack = MStack.empty()
  stack \push(5.0)
  stack \push(6.0)
  def popped = stack \pop -- #some(6.0)
  stack \peek -- #some(5.0)
}
```

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Mutable stacks: last in, first out, changed in place.

An `MStack(a)` is a stack that [`MStack.push`](#mstackpush) and [`MStack.pop`](#mstackpop) change in place, each in
constant time. It holds its elements in an [`MRef`](mref), so it belongs to the `memory` block it
was made in: every operation requires that block's `Memory`, and the stack can't leave the block.

Each function is attached to `MStack`, so with `import nanyx/collections.mutable` it is called as
`MStack.push(stack, 5)`, or as `stack \push(5)`. For an immutable stack, which needs no `memory`
block, see [`Stack`](stack).

## `MStack`

```nanyx fragment
type MStack(a) = [Memory] private MRef(list(a))
```

## `MStack.empty`

```nanyx fragment
def MStack.empty: [Memory] () -> MStack(a)
```

A new stack with nothing on it.

## `MStack.fromList`

```nanyx fragment
def MStack.fromList: [Memory] list(a) -> MStack(a)
```

A new stack holding `xs`, the first of them on top.

## `MStack.fromArray`

```nanyx fragment
def MStack.fromArray: [Memory] array(a) -> MStack(a)
```

A new stack holding `xs`, the first of them on top. What a literal builds a stack with,
`MStack[1, 2, 3]`, or `[1, 2, 3]` where a stack is expected.

## `MStack.push`

```nanyx fragment
def MStack.push: [Memory] MStack(a), a -> ()
```

Puts `value` on top of `stack`.

## `MStack.pop`

```nanyx fragment
def MStack.pop: [Memory] MStack(a) -> #some(a) | #empty
```

Takes the value on top of `stack` off it, or `#empty` when it is empty.

## `MStack.peek`

```nanyx fragment
def MStack.peek: [Memory] MStack(a) -> #some(a) | #empty
```

The value on top of `stack`, left where it is, or `#empty` when it is empty.

## `MStack.isEmpty`

```nanyx fragment
def MStack.isEmpty: [Memory] MStack(a) -> bool
```

Whether `stack` has nothing on it.

## `MStack.length`

```nanyx fragment
def MStack.length: [Memory] MStack(a) -> int
```

How many values are on `stack`.

## `MStack.fold`

```nanyx fragment
def MStack.fold: [Memory, c] MStack(a), b, ([c] (b, a) -> b) -> b
```

`step` applied to `initial` and the value on top of `stack`, then to that and the one under it,
and so on to the bottom. It walks the stack where it is, copying nothing.

## `MStack.find`

```nanyx fragment
def MStack.find: [Memory, c] MStack(a), ([c] a -> bool) -> #some(a) | #notFound
```

The first value on `stack`, from the top, that `matches` holds for, or `#notFound`.

## `MStack.findIndex`

```nanyx fragment
def MStack.findIndex: [Memory, c] MStack(a), ([c] a -> bool) -> #some(int) | #notFound
```

How far down `stack` the first value that `matches` holds for is, the top one being 0, or
`#notFound`.

## `MStack.selectOne`

```nanyx fragment
def MStack.selectOne: [Memory, c, d] MStack(a), ([c] a -> [d] seq(b)) -> #some(b) | #notFound
```

The first value `f` yields, running it on the values on `stack` from the top down, or
`#notFound` when it yields none. `f` gives a lazy sequence, as `{ x -> seq { ... } }` does (see
`Yield`), so this stops at the first yield: `f` runs on no value after the one it yields for.

## `MStack.any`

```nanyx fragment
def MStack.any: [Memory, c] MStack(a), ([c] a -> bool) -> bool
```

Whether `test` holds for any value on `stack` (so `false` for an empty stack).

## `MStack.all`

```nanyx fragment
def MStack.all: [Memory, c] MStack(a), ([c] a -> bool) -> bool
```

Whether `test` holds for every value on `stack` (so `true` for an empty stack).

## `MStack.contains`

```nanyx fragment
def MStack.contains: [Memory, Eq(a)] MStack(a), a -> bool
```

Whether a value on `stack` is equal to `x`. Values are compared with `==`, by their structure.

## `MStack.fill`

```nanyx fragment
def MStack.fill: [Memory] MStack(a), a -> ()
```

Sets every value on `stack` to `value`, leaving as many on it.

## `MStack.reverse`

```nanyx fragment
def MStack.reverse: [Memory] MStack(a) -> ()
```

Reverses the order of the values on `stack`, so that the bottom one is on top.

## `MStack.sortWith`

```nanyx fragment
def MStack.sortWith: [Memory, c] MStack(a), ([c] (a, a) -> #less | #equal | #greater) -> ()
```

Sorts the values on `stack` in the order `order` gives, the first of them on top: `order(x, y)`
is `#less` when `x` goes above `y`. The sort is stable, [`MArray.sortWith`](mslice#marraysortwith)'s merge sort.

## `MStack.sort`

```nanyx fragment
def MStack.sort: [Memory, Ord(a)] MStack(a) -> ()
```

Sorts the values on `stack` by their `Ord`, the least on top. The sort is stable, as
[`MStack.sortWith`](#mstacksortwith) is.

## `MStack.sortBy`

```nanyx fragment
def MStack.sortBy: [Memory, Ord(b), c] MStack(a), ([c] a -> b) -> ()
```

Sorts the values on `stack` in ascending order of `key`, the least on top. The sort is stable:
values with the same key keep their order.

## `MStack.toSeq`

```nanyx fragment
def MStack.toSeq: [Memory] MStack(a) -> seq(a)
```

The values on `stack` now, the top one first, as a sequence: pushing or popping later doesn't
change it.

## `MStack.begin`

```nanyx fragment
def MStack.begin: [Memory] MStack(a) -> list(a)
```

The elements of `stack` as they are now, as [`MStack.toList`](#mstacktolist) gives them, where a walk of it
through its `Iterable` starts: a walk doesn't see what is changed after it starts.

## `MStack.step`

```nanyx fragment
def MStack.step: MStack(a), list(a) -> #next(a, list(a)) | #done
```

The first of the elements in `cursor` and the rest, or `#done` when there are none left. A
mutable stack is `Iterable` by [`MStack.begin`](#mstackbegin) and it, with `Memory` as its `effect`, so a
`for` loop walks one.

## `MStack.loop`

```nanyx fragment
def MStack.loop: [Memory, k] MStack(a), ([k] a -> #continue | r) -> #done | r
```

`f` called on each value on `stack` now, the top one first, until it gives something other than
`#continue`, which is the result; `#done` when it reaches the bottom. Pushing or popping in `f`
doesn't change which values it is called on.

## `MStack.toList`

```nanyx fragment
def MStack.toList: [Memory] MStack(a) -> list(a)
```

The values on `stack`, the top one first.

<!-- End of the generated reference. -->
