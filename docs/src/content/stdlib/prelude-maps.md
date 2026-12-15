---
title: "prelude: maps and sets"
description: Maps from keys to values, and sets of values each held once
order: 8
---

Functions on `Map(k, v)` and `Set(a)`, and `list.groupBy`, which gives a map. They are [attached definitions](../language-guide/attached-definitions) on `Map` and `Set`, so `m \insert(k, v)` resolves to `Map.insert` when `m` is a map, and are in the [prelude](prelude), so no import is needed. Maps and sets are immutable: every function gives back a new one. How they are built is in [Maps and sets](../deep-dives/maps-and-sets) in the Deep dives section.

# Maps

A `Map(k, v)` holds one value of type `v` for each of its keys, of type `k`. It is written with the square-bracket literal syntax and `=>`, and calling a map looks a key up:

```nanyx
def prices = ["tea" => 3, "cake" => 4]

println(prices("tea"))
println(prices("pie"))
-- #some(3)
-- #notFound
```

A literal whose items are all `key => value` is a `Map(k, v)`. A key written twice in a literal holds the value written last, and the official linter reports it ([`duplicateItems`](../standard-tools/official-linter#item-written-twice-in-a-set-or-map)). `[]` is the empty list unless a map is expected, as in `def none: Map(string, int) = []`; `Map.empty` is the empty map anywhere. `for prices | name, price -> ...` walks a map's entries.

A map's keys need an [`Eq`](../language-guide/contexts#eqa) and a [`Hash`](../language-guide/contexts#hasha) of their type, so every function that looks one up requires `[Eq(k), Hash(k)]`. Numbers, strings, tags, records, tuples and lists can all be keys, and so can a nominal type that attaches its own `==` and `hash`; a type that holds a function cannot, and nor can a nominal type that attaches `==` without `hash`. When the keys are tags of different names, write the key type, as in `def lights: Map(#red | #green, string) = ...`: inference does not yet join the tags of separate keys. Two maps are `==` when they hold the same keys, each with an equal value, whatever order the keys were added in; the values are compared by their own `Eq`. Maps cannot be ordered with `<`, or be keys themselves, yet.

A map can be printed and interpolated when its keys and values can: it is written as its literal is, its entries in the order of their keys' hashes, each key and value by its own [`ToString`](prelude-contexts#tostring). The empty map is written `[=>]`.

```nanyx fragment
"{["tea" => 3, "cake" => 1]}"   -- "[tea => 3, cake => 1]"
```

# Sets

A `Set(a)` holds each of its elements once. A set is written as a literal with its name before the brackets, `Set[1, 2, 3]`, or as a plain `[...]` where a set is expected (see [Collections](../tour/collections#syntax)); it is also made from a list with `Set.fromList`, or from `Set.empty` with `Set.insert`. `for s | x -> ...` walks a set's elements.

```nanyx
def seen = Set.fromList([3, 1, 3, 2])

println(Set.contains(seen, 2))
println(Set.length(seen))
-- true
-- 3
```

A set's elements need an `Eq` and a `Hash` of their type, as a map's keys do, so every function that looks one up requires `[Eq(a), Hash(a)]`. Two sets are `==` when they hold the same elements, whatever order they were added in. Sets cannot be ordered with `<`, or be keys or elements of a set, yet. A set can be printed and interpolated when its elements can: it is written as `Set.toList` of it would be, `"{Set.fromList([3, 1, 3])}"` as `"[3, 1]"`.

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `map.empty`

```nanyx fragment
def map.empty: Map(k, v)
```

The map with no keys. `[]` where a map is expected is this map.

## `map.fromList`

```nanyx fragment
def map.fromList: [Eq(k), Hash(k)] list((k, v)) -> Map(k, v)
```

The map holding each of `entries`, in order: of two entries with the same key, the later wins.

## `map.fromArray`

```nanyx fragment
def map.fromArray: [Eq(k), Hash(k)] array((k, v)) -> Map(k, v)
```

The map holding each of `entries`, in order: of two entries with the same key, the later wins.
What a literal builds a map with where a map is expected, as `[]` is, or written `Map[...]`.

## `map.fromSeq`

```nanyx fragment
def map.fromSeq: [Eq(k), Hash(k), c] ([c] seq((k, v))) -> Map(k, v)
```

The map holding each of the entries of `s`, pulled now, in order: of two entries with the same
key, the later wins, as in [`Map.fromList`](#mapfromlist). It requires the contexts the sequence's steps do.

## `map.build`

```nanyx fragment
def map.build: [Eq(k), Hash(k), c] ([c, Emit((k, v))] () -> ()) -> Map(k, v)
```

The map of the entries `block` emits, through `Emit`: `Map.build { emit(("a", 1)) }`. Of two
entries with the same key, the later wins. The same as `list.build(block) \Map.fromList`.

## `map.toList`

```nanyx fragment
def map.toList: Map(k, v) -> list((k, v))
```

The entries of `m`, each a key and its value, in the order of their keys' hashes: an order that
is the same for two maps with the same keys, however they were built, but that a program should
not rely on. Sort the list for an order of your own: `Map.toList(m) \list.sortBy { entry -> entry.0 }`.

## `map.toSeq`

```nanyx fragment
def map.toSeq: Map(k, v) -> seq((k, v))
```

The entries of `m` as a sequence of key-value pairs, in the order [`Map.toList`](#maptolist) gives them.

## `map.begin`

```nanyx fragment
def map.begin: Map(k, v) -> list((k, v))
```

The entries of `m`, as [`Map.toList`](#maptolist) gives them, where a walk of it through its `Iterable`
starts.

## `map.step`

```nanyx fragment
def map.step: Map(k, v), list((k, v)) -> #next((k, v), list((k, v))) | #done
```

The first of the entries in `cursor` and the rest, or `#done` when there are none left. A map
is `Iterable` by [`Map.begin`](#mapbegin) and it, so a `for` loop walks one.

## `map.loop`

```nanyx fragment
def map.loop: [c] Map(k, v), ([c] (k, v) -> #continue | r) -> #done | r
```

`f` called on each entry of `m`, in the order [`Map.toList`](#maptolist) gives them, until it gives
something other than `#continue`, which is the result; `#done` when it reaches the end.

## `map.at`

```nanyx fragment
def map.at: [Eq(k), Hash(k)] Map(k, v), k -> #some(v) | #notFound
```

The value `m` holds for `key`, or `#notFound`. Calling the map, `m(key)`, is the same.

## `map.get`

```nanyx fragment
def map.get: [Eq(k), Hash(k)] Map(k, v), k -> #some(v) | #notFound
```

[`Map.at`](#mapat), by the name it had before. It goes once the packages that still call it, `nanyx.json` and
`nanyx.redis`, are published again calling `Map.at` ([#3530](https://github.com/nanyx-lang/nanyx/issues/3530)).

## `map.containsKey`

```nanyx fragment
def map.containsKey: [Eq(k), Hash(k)] Map(k, v), k -> bool
```

Whether `m` holds a value for `key`.

## `map.insert`

```nanyx fragment
def map.insert: [Eq(k), Hash(k)] Map(k, v), k, v -> Map(k, v)
```

`m` with `key` holding `value`, in place of any value it held before.

## `map.remove`

```nanyx fragment
def map.remove: [Eq(k), Hash(k)] Map(k, v), k -> Map(k, v)
```

`m` without `key` or its value. A map that has no `key` is given back as it is.

## `map.length`

```nanyx fragment
def map.length: Map(k, v) -> int
```

The number of keys.

## `list.groupBy`

```nanyx fragment
def list.groupBy: [Eq(b), Hash(b), c] list(a), ([c] a -> b) -> Map(b, list(a))
```

The elements of `xs` grouped by `key`: a map from each key to the elements that have it, in
order.

## `map.keys`

```nanyx fragment
def map.keys: Map(k, v) -> list(k)
```

The keys of `m`, in the order of [`Map.toList`](#maptolist).

## `map.values`

```nanyx fragment
def map.values: Map(k, v) -> list(v)
```

The values of `m`, in the order of [`Map.toList`](#maptolist).

## `map.isEmpty`

```nanyx fragment
def map.isEmpty: Map(k, v) -> bool
```

Whether `m` has no keys.

## `map.fold`

```nanyx fragment
def map.fold: [c] Map(k, v), b, ([c] (b, k, v) -> b) -> b
```

`step` applied to `acc` and each key and value of `m` in turn, in the order of [`Map.toList`](#maptolist).

## `map.foldWhile`

```nanyx fragment
def map.foldWhile: [c] Map(k, v), b, ([c] (b, k, v) -> #some(b) | r) -> #some(b) | r
```

[`Map.fold`](#mapfold) that can stop part-way: `step` gives `#some(acc)` to go on to the next key and
value, and anything else it gives ends the fold there and is its result, as it is. A fold that
runs to the end gives `#some(acc)`. `step` isn't called again after it stops.

## `map.reduce`

```nanyx fragment
def map.reduce: [c] Map(k, v), ([c] (v, v) -> v) -> #some(v) | #empty
```

The values of `m` combined with `f`, in the order of [`Map.toList`](#maptolist), starting from the first: `["a" => 4, "b" => 5]
\Map.reduce { * }` is `#some(20)`, and an empty map, having no first value, gives `#empty`. To
start from another value, use [`Map.fold`](#mapfold).

## `map.map`

```nanyx fragment
def map.map: [c] Map(k, v), ([c] v -> w) -> Map(k, w)
```

`m` with `f` applied to each value. The keys stay as they are, in the same order.

## `map.filter`

```nanyx fragment
def map.filter: [c] Map(k, v), ([c] (k, v) -> bool) -> Map(k, v)
```

The entries of `m` whose key and value pass `keep`, in the same order.

## `map.filterMap`

```nanyx fragment
def map.filterMap: [c] Map(k, v), ([c] (k, v) -> #some(w) | #skip) -> Map(k, w)
```

The entries of `m` whose key and value `f` gives `#some` for, each with the new value it gives,
in the same order: a [`Map.filter`](#mapfilter) and a [`Map.map`](#mapmap) in one walk. Keys `f` gives `#skip` for
are left out.

## `map.any`

```nanyx fragment
def map.any: [c] Map(k, v), ([c] (k, v) -> bool) -> bool
```

Whether `test` holds for any key and its value (so `false` for an empty map). It stops at the
first entry it holds for.

## `map.all`

```nanyx fragment
def map.all: [c] Map(k, v), ([c] (k, v) -> bool) -> bool
```

Whether `test` holds for every key and its value (so `true` for an empty map). It stops at the
first entry it fails for.

## `map.find`

```nanyx fragment
def map.find: [c] Map(k, v), ([c] (k, v) -> bool) -> #some(k, v) | #notFound
```

An entry of `m` whose key and value pass `test`, as a key-value pair, or `#notFound`. Which entry,
when several pass, is unspecified: a program should not rely on the order of a map's entries.

## `map.select`

```nanyx fragment
def map.select: [Eq(j), Hash(j), c] Map(k, v), ([c, Emit((j, w))] (k, v) -> ()) -> Map(j, w)
```

The map of the key-value pairs `f` emits for each entry in turn, each entry a key-value pair,
through `Emit`, as in [`list.select`](prelude-lists#listselect). Of two pairs with the same key, the one emitted later
wins, in an order a program should not rely on.

## `map.selectOne`

```nanyx fragment
def map.selectOne: [c, d] Map(k, v), ([c] (k, v) -> [d] seq(b)) -> #some(b) | #notFound
```

A value `f` yields, running it on the entries of `m` in turn, each a key-value pair, or
`#notFound` when it yields none: it stops at the first yield, as [`list.selectOne`](prelude-lists#listselectone) does. Which
value, when `f` could yield for several entries, is unspecified: a program should not rely on the
order of a map's entries.

## `map.update`

```nanyx fragment
def map.update: [Eq(k), Hash(k), c] Map(k, v), k, ([c] #some(v) | #notFound -> v) -> Map(k, v)
```

`m` with `key` holding `f` of what `m` holds for it, `#some(value)` or `#notFound`. A key `m`
does not have is added.

## `map.union`

```nanyx fragment
def map.union: [Eq(k), Hash(k)] Map(k, v), Map(k, v) -> Map(k, v)
```

The entries of `m`, then those of `other` whose keys `m` does not have. Where both have a key,
the value is `other`'s, as a later entry wins in `Map.fromList`, so `defaults \Map.union(overrides)`
gives the overrides.

## `map.unionWith`

```nanyx fragment
def map.unionWith: [Eq(k), Hash(k), c] Map(k, v), Map(k, v), ([c] (v, v) -> v) -> Map(k, v)
```

As `Map.union`, but where both have a key the value is `combine` of `m`'s value and `other`'s.

## `set.empty`

```nanyx fragment
def set.empty: Set(a)
```

## `set.fromList`

```nanyx fragment
def set.fromList: [Eq(a), Hash(a)] list(a) -> Set(a)
```

The set of the elements of `xs`, each once.

## `set.fromArray`

```nanyx fragment
def set.fromArray: [Eq(a), Hash(a)] array(a) -> Set(a)
```

The set of the elements of `xs`, each once. What a literal
builds a set with, `Set[1, 2]`, or `[1, 2]` where a set is expected.

## `set.fromSeq`

```nanyx fragment
def set.fromSeq: [Eq(a), Hash(a), c] ([c] seq(a)) -> Set(a)
```

The set of the elements of `s`, pulled now, each once. It
requires the contexts the sequence's steps do.

## `set.build`

```nanyx fragment
def set.build: [Eq(a), Hash(a), c] ([c, Emit(a)] () -> ()) -> Set(a)
```

The set of what `block` emits, through `Emit`: `Set.build { emit(1); emit(1) }` holds one `1`.
The same as `list.build(block) \Set.fromList`.

## `set.toList`

```nanyx fragment
def set.toList: Set(a) -> list(a)
```

The elements of `s`, in the order of their hashes, as [`Map.toList`](#maptolist) gives a map's keys: the same
for two sets with the same elements, however they were built, but not one a program should rely on.

## `set.toSeq`

```nanyx fragment
def set.toSeq: Set(a) -> seq(a)
```

The elements of `s` as a sequence, in the order [`Set.toList`](#settolist) gives them.

## `set.begin`

```nanyx fragment
def set.begin: Set(a) -> list(a)
```

The elements of `s`, as [`Set.toList`](#settolist) gives them, where a walk of it through its `Iterable`
starts.

## `set.step`

```nanyx fragment
def set.step: Set(a), list(a) -> #next(a, list(a)) | #done
```

The first of the elements in `cursor` and the rest, or `#done` when there are none left. A set
is `Iterable` by [`Set.begin`](#setbegin) and it, so a `for` loop walks one.

## `set.loop`

```nanyx fragment
def set.loop: [k] Set(a), ([k] a -> #continue | r) -> #done | r
```

`f` called on each element of `s`, in the order [`Set.toList`](#settolist) gives them, until it gives
something other than `#continue`, which is the result; `#done` when it reaches the end.

## `set.contains`

```nanyx fragment
def set.contains: [Eq(a), Hash(a)] Set(a), a -> bool
```

Whether `s` holds `x`.

## `set.insert`

```nanyx fragment
def set.insert: [Eq(a), Hash(a)] Set(a), a -> Set(a)
```

`s` with `x` added. A set that holds `x` is given back as it is.

## `set.remove`

```nanyx fragment
def set.remove: [Eq(a), Hash(a)] Set(a), a -> Set(a)
```

`s` without `x`. A set that does not hold `x` is given back as it is.

## `set.length`

```nanyx fragment
def set.length: Set(a) -> int
```

The number of elements.

## `set.isEmpty`

```nanyx fragment
def set.isEmpty: Set(a) -> bool
```

Whether `s` has no elements.

## `set.fold`

```nanyx fragment
def set.fold: [c] Set(a), b, ([c] (b, a) -> b) -> b
```

`step` applied to `acc` and each element of `s` in turn, in the order of [`Set.toList`](#settolist).

## `set.foldWhile`

```nanyx fragment
def set.foldWhile: [c] Set(a), b, ([c] (b, a) -> #some(b) | r) -> #some(b) | r
```

[`Set.fold`](#setfold) that can stop part-way: `step` gives `#some(acc)` to go on to the next element,
and anything else it gives ends the fold there and is its result, as it is. A fold that runs to the
end gives `#some(acc)`. `step` isn't called again after it stops.

## `set.reduce`

```nanyx fragment
def set.reduce: [c] Set(a), ([c] (a, a) -> a) -> #some(a) | #empty
```

The elements of `s` combined with `f`, in the order of [`Set.toList`](#settolist), starting from the first: `Set[1, 2, 3, 4, 5]
\Set.reduce { * }` is `#some(120)`, and an empty set, having no first element, gives `#empty`. To
start from another value, use [`Set.fold`](#setfold).

## `set.map`

```nanyx fragment
def set.map: [Eq(b), Hash(b), c] Set(a), ([c] a -> b) -> Set(b)
```

The set of `f` of each element of `s`. Elements that `f` makes equal are kept once, where the
first of them was.

## `set.filter`

```nanyx fragment
def set.filter: [c] Set(a), ([c] a -> bool) -> Set(a)
```

The elements of `s` that pass `keep`, in the same order.

## `set.filterMap`

```nanyx fragment
def set.filterMap: [Eq(b), Hash(b), c] Set(a), ([c] a -> #some(b) | #skip) -> Set(b)
```

The set of the values `f` gives as `#some`, leaving out the elements it gives `#skip` for: a
[`Set.filter`](#setfilter) and a [`Set.map`](#setmap) in one walk. Values that come out equal are kept once, where the
first of them was.

## `set.select`

```nanyx fragment
def set.select: [Eq(b), Hash(b), c] Set(a), ([c, Emit(b)] a -> ()) -> Set(b)
```

The set of the values `f` emits for each element in turn, through `Emit`, as in
[`list.select`](prelude-lists#listselect). Values that come out equal are kept once, where the first of them was.

## `set.any`

```nanyx fragment
def set.any: [c] Set(a), ([c] a -> bool) -> bool
```

Whether `test` holds for any element (so `false` for an empty set). It stops at the first element
it holds for.

## `set.all`

```nanyx fragment
def set.all: [c] Set(a), ([c] a -> bool) -> bool
```

Whether `test` holds for every element (so `true` for an empty set). It stops at the first
element it fails for.

## `set.find`

```nanyx fragment
def set.find: [c] Set(a), ([c] a -> bool) -> #some(a) | #notFound
```

An element of `s` that passes `test`, or `#notFound`. Which element, when several pass, is
unspecified: a program should not rely on the order of a set's elements.

## `set.selectOne`

```nanyx fragment
def set.selectOne: [c, d] Set(a), ([c] a -> [d] seq(b)) -> #some(b) | #notFound
```

A value `f` yields, running it on the elements of `s` in turn, or `#notFound` when it yields
none: it stops at the first yield, as [`list.selectOne`](prelude-lists#listselectone) does. Which value, when `f` could yield
for several elements, is unspecified: a program should not rely on the order of a set's elements.

## `set.isSubset`

```nanyx fragment
def set.isSubset: [Eq(a), Hash(a)] Set(a), Set(a) -> bool
```

Whether `t` holds every element of `s`.

## `set.union`

```nanyx fragment
def set.union: [Eq(a), Hash(a)] Set(a), Set(a) -> Set(a)
```

The elements of `s` and those of `t`.

## `set.intersection`

```nanyx fragment
def set.intersection: [Eq(a), Hash(a)] Set(a), Set(a) -> Set(a)
```

The elements of `s` that `t` holds too.

## `set.difference`

```nanyx fragment
def set.difference: [Eq(a), Hash(a)] Set(a), Set(a) -> Set(a)
```

The elements of `s` that `t` does not hold.

<!-- End of the generated reference. -->
