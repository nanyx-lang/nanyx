---
title: deque
description: Immutable double-ended queues, values in and out at either end
order: 10.825
---

Import it from [`nanyx/collections`](collections), with `import nanyx/collections`. A `Deque` takes values in and gives them out at either end, with `pushFront`, `pushBack`, `popFront` and `popBack`, each in constant time averaged over all the calls, and each gives back a new deque, leaving the one it was given as it was.

```nanyx
import nanyx/collections

def recent = Deque["b", "c"] \pushFront("a") \pushBack("d")

match Deque.popBack(recent)
  | #some(newest, rest) -> println("{newest} {rest}") -- d Deque[a, b, c]
  | #empty -> println("nothing")
```
# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Immutable double-ended queues: values put in and taken out at either end.

A `Deque(a)` holds values in a row, and [`Deque.pushFront`](#dequepushfront), [`Deque.pushBack`](#dequepushback),
[`Deque.popFront`](#dequepopfront) and [`Deque.popBack`](#dequepopback) add and take them at either end, as a work-stealing
scheduler, a sliding window or an undo history with a limit needs. It holds two lists, the front
in order and the back reversed, as a [`Queue`](queue) does. A pop from an end whose list has run
out moves half of the other list over, so each value is moved only a few times, and each of the
four takes constant time averaged over all the calls. Nothing about a deque changes once it is
made: each gives back a new deque, and the old one still holds what it held.

Two deques are `==` when they hold equal values in the same order, however each splits them
between its two lists, and [`Deque.hash`](#dequehash) agrees. [`Deque.toString`](#dequetostring) writes one as
`Deque[1, 2, 3]`, the front first.

Each function is attached to `Deque`, so with `import nanyx/collections` it is called as
`Deque.pushBack(d, 5)`, or as `d \pushBack(5)`. A literal makes one, the first value at the front:
`Deque[1, 2, 3]`, or `[1, 2, 3]` where a deque is expected.

## `Deque`

```nanyx fragment
type Deque(a) = protected (front: list(a), back: list(a), length: int)
```

## `Deque.empty`

```nanyx fragment
def Deque.empty: Deque(a)
```

The deque with nothing in it.

## `Deque.fromList`

```nanyx fragment
def Deque.fromList: list(a) -> Deque(a)
```

A deque holding `xs`, the first of them at the front.

## `Deque.fromArray`

```nanyx fragment
def Deque.fromArray: array(a) -> Deque(a)
```

A deque holding `xs`, the first of them at the front. What a literal builds a deque with,
`Deque[1, 2, 3]`, or `[1, 2, 3]` where a deque is expected.

## `Deque.fromSeq`

```nanyx fragment
def Deque.fromSeq: [c] ([c] seq(a)) -> Deque(a)
```

A deque holding the elements of `s`, pulled now, the first of them at the front. It requires the
contexts the sequence's steps do.

## `Deque.build`

```nanyx fragment
def Deque.build: [c] ([c, Emit(a)] () -> ()) -> Deque(a)
```

A deque of what `block` emits, through `Emit`, the first at the front. The same as
`list.build(block) \Deque.fromList`.

## `Deque.pushFront`

```nanyx fragment
def Deque.pushFront: Deque(a), a -> Deque(a)
```

`deque` with `value` at the front of it.

## `Deque.pushBack`

```nanyx fragment
def Deque.pushBack: Deque(a), a -> Deque(a)
```

`deque` with `value` at the back of it.

## `Deque.popFront`

```nanyx fragment
def Deque.popFront: Deque(a) -> #some(a, Deque(a)) | #empty
```

The value at the front of `deque` and the deque behind it, or `#empty` when it is empty.

## `Deque.popBack`

```nanyx fragment
def Deque.popBack: Deque(a) -> #some(a, Deque(a)) | #empty
```

The value at the back of `deque` and the deque in front of it, or `#empty` when it is empty.

## `Deque.peekFront`

```nanyx fragment
def Deque.peekFront: Deque(a) -> #some(a) | #empty
```

The value at the front of `deque`, or `#empty` when it is empty. It reads it where it is, from
the end of the back list when the front list has run out.

## `Deque.peekBack`

```nanyx fragment
def Deque.peekBack: Deque(a) -> #some(a) | #empty
```

The value at the back of `deque`, or `#empty` when it is empty.

## `Deque.isEmpty`

```nanyx fragment
def Deque.isEmpty: Deque(a) -> bool
```

Whether `deque` has nothing in it.

## `Deque.length`

```nanyx fragment
def Deque.length: Deque(a) -> int
```

How many values are in `deque`.

## `Deque.toList`

```nanyx fragment
def Deque.toList: Deque(a) -> list(a)
```

The values in `deque`, the front one first.

## `Deque.toSeq`

```nanyx fragment
def Deque.toSeq: Deque(a) -> seq(a)
```

The values in `deque`, the front one first, as a sequence.

## `Deque.begin`

```nanyx fragment
def Deque.begin: Deque(a) -> (list(a), list(a))
```

The front of `deque` and its back, where a walk of it through its `Iterable` starts.

## `Deque.step`

```nanyx fragment
def Deque.step: Deque(a), (list(a), list(a)) -> #next(a, (list(a), list(a))) | #done
```

The next value of the front in `cursor`, or of the back once the front is walked, and the front
and back still to walk, or `#done` when both are. A deque is `Iterable` by [`Deque.begin`](#dequebegin) and
it, so a `for` loop walks one from the front.

## `Deque.loop`

```nanyx fragment
def Deque.loop: [k] Deque(a), ([k] a -> #continue | r) -> #done | r
```

`f` called on each value in `deque`, the front one first, until it gives something other than
`#continue`, which is the result; `#done` when it reaches the back.

## `Deque.reduce`

```nanyx fragment
def Deque.reduce: [c] Deque(a), ([c] (a, a) -> a) -> #some(a) | #empty
```

The elements of `d`, from the front, combined with `f`, in order, starting from the first: a
deque of `1` to `5` reduced with `{ * }` is `#some(120)`, and an empty one, having no first
element, gives `#empty`. To start from another value, use [`list.fold`](prelude-lists#listfold).

## `` Deque.`==` ``

```nanyx fragment
def Deque.`==`: [Eq(a)] Deque(a), Deque(a) -> bool
```

Whether `p` and `q` hold equal values in the same order.

## `Deque.hash`

```nanyx fragment
def Deque.hash: [Hash(a)] Deque(a) -> int
```

The hash of the values in `deque`, in order: the same for any two deques `==` finds equal.

## `Deque.toString`

```nanyx fragment
def Deque.toString: [ToString(a)] Deque(a) -> string
```

`deque` as its literal is written, the front first: `Deque[1, 2, 3]`, and `Deque[]` when it is
empty.

<!-- End of the generated reference. -->
