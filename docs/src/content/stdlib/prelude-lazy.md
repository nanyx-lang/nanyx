---
title: "prelude: lazy values"
description: Lazy(a), a pure value worked out the first time it is read, and kept
order: 7.7
---

`Lazy(a)` holds a value that is worked out the first time it is read and kept after that: an index that may never be
looked up, a table that is costly to build and seldom read. It is in the [prelude](prelude), so no import is needed.
The function it is made with is pure, so making or reading one needs no context, not even `Memory`. Here the list is
built once, at the first read, and the second read gives it back.

```nanyx
def squares = lazy { [1, 2, 3] \list.map { n -> n * n } }

println(squares \Lazy.value)
println(squares \Lazy.value \list.sum)
```

The design, and what is still to come, is on [Lazy values](../work-in-progress/lazy-values).

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `Lazy`

```nanyx fragment
type Lazy(a) = private lazycell(#pending(() -> a) | #ready(a))
```

A value worked out the first time it is read, and kept: an index that may never be looked
up, a table that is costly to build and seldom read. [`lazy`](#lazy-1) takes a function and doesn't
call it. The first [`Lazy.value`](#lazyvalue) calls it, and every later read gives back what it gave.

The function is pure: it requires no contexts. So nothing a program does can tell whether a
lazy value has been read, and making or reading one needs no `Memory`, though the value is
kept in place. A `memory` block inside the function is fine, since it gives back a pure value.
A `dbg` in the function prints at the first read, as one in a top-level value does.

A lazy value has no `==`, order, hash or `toString`, since each would have to read it: read it
with [`Lazy.value`](#lazyvalue) first.

## `lazy`

```nanyx fragment
def lazy: (() -> a) -> Lazy(a)
```

A lazy value whose value is what `work` gives back. `work` is not called until the value is
first read. Written with a trailing lambda, `lazy { e }`, the braces mark what is put off.

```nanyx test
def squares = lazy { [1, 2, 3] \list.map { n -> n * n } }
assert(Lazy.value(squares) == [1, 4, 9])
assert(Lazy.value(squares) == [1, 4, 9])
```

## `Lazy.ready`

```nanyx fragment
def Lazy.ready: a -> Lazy(a)
```

A lazy value already worked out, which reading gives back `value`: what [`lazy`](#lazy-1) of a
function that gives `value` is once it has been read, without the function.

```nanyx test
assert(Lazy.value(Lazy.ready("done")) == "done")
```

## `Lazy.value`

```nanyx fragment
def Lazy.value: Lazy(a) -> a
```

The value of a lazy value. The first read calls the function [`lazy`](#lazy-1) was given and keeps
what it gives back; every later read gives that back without calling it. A function that
crashes leaves the value unread, so the next read calls it again.

```nanyx test
def total = lazy { list.sum([1, 2, 3, 4]) }
assert(total \Lazy.value == 10)
```

<!-- End of the generated reference. -->
