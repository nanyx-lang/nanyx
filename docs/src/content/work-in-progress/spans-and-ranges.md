---
title: "Proposal: Spans and ranges"
description: "One generic type for a stretch of any ordered values, with ranges as the spans you can count through"
order: 3
---

> **Status: proposed, not decided.** Nothing on this page is built, and whether to build it isn't settled. Its code is
> proposed.

The standard library will have one type for a stretch of ordered values, `Span(a)`: the instants between two times, the
numbers between 0 and 1, the versions from 2.0 up. It is generic over any type with an order, so the library needs no
type of its own for a window of time, as .NET has `TimeSpan` beside `DateTime` and Java has `Duration` and `Period`. A
`Span(Instant)` is that type, and what you'd expect of it works because `Instant` is ordered and can be subtracted.

A range, `1..10`, becomes a span you can count through. It is still iterable, so `for 1..10 | i ->` and the `seq`
functions keep working as they do today.

# What it needs of its type

Most of what you do with a span only compares its ends, so a span needs only `Ord`. It is a
[bounded type](../advanced/contexts#bounded-types):

```nanyx fragment
type [Ord(a)] Span(a) = (start: Bound(a), end: Bound(a))
```

It is a plain record, not a nominal type with constructors that check it: a span is made and taken apart like any
other record, and one whose start is after its end has a meaning rather than being refused (see the open questions).

That covers types a range can't: `float`, `Instant`, `string`, a version number. None of them has a sensible next value,
but all of them have an order, and "is this instant inside this window?" is the commonest question asked of a span.

| Operation | Needs |
| --- | --- |
| `contains`, `overlaps`, `intersect`, `hull` (the smallest span covering two), `clamp`, `isEmpty`, `isBefore`, `isAfter` | `Ord(a)` |
| `length`: the end less the start | `Diff(a)` |
| `shift` by an amount, `expand` by a margin | `Diff(a)` |
| Counting through it in steps, `span \by(15min)` | `Diff(a)` |
| Counting through it with no step written, as `for 1..10` does | `Enumerable(a)`, its `succ` |

## Points and differences

`length` and `shift` need a point type and a difference type that can differ: an `Instant` less an `Instant` is a
`Time`, an `int` less an `int` is an `int`, and a date less a date is a number of days. Mathematically the points are a
torsor over the differences. In Nanyx that is a context with an associated type:

```nanyx fragment
context Diff(a) = (
  delta: type
  between: a, a -> delta
  offset: a, delta -> a
)
```

A type gets an instance by attaching its members, as `Instant` already attaches `-` and `+` to a `Time`. Only the
operations that need it require it, so `Span(string)` exists and answers `contains`, but has no `length`.

# Open ends

Either end of a span can be left open:

```nanyx fragment
type Bound(a) = #at(a) | #open
```

- `Span.after(lastTuesday)` is every instant from last Tuesday on, with no end.
- `Span.before(deadline)` is every instant before the deadline.
- `Span.all` is everything, and is what `intersect` starts from.

The `Ord` operations take open ends in their stride: an open end is below or above every value. Those that need a
finite span, `length` and counting from the start of one with no start, are where the type can't say yes. They give a
result that says so, or exist only for a span whose ends are known (see the open questions).

A range can be open at its end, as `0..` is today, and counting through it goes on forever, so a `for` loop walks it in
step with something that ends, as it does now.

# Ranges

`a..b` makes a span, not a `seq`. A span is `Iterable` when its type is `Enumerable`, counting up from its start by
`succ`, so it still works wherever a sequence does:

- `for 1..10 | i ->` counts as it does today, and the compiler still compiles a range of `int`s written in place as a
  counting loop, making no span.
- `(1..10) \seq.map { * 2 }` reads it as a sequence.
- `(1..10) \contains(5)` is a question about the span, which a `seq` can't answer without walking it.

Counting through a span of a type with no `succ` takes a step: `Span.between(9am, 5pm) \by(15min)` is every quarter of
an hour of the working day, and `(0.0..1.0) \by(0.1)` is eleven floats. A step is a `Diff(a)`'s `delta`. The `n`th
value is the start offset by `n` steps, not the last value offset once more, so floats don't drift.

# Which ends are included

`1..10` includes 10, which is what counting wants. A span of instants wants the end left out: 9:00 to 10:00 and 10:00 to
11:00 then share no instant and tile a day, an empty span is one whose start is its end, and nobody needs the instant
just before 10:00, which doesn't exist. So the end is included or not per span:

- `a..b` includes both ends, as ranges do today.
- `a..<b`, or a name such as `Span.between(a, b)`, leaves `b` out.

The bound then says which it is, `#including(a) | #excluding(a) | #open`, and the `Ord` operations read it.

# Open questions

1. **The name.** `nanyx.analysis`, the official linter's package, exports a `Span` already, its place in the source, so
   a linter's author would have two. `Interval` is the mathematical name and has no clash; `Span` reads better for
   time. Renaming the analysis one, to `SourceSpan` as the compiler calls it, is the other way out.
2. **A start after the end.** Not refused: a nominal type with checking constructors would be more correct, and too
   much of a pain to use. So `10..1` means one of two things:
   - **It steps down.** Counting through it goes 10, 9, … 1, by a `pred` beside `succ` or a negative step. The `Ord`
     operations read it as the same values as `1..10`, so `contains` and `overlaps` don't care which way it runs.
   - **It is empty.** Counting through it gives nothing, and it contains nothing, as `seq.range` does today when `last`
     is less than `first`.
3. **Spans with an open start.** `length` of a half-open span, and counting through a span with no start, can't
   answer. Either they give a result that says so, or a span's type says which ends it has, so that they only exist
   for a closed one.
4. **An instance only for some element types.** `Span(a)` is `Iterable` only when `a` is `Enumerable`. Whether a
   synthesized instance can require a context of the type's argument, or `Span` attaches `next` with
   `[Enumerable(a)]` in its type, decides how that is written.
5. **`Diff` and `Sub`.** Whether `Diff` is a context of its own, or `Sub` grows an associated type for what `-` gives,
   so that `Instant - Instant` is a `Time` through the prelude's own operator.
6. **`..` syntax.** Whether `a..<b` is the form for a span that leaves its end out, and whether `..` in a pattern, as in
   `| 1..9 ->`, matches by `contains`.
7. **Cost.** A range written in place in a `for` loop has to stay a counting loop. A range passed around becomes a
   record of two bounds rather than a sequence, which is smaller, but each `seq` function then reads it through
   `Iterable`.

# Related

- [Ranges](../tour/ranges) today: `x..y` is a `seq(a)` of an `Enumerable` and `Ord` type.
- [Bounded type parameters](./bounded-type-parameters), which `Span(a)`'s `Ord` bound is.
- [Units of measure](../advanced/units-of-measure): `Instant` and `Time`, the points and differences of time.
