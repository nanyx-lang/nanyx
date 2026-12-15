---
title: "prelude: intervals"
description: The values of an ordered type between two ends, and counting through them
order: 7.6
---

`Interval(a)` is the values of an ordered type between a start and an end: the numbers from 1 to 10, the instants of a
working day, the strings before `"m"`. It is in the [prelude](prelude), so no import is needed. Each end includes its
value, leaves it out, or is open, and an interval whose start is after its end is empty.

```nanyx
def day = Interval.between(Instant.epoch, Instant.epoch \shift(1d))

println(Interval.of(1, 10) \Interval.contains(10))
println(Interval.between(1, 10) \Interval.contains(10))
println(Interval.of(1, 10) \Interval.intersect(Interval.of(5, 20)))
println(day \Interval.length)
println(day \Interval.by(6 * 60min) \seq.toList \list.length)

for Interval.of(1, 3) | n -> println(n)
-- true
-- false
-- 5..10
-- #some(1d)
-- 4
-- 1
-- 2
-- 3
```

An interval of a type whose values come one after another, an `Enumerable` one such as `int` or `char`, is
[`Iterable`](prelude-sequences), so a `for` loop counts through it. One of any type a difference moves, an
[`Offset`](../language-guide/contexts#offseta) one such as `float` or `Instant`, is counted through in steps with
[`Interval.by`](#intervalby).

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `Bound`

```nanyx fragment
type Bound(a) = #including(a) | #excluding(a) | #open
```

One end of an [`Interval`](#interval): a value it includes, a value it leaves out, or none, at the start
of an interval that has no start or the end of one that has no end.

## `Interval`

```nanyx fragment
type Interval(a) = (start: Bound(a), end: Bound(a))
```

The values of an ordered type between a start and an end: the instants of a working day, the
numbers from 0 to 1, the versions from 2.0 up. Either end includes its value, leaves it out, or
is open, so that the interval goes on without end that way. One whose start is after its end is
empty, and contains nothing.

`Interval.of(1, 10)` includes both ends and `Interval.between(start, end)` leaves its end out,
so that intervals that meet, as an hour's and the next hour's do, share no value. An interval of a type whose values come one after another,
an `Enumerable` one such as `int` or `char`, can be counted through, as a `for` loop does;
one of any type that a difference moves, an `Offset` one, can be counted through in steps
with [`Interval.by`](#intervalby).

## `Interval.of`

```nanyx fragment
def Interval.of: [Ord(a)] a, a -> Interval(a)
```

The values from `first` to `last`, both included.

## `Interval.between`

```nanyx fragment
def Interval.between: [Ord(a)] a, a -> Interval(a)
```

The values from `first` up to `last`, which it leaves out, so that `between(a, b)` and
`between(b, c)` share no value. `between(a, a)` is empty.

## `Interval.from`

```nanyx fragment
def Interval.from: [Ord(a)] a -> Interval(a)
```

The values from `first` up, without end.

## `Interval.after`

```nanyx fragment
def Interval.after: [Ord(a)] a -> Interval(a)
```

The values after `x`, which it leaves out, without end.

## `Interval.before`

```nanyx fragment
def Interval.before: [Ord(a)] a -> Interval(a)
```

The values before `x`, which it leaves out, without start.

## `Interval.all`

```nanyx fragment
def Interval.all: Interval(a)
```

Every value, with neither start nor end: what [`Interval.intersect`](#intervalintersect) starts from.

## `Interval.contains`

```nanyx fragment
def Interval.contains: [Ord(a)] Interval(a), a -> bool
```

Whether `i` contains `x`: `(1..10) \contains(10)` is `true`, and
`(1..<10) \contains(10)` is `false`.

## `Interval.startsAfter`

```nanyx fragment
def Interval.startsAfter: [Ord(a)] Interval(a), a -> bool
```

Whether `i` starts after `x`, so that `x` is before every value it contains:
`Interval.after(5) \startsAfter(5)` is `true`.

## `Interval.endsBefore`

```nanyx fragment
def Interval.endsBefore: [Ord(a)] Interval(a), a -> bool
```

Whether `i` ends before `x`, so that `x` is after every value it contains:
`(1..<10) \endsBefore(10)` is `true`.

## `Interval.isEmpty`

```nanyx fragment
def Interval.isEmpty: [Ord(a)] Interval(a) -> bool
```

Whether `i` contains no value: its start is after its end, or at it with either left out. An
interval of a type with values between any two, such as `float`, is empty only then; one of
`int`s that leaves out both 1 and 2 is empty too, which this doesn't see.

## `Interval.intersect`

```nanyx fragment
def Interval.intersect: [Ord(a)] Interval(a), Interval(a) -> Interval(a)
```

The values both `i` and `j` contain: empty if they share none.
`(1..10) \intersect(5..20)` is `5..10`.

## `Interval.overlaps`

```nanyx fragment
def Interval.overlaps: [Ord(a)] Interval(a), Interval(a) -> bool
```

Whether `i` and `j` share a value.

## `Interval.hull`

```nanyx fragment
def Interval.hull: [Ord(a)] Interval(a), Interval(a) -> Interval(a)
```

The smallest interval that contains both `i` and `j`, and the values between them:
`(1..3) \hull(7..9)` is `1..9`. An empty one adds nothing.

## `Interval.clamp`

```nanyx fragment
def Interval.clamp: [Ord(a)] Interval(a), a -> a
```

`x` moved into `i`: the value at its start if `x` is before it, the value at its end if `x` is
after it, and `x` itself otherwise. An end that leaves out its value still moves `x` to it.

## `Interval.startIndexIn`

```nanyx fragment
def Interval.startIndexIn: Interval(int), int -> int
```

The first index `i` takes of a run of `length` values, as a slice reads it: the first it
includes, moved into `0` to `length`. `(2..<5) \startIndexIn(10)` is 2, `Interval.after(2)`'s is
3, and `(-5..3) \startIndexIn(10)` and `(12..) \startIndexIn(10)` are 0 and 10.

## `Interval.endIndexIn`

```nanyx fragment
def Interval.endIndexIn: Interval(int), int -> int
```

The index after the last one `i` takes of a run of `length` values, as a slice reads it, moved
into `0` to `length`: `(2..<5) \endIndexIn(10)` is 5, `(2..5) \endIndexIn(10)` 6 and
`(2..) \endIndexIn(4)` 4. With [`Interval.startIndexIn`](#intervalstartindexin), the indices from the start up to but
not including the end are the ones `i` takes; an end before the start takes none.

## `Interval.length`

```nanyx fragment
def Interval.length: [Sub(a, delta = b), Ord(a)] Interval(a) -> #some(b) | #unbounded
```

How far `i` reaches: its end less its start, `#unbounded` when either is open. An empty one's
is its start less its start, nothing. `(1..10) \length` is `#some(9)`, and an
interval of instants' length is a `Time`.

## `Interval.toString`

```nanyx fragment
def Interval.toString: [ToString(a), Ord(a)] Interval(a) -> string
```

`i` as a range writes it, `1..10`, `1..<10` or `1..`, each end written by `show`; any other as
its constructor writes it, `Interval(start = #excluding(1), end = #open)`.

## `Interval.shift`

```nanyx fragment
def Interval.shift: [Offset(a, delta = b), Ord(a)] Interval(a), b -> Interval(a)
```

`i` with both its ends moved by `d`: `(1..3) \shift(10)` is `11..13`.

## `Interval.toSeq`

```nanyx fragment
def Interval.toSeq: [Enumerable(a), Ord(a)] Interval(a) -> seq(a)
```

The values of `i`, from its start, each the `next` of the one before: `(1..5) \toSeq` is 1, 2,
3, 4 and 5. One with no end goes on to the last value of its type, without end if it has none,
and one with no start crashes, as it has no first value.

## `Interval.begin`

```nanyx fragment
def Interval.begin: [Enumerable(a), Ord(a)] Interval(a) -> #some(a) | #last
```

The first value of `i`, where a walk of it through its `Iterable` starts, or `#last` when its
start leaves out the last value of its type. One with no start crashes, as it has no first
value.

## `Interval.step`

```nanyx fragment
def Interval.step: [Enumerable(a), Ord(a)] Interval(a), #some(a) | #last -> #next(a, #some(a) | #last) | #done
```

The value in `cursor` and the `Enumerable` `next` of it, or `#done` past the end of `i` or
the last value of its type. An interval of an `Enumerable` type is `Iterable` by
[`Interval.begin`](#intervalbegin) and it, so a `for` loop counts through one.

## `Interval.loop`

```nanyx fragment
def Interval.loop: [Enumerable(a), k, Ord(a)] Interval(a), ([k] a -> #continue | r) -> #done | r
```

`f` called on each value of `i`, as [`Interval.toSeq`](#intervaltoseq) gives them, until it gives something
other than `#continue`, which is the result; `#done` when it reaches the end.

## `Interval.by`

```nanyx fragment
def Interval.by: [Offset(a, delta = b), Ord(a)] Interval(a), b -> seq(a)
```

The values of `i` in steps of `step` from its start: `day \by(15min)` is every quarter of an
hour of an interval of instants, `day`, and `(0.0..1.0) \by(0.1)` is eleven
floats. The `n`th value is the start moved by `step` taken `n` times, so floats don't drift, and
an interval with an end stops at the last value at or before it, without working out one past
it (`Offset`'s `stepsWithin`), so it doesn't overflow at the end of its type's range. A start
left out is stepped past. A step that doesn't move forward, NaN among them, crashes, as does an
interval with no start.

<!-- End of the generated reference. -->
