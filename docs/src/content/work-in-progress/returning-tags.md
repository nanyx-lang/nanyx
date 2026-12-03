---
title: "Returning tags without allocating"
description: "The plan for giving a tag with a payload, such as #some(x), from a function without allocating its cell"
order: 26
---

This page keeps the plan for returning a tag with a payload, such as `#some(x)`, without allocating it. How tags are
laid out today is in [Memory management](../deep-dives/memory-management) in the Deep dives section. It is part of
the [compilation](./compilation) workstream, alongside [Memory management](./memory-management).

# The problem

A tag without a payload is its own code, an odd `i32`, and is never on the heap. A tag with a payload is a pointer to a
cell of its code and payload, so every `#some(x)` a function gives is an allocation, which the caller usually takes
apart at once and frees.

Within one function this already costs nothing. When a tag is made and matched in the same function, case-of-case
copies the match into each branch that makes it, and the tag is never built
([Inlining](../deep-dives/inlining#simplifying)). So a call of a small function that is inlined allocates nothing:

```nanyx
def after: int -> int = { n ->
  match int.next(n)
    | #some(x) -> x
    | #last -> 0
}
```

compiles to a compare and an add, and so does such a `match` in a tag's or tuple's arguments, as `seq.range` writes
`#next(first, match next(first) ...)`. The allocation is left where the call is not inlined: in a recursive function,
or one over the size limit. Every `map.get` that finds its key allocates a `#some`
([#2312](https://github.com/nanyx-lang/nanyx/issues/2312)).

# Where it costs

`TagReturnBenchmarks` (`Features/Tags` in the WebAssembly backend's tests, a timing test, which writes its table to a
file) measures the library's functions that give or step through a tag with a payload. Per value, with n = 100,000,
at d6d662816:

| Benchmark | Fuel | Allocations | ns |
|---|---|---|---|
| `seq.range(1, n)` folded | 1,435 | 5 | 89 |
| `seq.from(1)` taken n and folded | 2,246 | 7 | 131 |
| `Interval.toSeq` folded | 1,628 | 5 | 94 |
| `Interval.loop` over `Interval.of(1, n)` | 233 | 0 | 16 |
| `for` over `Interval.of(1, n)` writing a `mut` | 2,128 | 6 | 134 |
| `for 1..n` (counts in place) | 48 | 0 | 3 |
| `map.get` that finds its key | 1,513 | 1 | 117 |
| `Deque.popFront` until empty | 709 | 2 | 17 |
| `list.find` in a list of 10 | 1,380 | 2 | 138 |
| `list.toSeq` folded | 1,271 | 4 | 66 |
| `array.at` (inlined) | 90 | 0 | 0 |

Fuel and allocations are what to compare; the times vary by a few nanoseconds from run to run. A `for` whose body
writes a `mut` goes through a sequence collected into a list, which
[#3521](https://github.com/nanyx-lang/nanyx/issues/3521) is about. Each step below gives its before and after from this
benchmark.

# The plan

1. **Inline a call in a constructor's argument**
   ([#3638](https://github.com/nanyx-lang/nanyx/issues/3638)). Done: a call in a chain that is a temporary's value is
   inlined where the temporary is evaluated ([Inlining](../deep-dives/inlining#inlining)). `seq.range(1, n)` folded
   went from 1,435 fuel and 5 allocations a value to 1,216 and 4, and `seq.from(1)` taken and folded from 2,246 and 7
   to 2,027 and 6.
2. **Count through an interval without a tag**
   ([#3639](https://github.com/nanyx-lang/nanyx/issues/3639)). Done: a `for` over an interval calls `Interval.loop`
   specialised on its `Enumerable` and `Ord` members
   ([Specialising on known members](../deep-dives/context-calls#specialising-on-known-members)), and the prelude counts
   with the current value rather than a `#some(a) | #last`, matching `next(x)` at once. `Iterable`'s `loop` over an
   interval, as a `for` calls it, went from 405 fuel and 1 allocation a value to 166 and none; `Interval.loop` from 233
   to 180; and `Interval.toSeq` folded from 1,634 and 5 to 1,301 and 4. A `for` that writes a `mut` went from 2,131 and
   6 to 1,886 and 5, and [#3521](https://github.com/nanyx-lang/nanyx/issues/3521) is the rest of its cost.
3. **A second version that returns the tag's parts**
   ([#2312](https://github.com/nanyx-lang/nanyx/issues/2312)). For what inlining can't reach.

## A second version that returns the tag's parts

A function whose result is a small closed tag union gets a second version that returns the tag's code and its payload
as two WebAssembly results, as a C# method would give them through `out` parameters:

| Result type | Second version returns |
|---|---|
| `#some(string) \| #none` | `(result i32 i32)`: the code, then the string's pointer, or 0 for `#none` |
| `#some(int) \| #last` | `(result i32 i64)`: the code, then the int, or 0 for `#last` |

- **Which version a call uses.** A call whose result is matched at once calls the second version, and the match
  compares the code and binds the payload from the second result, with nothing allocated. Every other use calls the
  existing version, which becomes a wrapper: it calls the second version and builds the cell, so the body is not
  copied. A closure over the function, and an export, use the existing version.
- **Tail calls.** In the second version, a tail call to a function that has a second version too calls that one with
  `return_call`. A tail call to one that has none unpacks the cell it gets.
- **What it needs of WebAssembly.** Multi-value returns are part of WebAssembly 2.0, which the backend writes, and the
  compiler's assembler, `WasmBinary.fs`, already writes function types with several results. A block that leaves
  several values (`if (result i32 i64)`) would be new to it; the second version can keep the parts in locals instead.
- **Reference counting.** A payload on the heap is given to the caller as it would be once the caller had taken the
  cell apart, so the counts don't change.
- **Which unions.** At first, those in which at most one tag has a payload, or every payload has the same width, so
  that the code and one slot hold any of them. A tag with several payload values (`#some(a, Deque(a))`) is a cell and
  a tuple today; once [#1296](https://github.com/nanyx-lang/nanyx/issues/1296) makes it one cell, it can return one
  value more for each.

## Prior art

- **Rust** holds an enum as a value: `Option<i64>` is returned in two registers and never allocated, and
  `Option<&T>` is a nullable pointer (a niche).
- **Swift** passes a small enum split into registers, and packs a multi-payload enum's case into spare bits of its
  payloads.
- **OCaml** holds a constant constructor as an immediate and boxes every constructor with a payload, as Nanyx does;
  it relies on inlining (flambda), and OxCaml adds unboxed types.
- **GHC's worker/wrapper** ("constructed product result") is the second version above: a function that returns a
  constructed value gets a worker that returns its fields unboxed, and a wrapper that builds it. Its SpecConstr
  specialises a recursive function on the constructor it is called with, which step 2 makes unneeded here.
- **Koka and Lean** reuse the cell a match takes apart for one of the same size built after it (Perceus reuse), which
  is why `Interval.loop` allocates nothing today: its `#some` is written into the last one's cell. It still writes the
  cell each step.

# Open questions

- **Niches.** A `#some(p)` whose payload is a pointer could be `p` itself, since pointers are never odd. It saves the
  cell everywhere, not only in returns, but is a new layout in every place that reads a tag (the files
  [#2692](https://github.com/nanyx-lang/nanyx/issues/2692) lists), and `#some(#none)` would have to stay boxed. It
  does nothing for an `int` payload, which uses every bit.
- **Tags as values everywhere.** Holding a small union as its parts in fields and lists too, as Rust and Swift do, is
  where this could end. It is a larger layout change, with #2692's.
