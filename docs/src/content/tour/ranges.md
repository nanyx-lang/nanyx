---
title: "Ranges"
description: "Intervals of values, and counting through them"
order: 17
---

A range is an [`Interval`](../stdlib/prelude-intervals): the values between a start and an end. `1..10` is the numbers
from 1 to 10, both included; `0..<10` leaves out its end, so it is the ten numbers from 0 to 9; and `0..`, with no end,
goes on forever. A `for` loop counts through one:

```nanyx
for 1..3 | i -> println("Hello times {i}")

def digits = 0..<10

println(digits)
println(digits \Interval.contains(10))
println(digits \Interval.intersect(5..20))
-- Hello times 1
-- Hello times 2
-- Hello times 3
-- 0..<10
-- false
-- 5..<10
```

A range is a value like any other: it can be passed around and stored, and asked what it contains, whether it overlaps
another, or how long it is ([prelude: intervals](../stdlib/prelude-intervals)). A `for` loop over a range of `int`s
written in place counts through it without making anything.

# The values of a range

A range alone in a square-bracket literal is its values, in the collection the literal builds: `[1..5]` is the list of
the numbers from 1 to 5, and `Array[1..5]` and `Set[1..5]` an array and a set of them. `seq[1..10]` is a
[lazy sequence](../stdlib/prelude-sequences) of them, pulled only as far as it is, so `seq[0..]` counts up forever:

```nanyx
def firstFive = [1..5]

println(firstFive)
println(Array[2..4])
println(seq[1..10] \seq.map { * 2 } \seq.toList)
println(seq[0..] \seq.take(3) \seq.toList)
-- [1, 2, 3, 4, 5]
-- [2, 3, 4]
-- [2, 4, 6, 8, 10, 12, 14, 16, 18, 20]
-- [0, 1, 2]
```

A range beside other items, as in `[0, 2..4]`, is an error ([NYX0336](../standard-tools/errors#nyx0336)): join two
literals with `++` instead, `[0] ++ [2..4]`.

A `for` loop walks any sequence too, pulling one element each time round, just before the body runs with it:

```nanyx
def evens = seq[1..10] \seq.filter { x -> x % 2 == 0 }

for evens | n -> println(n)
```

A range with no end, such as `0..`, counts up forever, so a `for` loop can only walk it
[in step with something that ends](./loops#enumerating-with-indexes):

```nanyx
for ["a", "b", "c"], 1.. | letter, n -> println("{n}. {letter}")
```

# Types and ranges

A range can be of any type with an `Ord`, which says which of two values comes first: `0.0..1.0` is the floats between
0 and 1, and a range of `Instant`s is a stretch of time. Counting through one takes a type whose values come one after
another: one with an `Enumerable`, the prelude's context of `next`, which gives the value after `x`. `int`, `char` and
`bool` have one. `next` gives `#some(y)`, or `#last` when `x` is the last value of its type, and counting stops there:
`false..` is `false` and `true`, and a range from the last `char` is that char alone. A type of your own gets an
`Enumerable` by attaching `next`, and an `Ord` by attaching `compare`:

```nanyx
type Point = protected (x: int, y: int)

def Point.next: Point -> #some(Point) | #last = { p ->
  #some(Point(x = p.x + 1, y = p.y + 1))
}

def Point.compare: Point, Point -> #less | #equal | #greater = { p1, p2 ->
  int.compare(p1.x + p1.y, p2.x + p2.y)
}

def points = Point(x = 1, y = 1)..Point(x = 8, y = 8)

for points | p -> println("({p.x}, {p.y})")
```

Counting through a range of a type with no `next` is an error that says so: `Enumerable` is missing, as any context a
call needs is. A range of a type that a difference moves, such as `float` or `Instant`, is counted through in steps
with `Interval.by`:

```nanyx
println((0.0..1.0) \Interval.by(0.25) \seq.toList)
-- [0.0, 0.25, 0.5, 0.75, 1.0]
```

A `char` has both `Ord` and `Enumerable` too, so a range of characters counts through the Unicode scalar values,
skipping the surrogates. A string literal is a `char` where one is expected, as beside a bound that is a `char`:

```nanyx
def first: char = "a"

for first.."e" | c -> println(c)
```

# Implementing ranges

You can implement your own range generator from the same two contexts. A block with `yield` in it is a sequence, and the code after a `yield` runs only when the sequence is pulled that far, so a range can be made of its first element and the range after it. The sequence is pulled after `range` has returned, so it holds the instances `range` is given: the def names them, and the block loads them with `use` ([Contexts](../language-guide/contexts)), so that the sequence itself requires none:

```nanyx
def range
  : [Enumerable(a), Ord(a)] a, a -> seq(a)
  = { context e: Enumerable(a), context o: Ord(a), start, end ->
    seq {
      use e
      use o

      if start <= end then
        yield start

        match next(start)
          | #some(after) -> (for range(after, end) | x -> yield x)
          | #last -> ()
    }
  }

println(range(1, 5) \seq.toList)
```
