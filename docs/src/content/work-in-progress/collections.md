---
title: "Collections"
description: "The same core functions on every collection type, and arrays that update in place"
order: 10
---

Someone who knows `list.select` should be able to expect `array.select`, with the same name, argument order and
meaning. `list` and `seq` have about fifty functions each and the other collections far fewer, with different names
for the same thing in places. This page is the plan to even them out. The maintainer decided its shape in
[#1672](https://github.com/nanyx-lang/nanyx/issues/1672): one name for a collection's size, one core set of functions
and which types get which, and one indexed read. The [table](#which-type-has-which-function) shows what each type has
and what it is missing, and the gaps are [filed as issues](#the-work). A few names are [open](#open-questions).

# The decisions

## `length` is the size

`length` is the name for how many elements a collection holds, on every collection: `list`, `Array`, `Slice`, `set`,
`map` (its entries), `MList`, `MArray`, `MStack`, `Stack`, `Queue`, the tries, and `seq` where it ends. There is no
`count` alias. `list.count` and `seq.count` count the elements a test holds for, which is a different function, and
they stay ([#2194](https://github.com/nanyx-lang/nanyx/issues/2194)).

## The core set, and which types get which

- **Every collection gets the core set:** `map`, `filter`, `filterMap`, `fold`, `select`, `selectOne`, `find`,
  `findIndex`, `any`, `all`, `contains`, `length`, `isEmpty`, `toList`, `fromList` and `fromArray`.
- **The ordered types,** `list`, `Array`, `Slice` and `seq`, also get `reverse`, `sort`, `sortBy`, `sortWith`, `take`,
  `skip`, `zip` and `scan`. `seq` leaves out `reverse` and the sorts, which would have to read and keep the whole
  sequence before giving anything ([#2020](https://github.com/nanyx-lang/nanyx/issues/2020)); `list` has them.
- **`set` and `map`** get only the ones that don't depend on order. A map's functions take the key and the value as two
  arguments, as `map.filter` and `map.fold` do, but for `select` and `selectOne`, which take an entry as a key-value
  pair. `find` and `selectOne` are theirs too, giving some element (for a map, an entry) that passes, as
  `#some(x) | #notFound`: which, when several pass, is unspecified. `select` gives back the kind of collection it was
  given: `map.select` a `map` of the `(k, v)` pairs each entry emits, as `set.select` gives a `set`. A map has no
  `contains`: its key test is `containsKey`, as on `Trie` and `StringTrie`.
- **The mutable types,** `MList`, `MArray`, `MStack` and `MSlice`, get the ones that only read, plus in-place `sort`,
  `reverse` and `fill`. "Only read" is taken to mean the core functions that give a value, not a new collection:
  `fold`, `find`, `findIndex`, `selectOne`, `any`, `all`, `contains`, `length`, `isEmpty` and `toList`, with `fromList`
  and `fromArray` to make one. For `map`, `filter` and the rest, take a snapshot with `toList` or `toArray` first.

Every function has the same name, argument order and meaning on each type that has it, and a function that makes a
new collection gives one of the same type, except that a `Slice`'s give an `Array`, as `Slice.map` does. Each is
written out per type, which is simpler and faster today, rather than once over the [`Iterable`](../deep-dives/lazy-sequences)
context.

The decision named "the queue" among the mutable types, but `Queue` is immutable, as `Stack` and the tries are. Where
those three fit is [open](#open-questions).

## `at` is the indexed read, and `#notFound` its missing case

The indexed read is `at` on every collection, giving `#some(a) | #notFound`, for a negative index and one past the
end. Calling an array, `xs(i)`, is `array.at`, so it gives `#notFound` too. A map's keyed read is `at` as well, and
so are `Trie`'s and `StringTrie`'s, each giving `#notFound` for a missing key; calling a map, `m(k)`, is `map.at`.
There is no `get`.

# Which type has which function

On `main` at 4f63f796, from the attached definitions in `stdlib/nanyx/*.nyx` (`export def list.map` and the like),
updated as [the work](#the-work) lands:

- ✓ it has it;
- **+** it should have it, and doesn't yet: [filed](#the-work);
- – it shouldn't have it;
- ? not decided: see [open questions](#open-questions).

| | `list` | `Array` | `Slice` | `seq` | `set` | `map` | `MList` | `MArray` | `MSlice` | `MStack` | `Stack` | `Queue` | `Trie` |
|---|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|
| `map` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – | – | – | – | ? | ? | ? |
| `filter` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – | – | – | – | ? | ? | ? |
| `filterMap` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – | – | – | – | ? | ? | ? |
| `fold` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `select` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – | – | – | – | ? | ? | ? |
| `selectOne` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `find` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `findIndex` | ✓ | ✓ | ✓ | ✓ | – | – | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `any` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `all` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `contains` | ✓ | ✓ | ✓ | ✓ | ✓ | – | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `length` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `isEmpty` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `toList` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `fromList` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `fromArray` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `at` | ✓ | ✓ | ✓ | ✓ | – | ✓ | ✓ | ✓ | ✓ | ? | ? | ? | ✓ |
| `reverse` | ✓ | ✓ | ✓ | – | – | – | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `sort` | ✓ | ✓ | ✓ | – | – | – | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `sortBy` | ✓ | ✓ | ✓ | – | – | – | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `sortWith` | ✓ | ✓ | ✓ | – | – | – | ✓ | ✓ | ✓ | ✓ | ? | ? | ? |
| `take` | ✓ | ✓ | ✓ | ✓ | – | – | – | – | – | – | ? | ? | ? |
| `skip` | ✓ | ✓ | ✓ | ✓ | – | – | – | – | – | – | ? | ? | ? |
| `zip` | ✓ | ✓ | ✓ | ✓ | – | – | – | – | – | – | ? | ? | ? |
| `scan` | ✓ | ✓ | ✓ | ✓ | – | – | – | – | – | – | ? | ? | ? |
| `fill` | – | – | – | – | – | – | ✓ | ✓ | ✓ | ✓ | – | – | – |

The `Trie` column stands for `StringTrie` too, which has the same functions. The table leaves out what isn't in the core set, such as `list`'s
`groupBy`, `windows` and `sum`, `set`'s `union`, `MArray`'s `swap`, or `reduce`.

# The work

One issue per type, or per group of functions. `Array` and `Slice` have their core and ordered functions now
([#2187](https://github.com/nanyx-lang/nanyx/issues/2187), [#2189](https://github.com/nanyx-lang/nanyx/issues/2189)),
and the mutable types theirs ([#2192](https://github.com/nanyx-lang/nanyx/issues/2192)). `array.map`, `filter`,
`reverse` and the sorts write into an array's own block when nothing else refers to it
([#2188](https://github.com/nanyx-lang/nanyx/issues/2188); see
[Memory management](../deep-dives/memory-management)). What is left:

| Issue | What | Stage |
|---|---|---|
| [#2193](https://github.com/nanyx-lang/nanyx/issues/2193) | Which core functions `Stack`, `Queue` and the tries get | Planning |
| [#3994](https://github.com/nanyx-lang/nanyx/issues/3994) | The sorted map's `map`, `filter` and `range` built from entries in order | Ready |
| [#3995](https://github.com/nanyx-lang/nanyx/issues/3995) | The sorted set's `union`, `intersection` and `difference` on split and join | Ready |

# More data structures

The library is adding structures it lacks, one per PR. The first four the maintainer chose are built:
[`PriorityQueue`](../stdlib/priorityqueue), [`SortedMap` and `SortedSet`](../stdlib/sortedmap),
[`MUnionFind`](../stdlib/munionfind) and [`Deque`](../stdlib/deque). Their pages say how each works.

Later candidates, not yet chosen: a multimap (`map(k, set(v))`) and a bag (`map(a, int)`), a bitset over
`Array(int)`, a graph module once the heap and union-find are in, a persistent vector (RRB) or a finger tree and a rope
on it (a finger tree's own type waits on [Nested types](nested-types)), an interval tree on the sorted map, an LRU cache, and a Bloom filter.

`PriorityQueue` and `Deque` have `length`, `isEmpty`, `toList`, `fromList` and `fromArray` from the core set; which
more they get is part of [#2193](https://github.com/nanyx-lang/nanyx/issues/2193), as for `Stack` and `Queue`. `SortedMap` and
`SortedSet` have what `map` and `set` have of it but `filterMap`, `select` and `selectOne`, and `SortedSet` has `at`,
by position.

What is open on the sorted map and set:

- **`map`, `filter` and `range` build their result by inserting,** which takes time that grows with its size times
  its log. Building a balanced tree straight from entries already in order takes time in proportion to their number;
  without recursion outside tail position, which the library doesn't use, that needs a builder that keeps a stack of
  part-built trees ([#3994](https://github.com/nanyx-lang/nanyx/issues/3994)).
- **`union`, `intersection` and `difference` insert the smaller into the larger.** Splitting and joining trees would
  do them in time that grows with the smaller's size times the log of the larger's over it
  ([#3995](https://github.com/nanyx-lang/nanyx/issues/3995)).

# Open questions

- **`Stack`, `Queue` and the tries** ([#2193](https://github.com/nanyx-lang/nanyx/issues/2193)). They are immutable, so
  the mutable group doesn't fit them. Are `Stack` and `Queue` ordered collections that get the core set, and `at`? Are
  the tries keyed collections that get what `map` gets? Does
  `MStack` have `at`, when a stack is read from its top?
- **Is `MArray` still needed?** Now that arrays update in place when they are exclusive, much of what `MArray` is for
  can be written with `Array`. Lean has no mutable array at all. This isn't decided here.
