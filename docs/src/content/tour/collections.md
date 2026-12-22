---
title: Collections
description: Lists, maps, sets, and mutability
order: 15
---

Collections are typically immutable in Nanyx, although [it is possible to use and create mutable versions](../language-guide/memory). Mutable versions have an `M` prefix in their name (for example, `MList` vs `list`), and they are imported from [`nanyx/collections.mutable`](../stdlib/collections-mutable): [`MList`](../stdlib/mlist), [`MStack`](../stdlib/mstack), [`MArray`](../stdlib/marray), [`MVector`](../stdlib/mvector) and [`MSlice`](../stdlib/mslice), and a single cell, [`MRef`](../stdlib/mref), from [`nanyx/memory`](../stdlib/memory).

# Immutable vs mutable

Immutable collections are persistent data structures, while mutable collections are optimized for in-place updates.

```nanyx
import nanyx/collections.mutable

-- Immutable list

def numbers = [1, 2, 3]

-- Mutable list (requires Memory context)

def addItems = memory {
  def items: MList(int) = MList.empty()
  items += 1
  items += 2
  MList.toList(items)
}
```

Use immutable collections by default. Reach for mutable variants when profiling shows a hot path that benefits from in-place updates.

An immutable list can be updated in place too, when nothing else can see the change: transforming a list you hold the only reference to, with `list.map` or a function of your own that takes it apart and rebuilds it, reuses its cells. See [Reference counting](../deep-dives/reference-counting#reuse-in-place).

# Arrays and slices

An `Array(a)` holds its elements in one block, so reading one by its index takes the same time wherever it is, where a list walks to it. It never changes, so it needs no `Memory`. Calling an array reads an element, and gives `#notFound` past the end rather than stopping the program:

```nanyx
import nanyx/collections

def xs = Array[10, 20, 30, 40, 50]

println(xs(1))
println(xs(9))
println(array.length(xs))

def middle = xs \slice(1..<4)

println(Slice.toArray(middle))
```

This prints `#some(20)`, `#notFound`, `5` and `[20, 30, 40]`. To work on part of an array, or of a string, without copying it, take a slice of a [range](./ranges) of indices: `xs \slice(1..<4)` is a [`Slice`](../stdlib/slice) that views the elements from index 1 up to but not including 4, and shares the array's storage, and `xs \slice(2..)` views everything from index 2. The indices clamp, so a slice past the end is shorter, never an error. `Slice.toArray` copies the run into an array of its own. A slice has the functions a list has: those that make new elements, such as `Slice.map`, `Slice.filter` and `Slice.sort`, give an `Array`, and `Slice.take` and `Slice.skip` give a slice of the same array. An [`MSlice`](../stdlib/mslice) does the same for a mutable array, so `ys \slice(0..<3) \sort` sorts part of it in place, and a [`StringSlice`](../stdlib/string#stringslice) views part of a string.

The functions on arrays are on the [array](../stdlib/array) page. For an array whose elements change, see [Memory](../language-guide/memory#mutable-collections).

# Common collection abstractions

Most of the time, Nanyx programs don't care very much about the specific implementation of a collection, just that it supports certain operations. For this reason, the standard library provides a number of common collection abstractions that can be implemented by any type:

| Collection type | Special alias | Characteristics |
|-----------------|-------------------|---------|
| `list(a)` | - | Indexable collections |
| `Set(a)` | - | Membership checks |
| `Map(k, v)` | - | Key/value lookup (a map is callable: `m(k)` gives `#some(v) \| #notFound`) |
| `Array(a)` | - | Fixed length, read by index in constant time (`import nanyx/collections`; an array is callable: `xs(i)` gives `#some(a) \| #notFound`) |
| `Stack(a)` | - | Last in, first out (`import nanyx/collections`) |
| `Queue(a)` | - | First in, first out (`import nanyx/collections`) |
| `Trie(k, v)`, `StringTrie(v)` | - | Lookup by a sequence of keys, and every key that starts with a prefix (`import nanyx/collections`) |
| `Sequence(a)` | `seq(a)` | Lazy sequences, which may never end, such as `seq[0..]` ([sequences](../stdlib/prelude-sequences)) |

```nanyx
def lookup = ["a" => 1, "b" => 2]

def unique: Set(int) = [1, 2, 2, 3]
```

A map gives its entries, and a set its elements, in an order of its own: `Map.toList`, `for` and printing all walk them in the order of their hashes. It is the same for two maps with the same keys, however they were built, but it is unspecified, so sort for an order you can rely on: `Map.toList(lookup) \list.sortBy { entry -> entry.0 }`.

The functions on them are on the standard library's [lists](../stdlib/prelude-lists), [maps and sets](../stdlib/prelude-maps), [array](../stdlib/array), [stack](../stdlib/stack), [queue](../stdlib/queue) and [trie](../stdlib/trie) pages. A stack, a queue and a trie are immutable, as a list is: each operation that adds or takes away gives back a new one, and the old one still holds what it held.

Each collection combines its elements into one value with `fold`, from a starting value, or with `reduce`, from its first element. An empty collection has no first element, so `reduce` gives `#some` of the result, or `#empty` for an empty one. Every function that has nothing to give when its collection is empty gives `#empty` the same way, on every collection: `head`, `last`, `min`, `max`, `minBy`, `maxBy`, `peek`, `pop` and `reduce`. One that finds nothing it looked for, as `find`, `at` and `Map.get` can, gives `#notFound`. For a total, a list has `sum` and `product`, which give `0` and `1` for an empty list:

```nanyx
println([1, 2, 3, 4] \fold(0) { + })
println([1, 2, 3, 4, 5] \reduce { * })
def none: list(int) = []
println(none \reduce { * })
println([1, 2, 3, 4] \list.product)
```

This prints `10`, `#some(120)`, `#empty` and `24`.

Each collection is made from a [sequence](../stdlib/prelude-sequences) with `fromSeq`, which pulls the whole sequence, and from a block that emits its elements with `build`, which adds each element as it is emitted. Each statement of the block that isn't `()` is an element, as if written `emit(...)` ([Building a collection](../language-guide/sequences-and-queries#building-a-collection)):

```nanyx
def squares = seq[1..4] \seq.map { n -> n * n } \Array.fromSeq
def withZero = true

def numbers = Array.build {
  1
  2
  if withZero then 0
}

println(squares)
println(numbers)
println(seq.take(seq[0..], 3) \Set.fromSeq)
```

This prints `[1, 4, 9, 16]`, `[1, 2, 0]` and `[0, 1, 2]`. An endless sequence such as `seq[0..]` must be cut with `seq.take` first. When the sequence's steps need a context, so does making the collection: `fromSeq` of a `[Console] seq(int)` requires `Console`.

```nanyx
import nanyx/collections

def jobs = Queue["build", "test"] \enqueue("deploy")
def commands = StringTrie["git" => 1, "git push" => 2, "go" => 3]

println(Queue.toList(jobs))
println(StringTrie.keys(commands))
println("{StringTrie.withPrefix(commands, "gi")}")
```

## Literal types

A square-bracket literal of plain items, `[1, 2, 3]`, is a `list(a)`, and one of `key => value` entries, `["a" => 1]`, is a `Map(k, v)`, unless something says it's another type: the type expected where it's written, or the type's name written before the brackets. See [Syntax](#syntax).

Every collection can be iterated: it has the prelude's `Iterable` context, which a type gets by attaching `begin` and `step`, so a `for` loop walks it and a function can take any collection by requiring `Iterable(c)`, as `string.join` does. The context's associated type `elem` is the element type, and a function fixes it where it needs to, `[Iterable(c, elem = string)]` (see [Loops](./loops#looping-collections)).

# Syntax

The square-bracket literal works for any collection type that says how to be built from one. There are two ways to say which type a literal is:

```nanyx
def a: Array(int) = [1, 2, 3] -- from the expected type
def b = Array[1, 2, 3] -- from the type's name before the brackets
def s = Set[1, 2, 2, 3] -- a set of 1, 2 and 3
def e: Set(int) = [] -- an empty set
def m: Map(string, int) = [] -- an empty map

println(Set.length(s))
```

Writing the type's name before the brackets is like writing a record's type before its fields, `Point(x = 1, y = 2)`. The expected type can be a def's written type, the type a function takes, the result a lambda's type gives it, or a record field's type: `total([1, 2])` passes an array to `total: Array(int) -> int`, and `{ -> [1, 2] }` checked against `() -> Array(int)` gives back an array. With neither, plain items make a `list(a)` and `key => value` entries a `Map(k, v)`; `[]` is the empty list.

A type has literals when it has an attached `fromArray`. The compiler collects the items into an `Array`, which knows its length, and passes it in; a map-like type is given an `Array` of `(key, value)` tuples:

```nanyx
type Bag(a) = protected (items: list(a))

def Bag.fromArray: Array(a) -> Bag(a) = { xs ->
  Bag(items = list.fromArray(xs))
}

def bag: Bag(int) = [1, 2, 2]
def other = Bag[3, 4]

println(list.length(bag.items))
```

The standard library's `list`, `set`, `map`, `Array`, `seq` (`seq[1, 2, 3]` is a sequence), `Stack`, `Queue`, `Trie` and mutable collections get their literals the same way, with nothing special about them. A `fromArray` that requires a context makes the literal require it: `MStack[1, 2]` needs `Memory`, so it is written inside a `memory` block. A literal of a type with no `fromArray` is an error (NYX0257): `Slice` and `MSlice` have none, since a slice is a view of an array there already is.

Generic code builds a literal of its type variable by requiring the prelude's `FromArray` context of it, which every type with an attached `fromArray` has. Its associated type `item` is the type of the items, so the function below builds whichever collection it's called at:

```nanyx
def pair: [FromArray(c)] item, item -> c = { x, y ->
  [x, y]
}

def s: Set(int) = pair(1, 2)
def l: list(string) = pair("a", "b")

println(Set.length(s))
println(l)
```

A literal expected as a type variable without `FromArray` stays a list. See [FromArray(c)](../language-guide/contexts#fromarrayc).

Anything that can be iterated can be spread into a literal: a list, an array, a set, a map, a slice, a sequence, or a type of your own that attaches `begin` and `step`. A sequence is pulled when the literal is built, and spreading one whose steps need a context makes the literal need it:

```nanyx
import nanyx/collections

def s = Set[1, 2]

println([...s, 3])
println(Array[0, ...1..3, ...Array.slice(Array[7, 8, 9], 1..<3)])
```

This prints `[1, 2, 3]` and `[0, 1, 2, 3, 8, 9]`. Spreading something that can't be iterated, such as a record, is an error (NYX0258).

# Table literals

Table literals are a shorthand for lists of records with the same shape. In `[` and `]`, the first row names the fields, and each row after it is one record:

```nanyx
def namesAndAges = [
  | name     | age |
  | "Alex"   | 22  |
  | "Taylor" | 30  |
  | "Sam"    | 28  |
  | "Morgan" | 45  |
]
```

This is the list `[(name = "Alex", age = 22), (name = "Taylor", age = 30), ...]`, a `list(name: string, age: int)`. Each row has a cell for each field, written one row per line; a cell can be any expression. A list whose first item starts with `|` is a table, so the header may also follow the `[` on its line, `[| name | age |`, with the `]` after the last row's `|`; the formatter writes it as above. Where a def's type asks for another collection, such as an `Array`, the table builds that instead, as any [collection literal](#syntax) does. The formatter lines up each column's `|`.

A blank cell leaves its field out of that row's record, so the field takes its [default](./records), or none if it is optional, as it does in a record literal that leaves it out:

```nanyx
type Contact = (name: string, phone?: string, country: string = "UK")

def contacts: list(Contact) = [
  | name     | phone      | country |
  | "Alex"   | "555-0100" |         |
  | "Taylor" |            | "FR"    |
]
```

A blank cell for a field that has no default and isn't optional is a missing field, an error at its row.

# Commas and newlines

The items of a list and the fields of a record are separated by commas, or by newlines when each is on a line of its own.

For iteration constructs, see [Loops](./loops). For query-style collection programming, see [Sequences and queries](../language-guide/sequences-and-queries).