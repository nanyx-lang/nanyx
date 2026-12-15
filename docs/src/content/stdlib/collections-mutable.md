---
title: collections.mutable
description: The collections that change in place, and where to import them from
order: 10.53
---

`nanyx/collections.mutable` is the public module of the collections that change in place. Each lives in a
[memory block](../language-guide/memory), so a function that makes or changes one requires `Memory`:

```nanyx
import nanyx/collections.mutable

def total = memory {
  def items = MList.empty()
  items \add(1)
  items \add(2)
  items \toList \list.sum
}

println(total)
```

It re-exports each of these from the library's file that defines it:

| Collection | What it is | Reference |
| --- | --- | --- |
| `MList(a)` | lists that grow at the end | [mlist](./mlist) |
| `MStack(a)` | stacks changed in place | [mstack](./mstack) |
| `MArray(a)` | fixed-length arrays changed in place | [marray](./marray) |
| `MSlice(a)` | views of part of a mutable array, changed in place | [mslice](./mslice) |

A single mutable cell, `MRef`, is in [`nanyx/memory`](./memory). The immutable collections are in
[`nanyx/collections`](./collections).
