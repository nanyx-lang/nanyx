---
title: "Intervals and ranges"
description: "One generic type for a stretch of any ordered values, with ranges as the intervals you can count through"
order: 3
---

> **Status: decided, mostly built.** The design below was settled on 2026-12-02. Its points and differences, the
> [`Interval` type](../stdlib/prelude-intervals), `..` and `..<` making one, collection literals and slicing are built
> ([Ranges](../tour/ranges)). What is left is lowering a `for` over an interval value to a counting loop
> ([#3627](https://github.com/nanyx-lang/nanyx/issues/3627)); [Open ideas](#open-ideas) is what is for later.

The standard library will have one type for a stretch of ordered values, `Interval(a)`: the instants between two times,
the numbers between 0 and 1, the versions from 2.0 up. It is generic over any type with an order, so the library needs
no type of its own for a window of time. A range, `1..10`, is an interval you can count through: there is no `Range`
type, and "range" stays the name of the `..` syntax.

**Decided 2026-12-02:** one type, named `Interval`. Ranges are not a second type: counting through an interval comes
from a context of its element type. The name has no clash: `nanyx.analysis` exports a `Span`, its place in the source,
and .NET's `TimeSpan` is a length of time, not a window.

# The type

Most of what you do with an interval only compares its ends, so it needs only `Ord`. It is a
[bounded type](../language-guide/contexts#bounded-types), and a plain record: it is made and taken apart like any other.

```nanyx fragment
type Bound(a) = #including(a) | #excluding(a) | #open

type [Ord(a)] Interval(a) = (start: Bound(a), end: Bound(a))
```

Either end can be included, left out or open, at the start as at the end. An open end is below or above every value.

| Operation | Needs |
| --- | --- |
| `contains`, `overlaps`, `intersect`, `hull` (the smallest interval covering two), `clamp`, `isEmpty` | `Ord(a)` |
| `length`: the end less the start | `Sub(a)`, with its `delta` |
| `shift` by an amount | `Offset(a)` |
| Counting through it in steps, `\by(15min)` | `Offset(a)` |
| Counting through it with no step written, as `for 1..10` does | `Enumerable(a)`, its `next` |

Those are the first operations to build. `union`, which gives a list, comes later.

**Decided 2026-12-02:** `length` is `#some(d) | #unbounded`, `#unbounded` when an end is open. An empty interval's length
is its start less its start, so it needs no `zero`.

# Writing one

- `a..b` includes both ends, as ranges do today.
- `a..<b` leaves the end out. 9:00..<10:00 and 10:00..<11:00 share no instant and tile a day, and `0..<n` counts `n`
  indices.
- `a..` has an open end.

There is no syntax for leaving out the start, and no `..=`: a language that designs its ranges for slicing makes `..`
leave the end out, and Nanyx's `..` is for counting. Named constructors make the rest: `Interval.after(x)` leaves `x`
out and has an open end, `Interval.before(x)` has an open start and leaves `x` out, and `Interval.all` is open at both.

**Decided 2026-12-02:** `..` and `..<`.

## A start after the end

An interval whose start is after its end is empty, as in F#: counting through `10..1` gives nothing, and it contains
nothing. So does `5..<5`. Every operation reads it the same way, so `contains`, `overlaps` and `intersect` never
reorder the ends, and `intersect` of two intervals that don't overlap is an empty interval, not a failure. To count
down, reverse a range.

**Decided 2026-12-02:** empty. Counting down and sorting the ends were both weighed: counting down makes `10..1` mean one
thing to a loop and another to `contains`, and sorting makes `for n..0` with a negative `n` run, can't make an empty
interval with both ends included, and can't swap an open end.

# Points and differences

**Built.** `length`, `shift` and `\by` need a point type and a difference type that can differ: an `Instant` less an
`Instant` is a `Time`. [`Sub`](../language-guide/contexts#suba)'s `-` gives the difference, its associated `delta`;
[`Negate`](../language-guide/contexts#negatea) has `-x`, since a point has no opposite; and
[`Offset`](../language-guide/contexts#offseta) moves a point by a difference and scales a difference.

**Decided 2026-12-02:** `Sub` grows the associated type, rather than a `Diff` context with a second subtraction under
another name; `negate` moves to `Negate`.

# Counting through one

An interval is [`Iterable`](../stdlib/prelude-sequences) when its element type is `Enumerable`, by an attached `begin`
and `step` that require it:

```nanyx fragment
def Interval.begin: [Enumerable(a)] Interval(a) -> #some(a) | #last

def Interval.step
  : [Enumerable(a)] Interval(a), #some(a) | #last -> #next(a, #some(a) | #last) | #done
```

[Context synthesis](../language-guide/contexts#context-synthesis) already lets an attached definition require contexts of its
own, so `Iterable(Interval(int))` and `Iterable(Interval(char))` exist and a `for` over an `Interval(float)` says that
`Enumerable(float)` is missing. No new language feature is needed. An attached `Interval.toSeq` reads one lazily, which a
range with an open end needs.

- An open end counts to the last value of its type, where `next` gives `#last`: `Interval.from(false)` is `false` and
  `true`, and one from the last `char` is that char alone. A type with no last value, as `0..` shows, counts forever, so
  a `for` loop walks it in step with something that ends, or until its body returns.
- An open start can't be counted from: counting through one crashes, saying so. No literal makes one; only
  `Interval.before`, `Interval.all` and `intersect` do.

Counting through an interval of a type with no `next` takes a step: `(9am..<5pm) \by(15min)` is every quarter of an hour
of the working day. The `n`th value is the start offset by `scale(step, n)`, not the last value offset once more, so
floats don't drift, and the end is included or left out as the interval says: `(0.0..<1.0) \by(0.1)` is ten floats and
`(0.0..1.0) \by(0.1)` eleven.

**Decided 2026-12-02:** `\by` reads the interval's ends, and `scale` is part of `Offset`.

## Cost

A range written in place in a `for`, `for 0..<n`, is read as a sequence, not an interval, and a range of `int`s there
stays a counting loop that makes nothing (built in step 4). A `for` over an `Interval(int)` value is a counting loop
too: the type checker reads it as the loop over the range from the interval's first value to its last, which the
prelude's `__intervalCounted` gives from its bounds, written in place (`Loops.inferFor`,
[#3627](https://github.com/nanyx-lang/nanyx/issues/3627)). A `for` over an `Interval(char)` value is still walked
through its `Iterable`, `Interval.begin` and `Interval.step`, since counting through `char`s has to step over the surrogates
([#4068](https://github.com/nanyx-lang/nanyx/issues/4068)).

# Collection literals

**Built**: a range alone in a square-bracket literal is expanded, `[1..5]` is the list `[1, 2, 3, 4, 5]`, and
`Array[1..5]` and `seq[1..5]` are an array and a sequence of the same ([Ranges](../tour/ranges)). It is `[...(1..5)]`
without the dots, as [spreads](../standard-tools/errors#nyx0258) take anything `Iterable`, but for `seq[...]`, which is
the range read as a sequence, lazy, so `seq[0..]` is endless.

So `1..10` is always an interval, whatever is expected where it is written, and a collection of its values is asked for
by name:

```nanyx fragment
def evens = seq[1..10] \seq.filter { x -> x % 2 == 0 }
```

A range beside other elements, `[0, 2..4]`, is an error for now ([NYX0336](../standard-tools/errors#nyx0336)), as is
`[1..5, 7..9]`: whether that is the elements or two intervals isn't decided. Write `[0] ++ [2..4]`. Parentheses don't
make a range a value here, since the parser keeps none: `[(1..5)]` is expanded too.

**Decided 2026-12-02:** a range alone in a literal is expanded, and a range beside other elements is an error.

# Patterns

**Built**: a range pattern keeps literal bounds, `| 1..9 ->`, and takes `..<`, `| 0..<10 ->`
([Pattern matching](../tour/pattern-matching#ranges)). In a list pattern it is still one element: `| [1..9] ->` matches
a list of one number from 1 to 9, not the expanded list.

# Build order

1. **Points and differences.** Done: `Negate` is split out of `Sub` (#3608), `Sub` has its `delta`, and `Offset` has
   instances for `int`, `float`, every dimension and `Instant`.
2. **The type.** Done: `Bound`, `Interval` and the first operations, with `Interval.loop`, `Interval.toSeq`, `\by` and
   `Interval.toString`, are in the prelude ([prelude: intervals](../stdlib/prelude-intervals)).
3. **Collection literals.** Done: a range alone in a square-bracket literal is expanded, and one beside other elements
   is NYX0336.
4. **`..` and `..<` make intervals.** Done, but for the lowering of an interval value: the parser reads `..<`, a range
   is an `Interval` (`Interval.of`, `between` or `from`), and a range written in a `for` or alone in `seq[...]` is a
   lazy sequence (`seq.range`, `seq.until` or `seq.from`), counted without one in a `for` over `int`s. Range patterns
   take `..<`, and run. A `for` over an `Interval(int)` value is a counting loop ([Cost](#cost)); one over an
   `Interval(char)` value is still to do.
5. **Slicing by interval.** Done: the standard library's slicing functions, `array.slice`, `Slice.slice`,
   `MArray.slice`, `MSlice.slice`, `string.slice` and `StringSlice.slice`, take an interval of indices,
   `xs \slice(2..<5)`, with an open end for the rest, `xs \slice(2..)`. [`Interval.startIndexIn`](../stdlib/prelude-intervals) and `Interval.endIndexIn` give the start and end a slice reads, each clamped into a length. A list has no slice.
6. **Docs.** The [Ranges](../tour/ranges) tour page, the lazy sequences deep dive and the standard library's pages say
   what is so, and this page is cut down to what is still open.

# Open ideas

These are not decided.

- **Intervals beside each other in a literal.** Whether `[1..5, 7..9]` is ten numbers or two intervals.
- **`Interval.spanning(x, y)`**, which sorts its two values, for two instants in either order.
- **Deriving `Negate`** from `Add`'s `zero` and `Sub`'s `-`, as `zero - x`, which type-checks only when `delta` is the
  type itself. Synthesis builds an instance from a type's attached definitions, not from other instances, so this would
  be a new kind of synthesis.
- **Counting down**, by a `previous` beside `next`, for `\reverse` of an interval or `\by` with a negative step.
- **Counting from an open start**, by a first value of the type beside `next`, so that `Interval.all` of `bool`s or of a
  tag union is every value.
- **Range patterns with bounds that aren't literals**, matching by `contains`.

# Related

- [Ranges](../tour/ranges) today: `x..y` is an `Interval(a)`, and a sequence of an `Enumerable` type where it is walked.
- [Bounded type parameters](./bounded-type-parameters), which `Interval(a)`'s `Ord` bound is.
- [Units of measure](../language-guide/units-of-measure): `Instant` and `Time`, the points and differences of time.
