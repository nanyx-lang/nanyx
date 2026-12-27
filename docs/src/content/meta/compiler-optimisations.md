---
title: "Compiler optimisations"
description: "How Nanyx improves generated code"
order: 11
---

Nanyx applies compiler optimisations automatically during compilation. These optimisations are intended to make programs faster and smaller without changing program meaning.

# Optimisation model

Nanyx optimisations are implementation details of the compiler pipeline. You should treat them as performance improvements, not language-level guarantees.

In practice this means:

- Your code should remain correct even if a specific optimisation does not apply.
- The exact set of optimisations can evolve between compiler versions.
- Optimisations must preserve observable behaviour.

Tail calls are the exception: a call in tail position never uses up stack. That is a guarantee of the language, not an optimisation, and every compiler version keeps it. See [Tail recursion](../tour/functions#tail-recursion).

It is a guarantee because recursion is how Nanyx loops: `for` needs a collection that already exists, and `while` needs `Memory`, so any other loop is a recursive function, and a loop that may run out of stack depending on its input is no use. It holds for every kind of call, not only a function calling itself: functions calling each other (a state machine, a parser), a closure, a context member, and the continuations a [workflow](../language-guide/workflows) passes. And a rule you can check ("a call in tail position uses no stack") is predictable where an optimisation that applies to some shapes of code is not. The cost is that every backend needs real tail calls. WebAssembly has them; a backend that had to fake them would be slow.

Freeing memory is not an optimisation either: a value is freed as soon as nothing refers to it, by [reference counting](../deep-dives/reference-counting), not left for a garbage collector.

# Typical optimisation areas

Depending on code shape and target backend, the compiler may perform optimisations such as:

- constant folding and simplification,
- [inlining](#inlining) of lambdas called once, handlers and small functions,
- making a loop of [recursion that builds a list](../deep-dives/tail-calls#recursion-that-builds), `[f(x), ...map(rest, f)]`, so that it uses no stack,
- [leaving out overflow checks](#overflow-checks) that can't fail, in a release build,
- dead-code elimination: a function, closure or host member that nothing reaches is not in the program,
- copy elision and reduced temporary allocations,
- reuse in place: a value a `match` takes apart and holds the only reference to is rewritten into a new value of the same size, so mapping over a list nothing else refers to allocates nothing (see [Reference counting](../deep-dives/reference-counting#reuse-in-place)),
- improved passing strategy for values (for example by-value vs by-reference decisions).

For allocation-specific behavior, see [Stack vs heap allocation](../language-guide/stack-vs-heap-allocation).

# Inlining

The compiler replaces a call with the body of the function it calls when that makes the program smaller or lets it simplify what is left: a lambda written where it is called and called once, a small function, and a handler, a function that runs a lambda it is given under a `use`. A function that calls itself, or calls a function that calls it back, is never inlined into that cycle, though its callers may be.

Inlining is what makes a [workflow](../language-guide/workflows) cost nothing. This `proc` block:

```nanyx fragment
proc {
  def a = try getA()
  def b = try getB()

  return a + b
}
```

is a call of `proc` with the block as a lambda, and each keyword is a call of a member of the `Proc` context with the rest of the block as another lambda. Once `proc`, the block, the members and the continuations are inlined, and the matches on what is now known are simplified, what is left is the same code as this `match`, written by hand:

```nanyx fragment
match getA()
  | #some(a) ->
    match getB()
      | #some(b) -> #some(a + b)
      | other -> other
  | other -> other
```

It makes no closures and allocates nothing of its own. So use a workflow wherever it reads better: it is not slower than the code it stands for.

Inlining changes no behaviour. A call in tail position is still one after inlining, and a crash reports the line the code was written on, not the line of the call it was inlined into. A release build inlines across the whole program. A debug build, which `nanyx run` and `nanyx test` make, inlines within each module, and across modules only generic functions and the very smallest ones, so that an edit to one module compiles that module alone: a handler written in another module is called there, not inlined, unless it is generic. A release build also leaves out [overflow checks](#overflow-checks).

# Overflow checks

A `+`, `-` or `*` on `int`s [stops the program](../language-guide/sized-numbers#overflow) when its result doesn't fit an `int`, so each is followed by a check. In a release build (`--release`), the compiler leaves the check out where it can prove the result always fits:

```nanyx
def sumFrom: Array(int), int, int -> int = { xs, i, total ->
  if i < array.length(xs) then sumFrom(xs, i + 1, total + (xs(i) ?? 0)) else total
}

println(sumFrom(Array[3, 4, 5], 0, 0))
```

`i + 1` has no check: `i` is below the array's length there, so there is always an `int` after it. `total + (xs(i) ?? 0)` keeps its check, because the elements could add up to anything. A program that would overflow still stops in the same place, in both kinds of build.

The proof works out the range of values each `int` can have, one function at a time. It learns a range from:

- a literal, or an `if` or `match` that gives one of several values,
- a test on the way to the operator, such as `i < n`, `n > 0 and n <= 100` or `| 1..9 ->`,
- the length of an array,
- what `%` or `//` by a positive number, `int.bitAnd` or a shift gives,
- the `int`s a `for` loop counts through, when it counts between known limits,
- another operator whose operands' ranges are known.

It knows nothing about a parameter that hasn't been tested, what a call gives back unless the call is inlined, or a `mut` cell, whose value can change. Arithmetic on [sized numbers](../language-guide/sized-numbers), such as `Int32`, always keeps its checks. You don't need to add tests to your code to help it: a check is one or two comparisons, so leaving some out makes most programs only a few percent faster.

# Writing optimisation-friendly Nanyx

You usually get the best results by writing clear, idiomatic code first:

- Prefer straightforward expressions over clever micro-optimised patterns.
- Keep data flow explicit (especially around large records).
- Profile real workloads before changing code for performance.

# Future direction

Nanyx is expected to expose more user control over selected performance behaviors over time (for example allocation and passing strategy controls), while keeping automatic optimisation as the default experience.
