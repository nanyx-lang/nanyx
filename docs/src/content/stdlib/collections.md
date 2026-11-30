---
title: collections
description: The immutable collections, and where to import them from
order: 10.4
---

`nanyx/collections` is the public module of the immutable collections. Import it to use any of them:

```nanyx
import nanyx/collections

def stack = Stack[2, 1] \push(3)
def queue = Queue[1, 2] \enqueue(3)

println(stack)
println(queue)
println([1, 2, 3] \map { x -> x * 2 })
```

It re-exports each of these from the library's file that defines it. Each collection's functions are attached to its
type, so they come with it:

| Collection | What it is | Reference |
| --- | --- | --- |
| `list(a)` | indexed lists | [lists](./prelude-lists) |
| `seq(a)` | lazy sequences, ranges among them | [sequences](./prelude-sequences) |
| `map(k, v)`, `set(a)` | key/value lookup and membership | [maps and sets](./prelude-maps) |
| `Array(a)` | fixed-length arrays read by index in constant time | [array](./array) |
| `Slice(a)` | views of part of an array, which share its storage | [slice](./slice) |
| `Stack(a)` | immutable stacks, last in, first out | [stack](./stack) |
| `Queue(a)` | immutable queues, first in, first out | [queue](./queue) |
| `Trie(k, v)`, `StringTrie(v)` | maps whose keys are sequences, with prefix queries | [trie](./trie) |

`list`, `seq`, `map` and `set` are in the [prelude](./prelude) too, so they are in scope everywhere without an import.
The collections that change in place are in [`nanyx/collections.mutable`](./collections-mutable).
