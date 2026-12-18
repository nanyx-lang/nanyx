---
title: priorityqueue
description: Immutable priority queues, the smallest priority first
order: 10.83
---

Import it from [`nanyx/collections`](collections), with `import nanyx/collections`. A `PriorityQueue` holds values, each with a priority, and gives back the one with the smallest priority first: `push` and `merge` take constant time, and `pop` time that grows with the log of the size. Each gives back a new queue, leaving the one it was given as it was.

```nanyx
import nanyx/collections

def jobs = PriorityQueue[3 => "deploy", 1 => "build"] \push(2, "test")

match PriorityQueue.pop(jobs)
  | #some(_, next, rest) -> println("{next} {rest}") -- build PriorityQueue[2 => test, 3 => deploy]
  | #empty -> println("nothing to do")
```
# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Immutable priority queues: the value with the smallest priority first.

A `PriorityQueue(p, v)` holds values, each with a priority, and gives back the one whose priority
is smallest first, as a scheduler, a simulation's events or Dijkstra's shortest paths need. The
priorities need an order, `Ord`; the values need nothing. [`PriorityQueue.push`](#priorityqueuepush) adds a value and
[`PriorityQueue.merge`](#priorityqueuemerge) joins two queues, each in constant time, and [`PriorityQueue.pop`](#priorityqueuepop) takes the
first value off in time that grows with the log of the size, averaged over all the calls.
Values whose priorities are equal come out in an order that is not specified.

To take the largest first, give each value its priority negated, `push(q, -size, job)`. A value
whose own order is its priority is pushed as its own priority: `push(q, word, word)`.

It is a pairing heap: a tree whose root has the smallest priority, and whose children are
smaller heaps. Nothing about a queue changes once it is made: each function gives back a new
queue, which shares the trees it didn't change with the one it was made from, and the old one
still holds what it held.

Two queues are `==` when they hold the same values with the same priorities, however they were
built, and [`PriorityQueue.hash`](#priorityqueuehash) agrees. [`PriorityQueue.toString`](#priorityqueuetostring) writes one as its entries,
the first first: `PriorityQueue[1 => "a", 2 => "b"]`.

Each function is attached to `PriorityQueue`, so with `import nanyx/collections` it is called as
`PriorityQueue.push(q, 3, "c")`, or as `q \push(3, "c")`. A literal of `priority => value`
entries makes one: `PriorityQueue[2 => "b", 1 => "a"]`.

## `PriorityQueue`

```nanyx fragment
type PriorityQueue(p, v) = protected (heap: Heap(p, v), length: int)
```

## `PriorityQueue.empty`

```nanyx fragment
def PriorityQueue.empty: PriorityQueue(p, v)
```

The queue with nothing in it.

## `PriorityQueue.fromList`

```nanyx fragment
def PriorityQueue.fromList: [Ord(p)] list((p, v)) -> PriorityQueue(p, v)
```

A queue holding `entries`, each a priority and its value.

## `PriorityQueue.fromArray`

```nanyx fragment
def PriorityQueue.fromArray: [Ord(p)] array((p, v)) -> PriorityQueue(p, v)
```

A queue holding `entries`, each a priority and its value. What a literal builds a queue with,
`PriorityQueue[2 => "b", 1 => "a"]`.

## `PriorityQueue.fromSeq`

```nanyx fragment
def PriorityQueue.fromSeq: [Ord(p), c] ([c] seq((p, v))) -> PriorityQueue(p, v)
```

A queue holding the entries of `s`, each a priority and its value, pulled now. It requires the
contexts the sequence's steps do.

## `PriorityQueue.build`

```nanyx fragment
def PriorityQueue.build: [Ord(p), c] ([c, Emit((p, v))] () -> ()) -> PriorityQueue(p, v)
```

A queue of the entries `block` emits, through `Emit`, each a priority and its value. The same
as `list.build(block) \PriorityQueue.fromList`.

## `PriorityQueue.push`

```nanyx fragment
def PriorityQueue.push: [Ord(p)] PriorityQueue(p, v), p, v -> PriorityQueue(p, v)
```

`queue` with `value` in it at `priority`, in constant time: `PriorityQueue.empty \push(2, "b")
\push(1, "a")` gives `"a"` first.

## `PriorityQueue.pop`

```nanyx fragment
def PriorityQueue.pop: [Ord(p)] PriorityQueue(p, v) -> #some(p, v, PriorityQueue(p, v)) | #empty
```

The value with the smallest priority in `queue`, its priority, and the queue of the rest, or
`#empty` when it is empty. It takes time that grows with the log of the size, averaged over all
the calls: `PriorityQueue[2 => "b", 1 => "a"] \pop` is `#some(1, "a", PriorityQueue[2 => "b"])`.

## `PriorityQueue.peek`

```nanyx fragment
def PriorityQueue.peek: PriorityQueue(p, v) -> #some(p, v) | #empty
```

The priority and value that [`PriorityQueue.pop`](#priorityqueuepop) would take off `queue`, in constant time, or
`#empty` when it is empty.

## `PriorityQueue.merge`

```nanyx fragment
def PriorityQueue.merge: [Ord(p)] PriorityQueue(p, v), PriorityQueue(p, v) -> PriorityQueue(p, v)
```

One queue holding the entries of both `a` and `b`, in constant time.

## `PriorityQueue.isEmpty`

```nanyx fragment
def PriorityQueue.isEmpty: PriorityQueue(p, v) -> bool
```

Whether `queue` has nothing in it.

## `PriorityQueue.length`

```nanyx fragment
def PriorityQueue.length: PriorityQueue(p, v) -> int
```

How many values are in `queue`.

## `PriorityQueue.toList`

```nanyx fragment
def PriorityQueue.toList: [Ord(p)] PriorityQueue(p, v) -> list((p, v))
```

The entries of `queue`, each a priority and its value, the smallest priority first. It takes
each off in turn, so it takes time that grows with the size times its log.

## `PriorityQueue.toSeq`

```nanyx fragment
def PriorityQueue.toSeq: [Ord(p)] PriorityQueue(p, v) -> seq((p, v))
```

The entries of `queue`, each a priority and its value, the smallest priority first, as a
sequence.

## `PriorityQueue.begin`

```nanyx fragment
def PriorityQueue.begin: PriorityQueue(p, v) -> PriorityQueue(p, v)
```

`queue` itself, where a walk of it through its `Iterable` starts: its cursor is the queue
still to take off.

## `PriorityQueue.step`

```nanyx fragment
def PriorityQueue.step: [Ord(p)] PriorityQueue(p, v), PriorityQueue(p, v) -> #next((p, v), PriorityQueue(p, v)) | #done
```

The entry with the smallest priority in `cursor`, its priority and value, and the queue of the
rest, or `#done` when it is empty, as [`PriorityQueue.pop`](#priorityqueuepop) takes them off. A queue is
`Iterable` by [`PriorityQueue.begin`](#priorityqueuebegin) and it, so a `for` loop walks one.

## `PriorityQueue.loop`

```nanyx fragment
def PriorityQueue.loop: [Ord(p), c] PriorityQueue(p, v), ([c] (p, v) -> #continue | r) -> #done | r
```

`f` called on each priority and its value in `queue`, the smallest priority first, until it gives
something other than `#continue`, which is the result; `#done` when it reaches the end. Each
entry is taken off as it is reached, so a loop that stops early pays only for what it read.

## `` PriorityQueue.`==` ``

```nanyx fragment
def PriorityQueue.`==`: [Ord(p), Eq(p), Eq(v)] PriorityQueue(p, v), PriorityQueue(p, v) -> bool
```

Whether `a` and `b` hold the same values with the same priorities, however they were built.
Values of equal priority may be in either order.

## `PriorityQueue.hash`

```nanyx fragment
def PriorityQueue.hash: [Ord(p), Hash(p), Hash(v)] PriorityQueue(p, v) -> int
```

The hash of the entries in `queue`: the same for any two queues `==` finds equal.

## `PriorityQueue.toString`

```nanyx fragment
def PriorityQueue.toString: [Ord(p), ToString(p), ToString(v)] PriorityQueue(p, v) -> string
```

`queue` as its literal is written, the smallest priority first: `PriorityQueue[1 => "a",
2 => "b"]`, and `PriorityQueue[=>]` when it is empty.

<!-- End of the generated reference. -->
