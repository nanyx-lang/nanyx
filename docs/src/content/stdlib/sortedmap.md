---
title: sortedmap
description: Sorted maps and sets, with range queries
order: 10.84
---

Import it from [`nanyx/collections`](collections), with `import nanyx/collections`. A `SortedMap` is a map that keeps its keys in order, and a `SortedSet` a set that keeps its elements in order. Each also finds the first and last key, the nearest key at or below or at or above a given one, the keys in an [interval](../tour/ranges), and a key's position. Finding, inserting and removing a key take time that grows with the log of the size, and each gives back a new map, leaving the one it was given as it was.

```nanyx
import nanyx/collections

def prices = SortedMap[30 => "tea", 10 => "bun", 20 => "cake"]

println(SortedMap.floor(prices, 25)) -- #some(20, cake)
println(SortedMap.range(prices, 15..<30)) -- SortedMap[20 => cake]
for prices | price, item -> println("{item}: {price}") -- bun: 10, then cake: 20, then tea: 30
```
# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Sorted maps and sets: keys kept in order, with range queries.

A `SortedMap(k, v)` maps keys to values, as a [`Map`](prelude-maps) does, but keeps its keys in
order, so it also answers questions a hash map can't: the first and last keys
([`SortedMap.first`](#sortedmapfirst), [`SortedMap.last`](#sortedmaplast)), the nearest key at or below a given one and at or
above it ([`SortedMap.floor`](#sortedmapfloor), [`SortedMap.ceiling`](#sortedmapceiling)), the entries whose keys are in an
`Interval` ([`SortedMap.range`](#sortedmaprange)), how many keys come before a given one ([`SortedMap.rank`](#sortedmaprank)), and the
entry at a position ([`SortedMap.entryAt`](#sortedmapentryat)). It walks its entries in the order of their keys. A
[`SortedSet(a)`](#sortedset) is the same for a set.

The keys need an order, `Ord`, and nothing else: no `==` and no `hash`. Two keys that
`compare` finds equal are the same key.

Each is a weight-balanced binary tree: each node keeps how many keys are below it, and neither
side of a node holds more than three times as many keys as the other, so the tree's depth grows
with the log of its size. Finding a key, inserting it and removing it each take time that grows
with that log. Nothing about a map changes once it is made: [`SortedMap.insert`](#sortedmapinsert) and
[`SortedMap.remove`](#sortedmapremove) give back a new map, which shares the nodes off the key's path with the one
it was made from.

Two sorted maps are `==` when they hold the same keys with the same values, and
[`SortedMap.hash`](#sortedmaphash) agrees. [`SortedMap.toString`](#sortedmaptostring) writes one as its literal is written, its
entries in order: `SortedMap[1 => "a", 2 => "b"]`.

Each function is attached to `SortedMap` or `SortedSet`, so with `import nanyx/collections` it is
called as `SortedMap.insert(m, 3, "c")`, or as `m \insert(3, "c")`. A literal makes one:
`SortedMap[2 => "b", 1 => "a"]`, or `SortedSet[3, 1, 2]`.

## `SortedMap`

```nanyx fragment
type SortedMap(k, v) = protected Tree(k, v)
```

## `SortedMap.empty`

```nanyx fragment
def SortedMap.empty: SortedMap(k, v)
```

The map with no keys.

## `SortedMap.fromList`

```nanyx fragment
def SortedMap.fromList: [Ord(k)] list((k, v)) -> SortedMap(k, v)
```

A map of the keys and values in `entries`. Of two entries with the same key, the later wins.

## `SortedMap.fromArray`

```nanyx fragment
def SortedMap.fromArray: [Ord(k)] array((k, v)) -> SortedMap(k, v)
```

A map of the keys and values in `entries`. What a literal builds a map with,
`SortedMap[2 => "b", 1 => "a"]`.

## `SortedMap.fromSeq`

```nanyx fragment
def SortedMap.fromSeq: [Ord(k), c] ([c] seq((k, v))) -> SortedMap(k, v)
```

A map of the keys and values of `s`, pulled now. It requires the contexts the sequence's steps
do.

## `SortedMap.build`

```nanyx fragment
def SortedMap.build: [Ord(k), c] ([c, Emit((k, v))] () -> ()) -> SortedMap(k, v)
```

A map of the keys and values `block` emits, through `Emit`. The same as
`list.build(block) \SortedMap.fromList`.

## `SortedMap.insert`

```nanyx fragment
def SortedMap.insert: [Ord(k)] SortedMap(k, v), k, v -> SortedMap(k, v)
```

`m` with `key` holding `value`, in place of any value it held.

## `SortedMap.remove`

```nanyx fragment
def SortedMap.remove: [Ord(k)] SortedMap(k, v), k -> SortedMap(k, v)
```

`m` without `key`, or `m` as it was when it has no `key`.

## `SortedMap.update`

```nanyx fragment
def SortedMap.update: [Ord(k), c] SortedMap(k, v), k, ([c] #some(v) | #notFound -> v) -> SortedMap(k, v)
```

`m` with `key` holding `f` of what `m` holds for it, `#some(value)` or `#notFound`. A key `m`
does not have is added.

## `SortedMap.at`

```nanyx fragment
def SortedMap.at: [Ord(k)] SortedMap(k, v), k -> #some(v) | #notFound
```

The value `m` holds for `key`, or `#notFound`.

## `SortedMap.containsKey`

```nanyx fragment
def SortedMap.containsKey: [Ord(k)] SortedMap(k, v), k -> bool
```

Whether `m` holds a value for `key`.

## `SortedMap.length`

```nanyx fragment
def SortedMap.length: SortedMap(k, v) -> int
```

How many keys `m` holds, in constant time.

## `SortedMap.isEmpty`

```nanyx fragment
def SortedMap.isEmpty: SortedMap(k, v) -> bool
```

Whether `m` holds no keys.

## `SortedMap.first`

```nanyx fragment
def SortedMap.first: SortedMap(k, v) -> #some(k, v) | #empty
```

The smallest key in `m` and its value, or `#empty`.

## `SortedMap.last`

```nanyx fragment
def SortedMap.last: SortedMap(k, v) -> #some(k, v) | #empty
```

The largest key in `m` and its value, or `#empty`.

## `SortedMap.floor`

```nanyx fragment
def SortedMap.floor: [Ord(k)] SortedMap(k, v), k -> #some(k, v) | #notFound
```

The largest key in `m` at or below `key`, and its value, or `#notFound` when every key is
above it: `SortedMap[10 => "a", 20 => "b"] \floor(15)` is `#some(10, "a")`.

## `SortedMap.ceiling`

```nanyx fragment
def SortedMap.ceiling: [Ord(k)] SortedMap(k, v), k -> #some(k, v) | #notFound
```

The smallest key in `m` at or above `key`, and its value, or `#notFound` when every key is
below it: `SortedMap[10 => "a", 20 => "b"] \ceiling(15)` is `#some(20, "b")`.

## `SortedMap.range`

```nanyx fragment
def SortedMap.range: [Ord(k)] SortedMap(k, v), Interval(k) -> SortedMap(k, v)
```

The entries of `m` whose keys are in `within`, as a map: `m \range(10..20)` includes both 10
and 20, `m \range(10..<20)` leaves 20 out, and `m \range(10..)` has no end.
Finding them takes time that grows with the log of the size of `m`; building the map, with the
number found.

## `SortedMap.rank`

```nanyx fragment
def SortedMap.rank: [Ord(k)] SortedMap(k, v), k -> int
```

How many keys in `m` are smaller than `key`, whether `m` has `key` or not: the position `key`
has, or would have, in [`SortedMap.keys`](#sortedmapkeys).

## `SortedMap.entryAt`

```nanyx fragment
def SortedMap.entryAt: SortedMap(k, v), int -> #some(k, v) | #notFound
```

The entry with `index` keys before it, counting from 0, or `#notFound` for a negative index
and one past the end.

## `SortedMap.toList`

```nanyx fragment
def SortedMap.toList: SortedMap(k, v) -> list((k, v))
```

The entries of `m`, each a key and its value, the smallest key first.

## `SortedMap.toSeq`

```nanyx fragment
def SortedMap.toSeq: SortedMap(k, v) -> seq((k, v))
```

The entries of `m`, the smallest key first, as a sequence.

## `SortedMap.keys`

```nanyx fragment
def SortedMap.keys: SortedMap(k, v) -> list(k)
```

The keys of `m`, smallest first.

## `SortedMap.values`

```nanyx fragment
def SortedMap.values: SortedMap(k, v) -> list(v)
```

The values of `m`, in the order of their keys.

## `SortedMap.begin`

```nanyx fragment
def SortedMap.begin: SortedMap(k, v) -> list((k, v, SortedMap(k, v)))
```

The entries of `m` still to walk, smallest key first, each with the map of the keys between it
and the next: where a walk of `m` through its `Iterable` starts.

## `SortedMap.step`

```nanyx fragment
def SortedMap.step: SortedMap(k, v), list((k, v, SortedMap(k, v))) -> #next((k, v), list((k, v, SortedMap(k, v)))) | #done
```

The first entry in `cursor`, and the entries after it, or `#done` when there are none left. A
sorted map is `Iterable` by [`SortedMap.begin`](#sortedmapbegin) and it, so a `for` loop walks one, the
smallest key first.

## `SortedMap.loop`

```nanyx fragment
def SortedMap.loop: [c] SortedMap(k, v), ([c] (k, v) -> #continue | r) -> #done | r
```

`f` called on each key of `m` and its value, the smallest key first, until it gives something
other than `#continue`, which is the result; `#done` when it reaches the end.

## `SortedMap.fold`

```nanyx fragment
def SortedMap.fold: [c] SortedMap(k, v), b, ([c] (b, k, v) -> b) -> b
```

`f` called with `initial` and the first key and its value, then with what it gave and the next,
the smallest key first.

## `SortedMap.map`

```nanyx fragment
def SortedMap.map: [Ord(k), c] SortedMap(k, v), ([c] v -> w) -> SortedMap(k, w)
```

`m` with `f` applied to each value. It keeps the keys in their order, so it takes time that
grows with the size of `m`.

## `SortedMap.filter`

```nanyx fragment
def SortedMap.filter: [Ord(k), c] SortedMap(k, v), ([c] (k, v) -> bool) -> SortedMap(k, v)
```

The entries of `m` whose key and value pass `keep`, in time that grows with the size of `m`.

## `SortedMap.find`

```nanyx fragment
def SortedMap.find: [c] SortedMap(k, v), ([c] (k, v) -> bool) -> #some(k, v) | #notFound
```

The first entry of `m`, by key, whose key and value pass `test`, or `#notFound`.

## `SortedMap.any`

```nanyx fragment
def SortedMap.any: [c] SortedMap(k, v), ([c] (k, v) -> bool) -> bool
```

Whether any entry of `m` passes `test`.

## `SortedMap.all`

```nanyx fragment
def SortedMap.all: [c] SortedMap(k, v), ([c] (k, v) -> bool) -> bool
```

Whether every entry of `m` passes `test`.

## `SortedMap.union`

```nanyx fragment
def SortedMap.union: [Ord(k)] SortedMap(k, v), SortedMap(k, v) -> SortedMap(k, v)
```

The entries of `m`, then those of `other` whose keys `m` does not have. Where both have a key,
the value is `other`'s, as for `Map.union`. It splits one map at the other's keys and joins the
parts, in time that grows with the smaller's size times the log of how many times larger the
other is, and little more when their keys fall in separate stretches.

## `` SortedMap.`==` ``

```nanyx fragment
def SortedMap.`==`: [Eq(k), Eq(v)] SortedMap(k, v), SortedMap(k, v) -> bool
```

Whether `a` and `b` hold the same keys with the same values.

## `SortedMap.hash`

```nanyx fragment
def SortedMap.hash: [Hash(k), Hash(v)] SortedMap(k, v) -> int
```

The hash of the entries of `m`, in order: the same for any two maps `==` finds equal.

## `SortedMap.toString`

```nanyx fragment
def SortedMap.toString: [ToString(k), ToString(v)] SortedMap(k, v) -> string
```

`m` as its literal is written, the smallest key first: `SortedMap[1 => a, 2 => b]`, and
`SortedMap[=>]` when it is empty.

## `SortedSet`

```nanyx fragment
type SortedSet(a) = protected Tree(a, ())
```

A set whose elements are kept in order. Its functions take and give elements, and it walks them
smallest first.

## `SortedSet.empty`

```nanyx fragment
def SortedSet.empty: SortedSet(a)
```

The set with no elements.

## `SortedSet.fromList`

```nanyx fragment
def SortedSet.fromList: [Ord(a)] list(a) -> SortedSet(a)
```

A set of the elements of `xs`, each kept once.

## `SortedSet.fromArray`

```nanyx fragment
def SortedSet.fromArray: [Ord(a)] array(a) -> SortedSet(a)
```

A set of the elements of `xs`. What a literal builds a set with, `SortedSet[3, 1, 2]`.

## `SortedSet.fromSeq`

```nanyx fragment
def SortedSet.fromSeq: [Ord(a), c] ([c] seq(a)) -> SortedSet(a)
```

A set of the elements of `s`, pulled now. It requires the contexts the sequence's steps do.

## `SortedSet.build`

```nanyx fragment
def SortedSet.build: [Ord(a), c] ([c, Emit(a)] () -> ()) -> SortedSet(a)
```

A set of what `block` emits, through `Emit`. The same as
`list.build(block) \SortedSet.fromList`.

## `SortedSet.insert`

```nanyx fragment
def SortedSet.insert: [Ord(a)] SortedSet(a), a -> SortedSet(a)
```

`s` with `x` in it.

## `SortedSet.remove`

```nanyx fragment
def SortedSet.remove: [Ord(a)] SortedSet(a), a -> SortedSet(a)
```

`s` without `x`, or `s` as it was when `x` is not in it.

## `SortedSet.contains`

```nanyx fragment
def SortedSet.contains: [Ord(a)] SortedSet(a), a -> bool
```

Whether `x` is in `s`.

## `SortedSet.length`

```nanyx fragment
def SortedSet.length: SortedSet(a) -> int
```

How many elements `s` holds, in constant time.

## `SortedSet.isEmpty`

```nanyx fragment
def SortedSet.isEmpty: SortedSet(a) -> bool
```

Whether `s` has no elements.

## `SortedSet.first`

```nanyx fragment
def SortedSet.first: SortedSet(a) -> #some(a) | #empty
```

The smallest element of `s`, or `#empty`.

## `SortedSet.last`

```nanyx fragment
def SortedSet.last: SortedSet(a) -> #some(a) | #empty
```

The largest element of `s`, or `#empty`.

## `SortedSet.floor`

```nanyx fragment
def SortedSet.floor: [Ord(a)] SortedSet(a), a -> #some(a) | #notFound
```

The largest element of `s` at or below `x`, or `#notFound` when every element is above it.

## `SortedSet.ceiling`

```nanyx fragment
def SortedSet.ceiling: [Ord(a)] SortedSet(a), a -> #some(a) | #notFound
```

The smallest element of `s` at or above `x`, or `#notFound` when every element is below it.

## `SortedSet.range`

```nanyx fragment
def SortedSet.range: [Ord(a)] SortedSet(a), Interval(a) -> SortedSet(a)
```

The elements of `s` in `within`, as a set: `s \range(2..<6)` leaves 6 out.

## `SortedSet.rank`

```nanyx fragment
def SortedSet.rank: [Ord(a)] SortedSet(a), a -> int
```

How many elements of `s` are smaller than `x`, whether `x` is in `s` or not.

## `SortedSet.at`

```nanyx fragment
def SortedSet.at: SortedSet(a), int -> #some(a) | #notFound
```

The element with `index` elements before it, counting from 0, or `#notFound` for a negative
index and one past the end.

## `SortedSet.toList`

```nanyx fragment
def SortedSet.toList: SortedSet(a) -> list(a)
```

The elements of `s`, smallest first.

## `SortedSet.toSeq`

```nanyx fragment
def SortedSet.toSeq: SortedSet(a) -> seq(a)
```

The elements of `s`, smallest first, as a sequence.

## `SortedSet.begin`

```nanyx fragment
def SortedSet.begin: SortedSet(a) -> list((a, (), SortedMap(a, ())))
```

The elements of `s` still to walk, smallest first, each with the set of the elements between it
and the next: where a walk of `s` through its `Iterable` starts.

## `SortedSet.step`

```nanyx fragment
def SortedSet.step: SortedSet(a), list((a, (), SortedMap(a, ()))) -> #next(a, list((a, (), SortedMap(a, ())))) | #done
```

The first element in `cursor`, and the elements after it, or `#done` when there are none left.
A sorted set is `Iterable` by [`SortedSet.begin`](#sortedsetbegin) and it, so a `for` loop walks one, the
smallest first.

## `SortedSet.loop`

```nanyx fragment
def SortedSet.loop: [c] SortedSet(a), ([c] a -> #continue | r) -> #done | r
```

`f` called on each element of `s`, smallest first, until it gives something other than
`#continue`, which is the result; `#done` when it reaches the end.

## `SortedSet.fold`

```nanyx fragment
def SortedSet.fold: [c] SortedSet(a), b, ([c] (b, a) -> b) -> b
```

`f` called with `initial` and the smallest element, then with what it gave and the next.

## `SortedSet.map`

```nanyx fragment
def SortedSet.map: [Ord(b), c] SortedSet(a), ([c] a -> b) -> SortedSet(b)
```

The set of `f` of each element of `s`.

## `SortedSet.filter`

```nanyx fragment
def SortedSet.filter: [Ord(a), c] SortedSet(a), ([c] a -> bool) -> SortedSet(a)
```

The elements of `s` that pass `keep`, in time that grows with the size of `s`.

## `SortedSet.find`

```nanyx fragment
def SortedSet.find: [c] SortedSet(a), ([c] a -> bool) -> #some(a) | #notFound
```

The smallest element of `s` that passes `test`, or `#notFound`.

## `SortedSet.any`

```nanyx fragment
def SortedSet.any: [c] SortedSet(a), ([c] a -> bool) -> bool
```

Whether any element of `s` passes `test`.

## `SortedSet.all`

```nanyx fragment
def SortedSet.all: [c] SortedSet(a), ([c] a -> bool) -> bool
```

Whether every element of `s` passes `test`.

## `SortedSet.union`

```nanyx fragment
def SortedSet.union: [Ord(a)] SortedSet(a), SortedSet(a) -> SortedSet(a)
```

The elements of `s` and those of `t`, in time that grows with the smaller's size times the log
of how many times larger the other is, as for [`SortedMap.union`](#sortedmapunion).

## `SortedSet.intersection`

```nanyx fragment
def SortedSet.intersection: [Ord(a)] SortedSet(a), SortedSet(a) -> SortedSet(a)
```

The elements of `s` that are also in `t`, in time that grows as for [`SortedSet.union`](#sortedsetunion).

## `SortedSet.difference`

```nanyx fragment
def SortedSet.difference: [Ord(a)] SortedSet(a), SortedSet(a) -> SortedSet(a)
```

The elements of `s` that are not in `t`, in time that grows as for [`SortedSet.union`](#sortedsetunion), so a
small `s` costs little however large `t` is.

## `SortedSet.isSubset`

```nanyx fragment
def SortedSet.isSubset: [Ord(a)] SortedSet(a), SortedSet(a) -> bool
```

Whether every element of `s` is in `t`.

## `` SortedSet.`==` ``

```nanyx fragment
def SortedSet.`==`: [Eq(a)] SortedSet(a), SortedSet(a) -> bool
```

Whether `s` and `t` hold the same elements.

## `SortedSet.hash`

```nanyx fragment
def SortedSet.hash: [Hash(a)] SortedSet(a) -> int
```

The hash of the elements of `s`, in order: the same for any two sets `==` finds equal.

## `SortedSet.toString`

```nanyx fragment
def SortedSet.toString: [ToString(a)] SortedSet(a) -> string
```

`s` as its literal is written, the smallest first: `SortedSet[1, 2, 3]`, and `SortedSet[]` when
it is empty.

<!-- End of the generated reference. -->
