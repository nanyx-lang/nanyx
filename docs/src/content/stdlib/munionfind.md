---
title: munionfind
description: Union-find, which elements are joined into one group, in a memory block
order: 10.95
---

Import it from [`nanyx/collections.mutable`](collections-mutable), with `import nanyx/collections.mutable`. An `MUnionFind` holds the elements `0` to `n - 1`, each in a group of its own at first: `union` joins two elements' groups, and `connected` says whether two are in one, each in what is, in practice, constant time. It changes in place, so it lives in a `memory` block.

```nanyx
import nanyx/collections.mutable

def together = memory {
  def friends = MUnionFind.create(5)

  MUnionFind.union(friends, 0, 1)
  MUnionFind.union(friends, 3, 4)
  MUnionFind.union(friends, 1, 4)
  MUnionFind.groups(friends)
}

println(together) -- [[0, 1, 3, 4], [2]]
```
# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Union-find: which of a number of elements have been joined into one group, changed in place.

An `MUnionFind` holds the elements `0` to `n - 1`, each in a group of its own at first.
[`MUnionFind.union`](#munionfindunion) joins the groups of two elements, and [`MUnionFind.find`](#munionfindfind) gives the element
that stands for an element's group, so two elements are in the same group when they give the same
one ([`MUnionFind.connected`](#munionfindconnected)). It is what Kruskal's minimum spanning tree, connected components,
and finding which equations make two variables equal need.

Each group is a tree of its elements, each pointing at the one above it. `union` puts the smaller
tree under the larger, and `find` points each element it passes at the one two above it, so the
trees stay so shallow that each call takes time that, averaged over all of them, grows more
slowly than any log: in practice, constant time.

That needs the pointers to change as they are read, so an `MUnionFind` lives in a `memory` block:
every operation requires that block's `Memory`, and it can't leave the block. Give back what you
found, such as [`MUnionFind.groups`](#munionfindgroups), instead. An element that is negative or not below the count
it was made with is a mistake in the program, and crashes it, saying which.

Each function is attached to `MUnionFind`, so with `import nanyx/collections.mutable` it is called
as `MUnionFind.union(groups, 1, 2)`, or as `groups \union(1, 2)`.

## `MUnionFind`

```nanyx fragment
type MUnionFind = [Memory] private (parent: marray(int), size: marray(int), groups: MRef(int))
```

## `MUnionFind.create`

```nanyx fragment
def MUnionFind.create: [Memory] int -> MUnionFind
```

A new union-find of the elements `0` to `count - 1`, each in a group of its own. A `count` of 0
or less makes one with no elements.

## `MUnionFind.length`

```nanyx fragment
def MUnionFind.length: [Memory] MUnionFind -> int
```

How many elements `uf` holds.

## `MUnionFind.groupCount`

```nanyx fragment
def MUnionFind.groupCount: [Memory] MUnionFind -> int
```

How many groups the elements of `uf` are in: as many as there are elements at first, and one
fewer after each [`MUnionFind.union`](#munionfindunion) of two elements that were apart.

## `MUnionFind.find`

```nanyx fragment
def MUnionFind.find: [Memory] MUnionFind, int -> int
```

The element that stands for the group `element` is in: the same for every element of a group,
until a [`MUnionFind.union`](#munionfindunion) joins it to another.

## `MUnionFind.union`

```nanyx fragment
def MUnionFind.union: [Memory] MUnionFind, int, int -> bool
```

Joins the groups of `a` and `b` into one: `true` when they were apart, and `false` when they
were already in the same group, and nothing changes.

## `MUnionFind.connected`

```nanyx fragment
def MUnionFind.connected: [Memory] MUnionFind, int, int -> bool
```

Whether `a` and `b` are in the same group.

## `MUnionFind.groupSize`

```nanyx fragment
def MUnionFind.groupSize: [Memory] MUnionFind, int -> int
```

How many elements are in the group `element` is in, itself among them.

## `MUnionFind.groups`

```nanyx fragment
def MUnionFind.groups: [Memory] MUnionFind -> list(list(int))
```

The groups of `uf` now, each a list of its elements, smallest first, and the groups in the order
of their smallest elements: `[[0, 2], [1], [3, 4]]`.

<!-- End of the generated reference. -->
