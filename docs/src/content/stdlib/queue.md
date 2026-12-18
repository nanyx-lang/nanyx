---
title: queue
description: Immutable queues, first in, first out
order: 10.82
---

Import it from [`nanyx/collections`](collections), with `import nanyx/collections`. A `Queue` takes values in at the back with `enqueue` and gives them out at the front with `dequeue`, each in constant time averaged over all the calls, and each gives back a new queue, leaving the one it was given as it was.

```nanyx
import nanyx/collections

def waiting = Queue["ada", "bob"] \enqueue("cy")

match Queue.dequeue(waiting)
  | #some(next, rest) -> println("{next} {Queue.toList(rest)}") -- ada [bob, cy]
  | #empty -> println("nobody")
```
# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Immutable queues: first in, first out.

A `Queue(a)` takes values in at the back with [`Queue.enqueue`](#queueenqueue) and gives them out at the front
with [`Queue.dequeue`](#queuedequeue). It holds two lists, the front in order and the back reversed: `enqueue`
puts a value on the back list, and `dequeue` takes one off the front list, reversing the back list
into it when it runs out. Each value is moved once, so both take constant time averaged over all
the calls. Nothing about a queue changes once it is made: each gives back a new queue, and the old
one still holds what it held.

Two queues are `==` when they hold equal values in the same order, however each splits them
between its two lists, and [`Queue.hash`](#queuehash) agrees. [`Queue.toString`](#queuetostring) writes one as
`Queue[1, 2, 3]`, the front first.

Each function is attached to `Queue`, so with `import nanyx/collections` it is called as
`Queue.enqueue(q, 5)`, or as `q \enqueue(5)`. A literal makes one, the first value at the front:
`Queue[1, 2, 3]`, or `[1, 2, 3]` where a queue is expected.

## `Queue`

```nanyx fragment
type Queue(a) = protected (front: list(a), back: list(a), length: int)
```

## `Queue.empty`

```nanyx fragment
def Queue.empty: Queue(a)
```

The queue with nothing in it.

## `Queue.fromList`

```nanyx fragment
def Queue.fromList: list(a) -> Queue(a)
```

A queue holding `xs`, the first of them at the front.

## `Queue.fromArray`

```nanyx fragment
def Queue.fromArray: array(a) -> Queue(a)
```

A queue holding `xs`, the first of them at the front. What a literal builds a queue with,
`Queue[1, 2, 3]`, or `[1, 2, 3]` where a queue is expected.

## `Queue.fromSeq`

```nanyx fragment
def Queue.fromSeq: [c] ([c] seq(a)) -> Queue(a)
```

A queue holding the elements of `s`, pulled now, the first of them at the front. It requires the
contexts the sequence's steps do.

## `Queue.build`

```nanyx fragment
def Queue.build: [c] ([c, Emit(a)] () -> ()) -> Queue(a)
```

A queue of what `block` emits, through `Emit`, the first at the front. The same as
`list.build(block) \Queue.fromList`.

## `Queue.enqueue`

```nanyx fragment
def Queue.enqueue: Queue(a), a -> Queue(a)
```

`queue` with `value` at the back of it.

## `Queue.dequeue`

```nanyx fragment
def Queue.dequeue: Queue(a) -> #some(a, Queue(a)) | #empty
```

The value at the front of `queue` and the queue behind it, or `#empty` when it is empty.

## `Queue.peek`

```nanyx fragment
def Queue.peek: Queue(a) -> #some(a) | #empty
```

The value at the front of `queue`, or `#empty` when it is empty.

## `Queue.isEmpty`

```nanyx fragment
def Queue.isEmpty: Queue(a) -> bool
```

Whether `queue` has nothing in it.

## `Queue.length`

```nanyx fragment
def Queue.length: Queue(a) -> int
```

How many values are in `queue`.

## `Queue.toSeq`

```nanyx fragment
def Queue.toSeq: Queue(a) -> seq(a)
```

The values in `queue`, the front one first, as a sequence.

## `Queue.begin`

```nanyx fragment
def Queue.begin: Queue(a) -> (list(a), list(a))
```

The front of `queue` and its back, where a walk of it through its `Iterable` starts.

## `Queue.step`

```nanyx fragment
def Queue.step: Queue(a), (list(a), list(a)) -> #next(a, (list(a), list(a))) | #done
```

The next value of the front in `cursor`, or of the back once the front is walked, and the front
and back still to walk, or `#done` when both are. A queue is `Iterable` by [`Queue.begin`](#queuebegin) and
it, so a `for` loop walks one from the front.

## `Queue.loop`

```nanyx fragment
def Queue.loop: [k] Queue(a), ([k] a -> #continue | r) -> #done | r
```

`f` called on each value in `queue`, the front one first, until it gives something other than
`#continue`, which is the result; `#done` when it reaches the back.

## `Queue.toList`

```nanyx fragment
def Queue.toList: Queue(a) -> list(a)
```

The values in `queue`, the front one first.

## `Queue.reduce`

```nanyx fragment
def Queue.reduce: [c] Queue(a), ([c] (a, a) -> a) -> #some(a) | #empty
```

The elements of `q`, from the front, combined with `f`, in order, starting from the first: a
queue of `1` to `5` reduced with `{ * }` is `#some(120)`, and an empty one, having no first
element, gives `#empty`. To start from another value, use [`list.fold`](prelude-lists#listfold).

## `` Queue.`==` ``

```nanyx fragment
def Queue.`==`: [Eq(a)] Queue(a), Queue(a) -> bool
```

Whether `p` and `q` hold equal values in the same order.

## `Queue.hash`

```nanyx fragment
def Queue.hash: [Hash(a)] Queue(a) -> int
```

The hash of the values in `queue`, in order: the same for any two queues `==` finds equal.

## `Queue.toString`

```nanyx fragment
def Queue.toString: [ToString(a)] Queue(a) -> string
```

`queue` as its literal is written, the front first: `Queue[1, 2, 3]`, and `Queue[]` when it is
empty.

<!-- End of the generated reference. -->