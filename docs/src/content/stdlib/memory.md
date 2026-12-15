---
title: memory
description: MRef, a mutable cell inside a memory block
order: 10.58
---

`nanyx/memory` is the public module of `MRef`, a single value that can be read and replaced in place inside a
[memory block](../language-guide/memory). It re-exports it from [mref](./mref), whose page is its reference:

```nanyx
import nanyx/memory

def counted = memory {
  def count = MRef.new(0)
  count \set(count \get + 1)
  count \get
}

println(counted)
```

The collections that change in place are in [`nanyx/collections.mutable`](./collections-mutable).
