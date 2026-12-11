---
title: "prelude: arrays"
description: Reading an element of an array, which calling the array does
order: 8.5
---

The part of an array's functions that is in the [prelude](prelude), so no import is needed: what calling an array reads, `xs(i)`. The rest of them are in [`array`](array), imported from [`nanyx/collections`](collections).

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `array.at`

```nanyx fragment
def array.at: array(a), int -> #some(a) | #notFound
```

The element of `xs` at `index`, counting from 0, or `#notFound` when `index` is negative or past
the end. Calling the array, `xs(index)`, is the same.

## `array.fromArray`

```nanyx fragment
def array.fromArray: array(a) -> array(a)
```

`xs` itself. What a literal builds an array with, `Array[1, 2]`, or `[1, 2]` where an array is
expected.

## `list.fromArray`

```nanyx fragment
def list.fromArray: array(a) -> list(a)
```

The elements of `xs`, in order. What a literal builds a list with where it is written
`List[...]`.

## `array.toSeq`

```nanyx fragment
def array.toSeq: array(a) -> seq(a)
```

The elements of `xs`, in order, each read when the sequence is pulled.

## `array.begin`

```nanyx fragment
def array.begin: array(a) -> int
```

`0`, the index where a walk of `xs` through its `Iterable` starts.

## `array.step`

```nanyx fragment
def array.step: array(a), int -> #next(a, int) | #done
```

The element of `xs` at the index `at` and the index after it, or `#done` past the end. An array
is `Iterable` by [`array.begin`](#arraybegin) and it, so a `for` loop walks one.

## `array.loop`

```nanyx fragment
def array.loop: [k] array(a), ([k] a -> #continue | r) -> #done | r
```

`f` called on each element of `xs`, in order, until it gives something other than `#continue`,
which is the result; `#done` when it reaches the end.

## `FromArray`

```nanyx fragment
context FromArray(c) = (
  item: type
  fromArray: array(item) -> c
)
```

What can be built from an array of `item`s: a value of type `c` that a square-bracket literal
can be. A function generic in its collection requires it to build one, so its literals build
whichever type it is called at: `def pair: [FromArray(c)] item, item -> c = { x, y -> [x, y] }`.
A type gets it by attaching `fromArray`, whose type fixes `item`: `Set.fromArray: [Eq(a),
Hash(a)] array(a) -> Set(a)` makes the `item` of a `Set(int)` an `int`, and a map's `item` is
its entries, `(k, v)`. A literal of a type that is not a variable calls its `fromArray` itself.

<!-- End of the generated reference. -->
