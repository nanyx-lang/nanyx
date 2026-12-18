---
title: "Returning tags without allocating"
description: "What is still open about giving a tag with a payload, such as #some(x), without allocating its cell"
order: 26
---

This page keeps what is still open about giving a tag with a payload, such as `#some(x)`, without allocating its cell.
How it is done today is in [Memory management](../deep-dives/memory-management#returning-a-tag-without-its-cell) in the
Deep dives section: a call of a small function is inlined and the tag is matched where it is made, and any other
function that gives one has a second version that returns the tag's code and leaves its payload in a global. It is part
of the [compilation](./compilation) workstream, alongside [Memory management](./memory-management).

# Where it costs

`TagReturnBenchmarks` (`Features/Tags` in the WebAssembly backend's tests, a timing test, which writes its table to a
file) measures the library's functions that give or step through a tag with a payload. Per value, with n = 100,000, at
d6d662816, before [#3638](https://github.com/nanyx-lang/nanyx/issues/3638),
[#3639](https://github.com/nanyx-lang/nanyx/issues/3639) and [#2312](https://github.com/nanyx-lang/nanyx/issues/2312),
and after them:

| Benchmark | Fuel before | after | Allocations before | after |
|---|---|---|---|---|
| `seq.range(1, n)` folded | 1,435 | 1,216 | 5 | 4 |
| `seq.from(1)` taken n and folded | 2,246 | 2,021 | 7 | 6 |
| `Interval.toSeq` folded | 1,628 | 1,301 | 5 | 4 |
| `Interval.loop` over `Interval.of(1, n)` | 233 | 180 | 0 | 0 |
| `Iterable`'s `loop` over an interval, as a `for` calls it | 405 | 166 | 1 | 0 |
| `for` over `Interval.of(1, n)` writing a `mut` | 2,128 | 335 | 6 | 0 |
| `for 1..n` (counts in place) | 48 | 48 | 0 | 0 |
| `Map.get` that finds its key | 1,513 | 1,315 | 1 | 0 |
| `Deque.popFront` until empty | 709 | 709 | 2 | 2 |
| `list.find` in a list of 10 | 1,380 | 663 | 2 | 1 |
| `list.toSeq` folded | 1,271 | 1,271 | 4 | 4 |
| `array.at` (inlined) | 90 | 90 | 0 | 0 |

The `Iterable` row was added with #3639, so its "before" is from just before that change. The `for` loop that writes a
`mut` is after [#3521](https://github.com/nanyx-lang/nanyx/issues/3521) too, which runs it through `loop` rather than
collecting the interval into a list first. Fuel and allocations are what to compare; times vary by tens of nanoseconds
from run to run on a busy machine.

# Open questions

- **A tag with several payload values.** `Deque.popFront` gives `#some(x, rest)`, a cell and a tuple, and its caller's
  pattern takes the tuple apart, so the call keeps the cell. Once
  [#1296](https://github.com/nanyx-lang/nanyx/issues/1296) makes such a tag one cell, its second version could leave
  each value in a slot of its own.
- **A pattern on the payload.** A `match` that tests a payload against a pattern, `#some(3)` or `#some([x, ...])`,
  keeps the cell. Binding the payload from its slot and matching the pattern on it would not.
- **Niches.** A `#some(p)` whose payload is a pointer could be `p` itself, since pointers are never odd, as Rust holds
  `Option<&T>` as a nullable pointer. It would save the cell everywhere, not only in returns, but it is a new layout in
  every place that reads a tag (the files [#2692](https://github.com/nanyx-lang/nanyx/issues/2692) lists), and
  `#some(#none)` would have to stay boxed. It does nothing for an `int` payload, which uses every bit.
- **Tags as values everywhere.** Holding a small union as its parts in fields and lists too, as Rust and Swift do, is
  where this could end. It is a larger layout change, with #2692's.
