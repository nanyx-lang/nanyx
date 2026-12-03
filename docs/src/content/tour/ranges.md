---
title: "Ranges"
description: "Working with ranges and sequences"
order: 11
---

Ranges use the `x..y` syntax and are [lazy sequences](../stdlib/prelude-sequences): `1..10` is a `seq(int)` of the numbers from 1 to 10, and `0..`, with no end, is one that counts up forever.

```nanyx
for 1..5 | i -> println("Hello times {i}")

def naturalNumbers = 0..

def oneToTen = 1..10

println(oneToTen \seq.map { * 2 } \seq.toList)
println(naturalNumbers \seq.take(3) \seq.toList)
```

A range is a value like any other: it can be passed around, stored, and pulled with the `seq` functions. A `for` loop over a range of `int`s written in place counts through it without making the sequence.

A `for` loop walks any other sequence too, pulling one element each time round, just before the body runs with it:

```nanyx
def evens = (1..10) \seq.filter { x -> x % 2 == 0 }

for evens | n -> println(n)
```

An unbounded range such as `0..` counts up forever, so a `for` loop can only walk it [in step with something that ends](./loops#enumerating-with-indexes):

```nanyx
for ["a", "b", "c"], 1.. | letter, n -> println("{n}. {letter}")
```

A range alone in a square-bracket literal is its values, in the collection the literal builds: `[1..5]` is the list of
the numbers from 1 to 5, and `Array[1..5]` and `set[1..5]` an array and a set of them. A range beside other items, as
in `[0, 2..4]`, is an error ([NYX0336](../standard-tools/errors#nyx0336)): join two literals with `++` instead.

```nanyx
def firstFive = [1..5]

println(firstFive)
println(Array[2..4])
println([0] ++ [2..4])
-- [1, 2, 3, 4, 5]
-- [2, 3, 4]
-- [0, 2, 3, 4]
```

# Types and ranges

A range can be of any type whose values come one after another: one with an `Enumerable`, the prelude's context of `next`, which gives the value after `x`, and an `Ord`, which says when the range has reached its end. `int` has both. `next` gives `#some(y)`, or `#last` when `x` is the last value of its type, and a range stops there: `false..` is `false` and `true`, and a range from the last `char` is that char alone. A type of your own gets an `Enumerable` by attaching `next`, and an `Ord` by attaching `compare`:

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

A range of a type with no `next` is an error that says so: `Enumerable` is missing, as any context a call needs is.

A `char` has both too, so a range of characters counts through the Unicode scalar values, skipping the surrogates. A
string literal is a `char` where one is expected: in a range expected to be a `seq(char)`, or beside a bound that is a
`char`:

```nanyx
def letters: seq(char) = "a".."e"

for letters | c -> println(c)
```

# Implementing ranges

You can implement your own range generator from the same two contexts. A block with `yield` in it is a sequence, and the code after a `yield` runs only when the sequence is pulled that far, so a range can be made of its first element and the range after it:

```nanyx
def range: [Enumerable(a), Ord(a)] a, a -> seq(a) = { start, end ->
  seq {
    if start <= end then
      yield start
      match next(start)
        | #some(after) -> for range(after, end) | x -> yield x
        | #last -> ()
  }
}

println(range(1, 5) \seq.toList)
```
