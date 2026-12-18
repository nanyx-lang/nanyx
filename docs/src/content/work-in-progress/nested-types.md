---
title: "Nested types"
description: "Compiling a recursive type that holds itself at larger type arguments, as a finger tree does"
order: 41
---

> **Status: planned.** The type checker accepts nested types. The WebAssembly backend reports `NYX0301` when it meets
> one ([#3631](https://github.com/nanyx-lang/nanyx/issues/3631)). This page is the plan for compiling them.

A *nested type* is a recursive type that holds itself at larger type arguments. A finger tree is the best known one:
its middle holds nodes of what the tree holds, so the type itself keeps the tree balanced.

```nanyx skip=#3631
type Node(a) = #node2(a, a) | #node3(a, a, a)
type Digit(a) = #one(a) | #two(a, a) | #three(a, a, a) | #four(a, a, a, a)
type Finger(a) = #empty | #single(a) | #deep(Digit(a), Finger(Node(a)), Digit(a))

def pushFront: Finger(a), a -> Finger(a) = { tree, x ->
  match tree
    | #empty -> #single(x)
    | #single(y) -> #deep(#one(x), #empty, #one(y))
    | #deep(front, middle, back) ->
      match front
        | #four(b, c, d, e) -> #deep(#two(x, b), pushFront(middle, #node3(c, d, e)), back)
        | #three(b, c, d) -> #deep(#four(x, b, c, d), middle, back)
        | #two(b, c) -> #deep(#three(x, b, c), middle, back)
        | #one(b) -> #deep(#two(x, b), middle, back)
}

println(pushFront(pushFront(#empty, 1), 2))
```

`Finger(int)` holds `Finger(Node(int))`, which holds `Finger(Node(Node(int)))`, and so on. A function over one calls
itself at a larger type each level down: `pushFront` at `int` calls `pushFront` at `Node(int)`. This is called
*polymorphic recursion*. Other nested types are perfectly balanced trees, `#node(T((a, a)))` inside `T(a)`, and syntax
trees whose variables are counted by type, `#lambda(Term(#some(a) | #none))` inside `Term(a)`.

# Why the backend can't compile them today

The backend lowers each generic definition once for each set of types it is called at, and each recursive type to a
group of the types it holds ([Recursive types](../deep-dives/recursive-types#compiling)). A nested type's group has
no end, and a polymorphically recursive function would need a lowering for each level. Both are capped (64 types in a
group, 64 specialisations of a definition), but a nested type's types grow at each step: twice as large for
`T((a, a))`, five times for `Finger(Node(a))`. So the group never reached its cap, and the backend never finished. It
now reports `NYX0301` as soon as a type's definition names itself at a larger argument
(`CoreIrLowerTypes.namesItselfAtLargerArguments`).

Past a definition's cap on specialisations, the backend already calls one more specialisation with its type
arguments' values boxed ([Memory management](../deep-dives/memory-management)). That doesn't help here. A value of
`Finger(int)` and one of `Finger(Box)` are laid out differently, and converting between them rebuilds the whole tree
(`CoreIrLowerBoxes.recursiveConverterFunction`). Each `pushFront` would then take time in proportion to the size of the
tree, where it should take constant time.

# The plan

Give a nested type one layout, whatever it is applied to, and compile a polymorphically recursive function once.

1. **One layout per nested type.** A nested type at any arguments is lowered as if each argument were `Box`:
   `Finger(int)`, `Finger(Node(int))` and `Finger(Node(Node(int)))` are all `Finger(Box)`, a group of one type, whose
   values hold each element boxed. The group has an end, so its IR type is a plain `IrRecursive`, and converting
   between two of the family is nothing.
2. **Box where a value goes in, unbox where it comes out.** Building a tag of a nested type (`#single(x)` at
   `Finger(int)`) boxes each payload whose type holds a type argument, and a `match` that takes one apart unboxes it.
   Where a payload is the nested type itself, at whatever arguments, it is passed as it is. This is the work
   `CoreIrLowerBoxes.convert` already does for a context member's own type variables, applied at constructors and
   patterns rather than at calls.
3. **One lowering of a polymorphically recursive function.** A call of a definition from inside its own specialisation,
   at type arguments that hold the ones it is lowered at, is lowered at boxed type arguments at once, rather than after
   64 specialisations. Its arguments of the nested type need no conversion, by step 1. Its arguments of the bare type
   variable are boxed, as `boxedCalling` does now.
4. **Lift `NYX0301`.** `namesItselfAtLargerArguments` then chooses the uniform layout instead of reporting an error,
   and the examples on this page run.

# Open questions

- **Which arguments go in boxes.** Only those the type nests (`a` in `Finger(a)`), or all of a nested type's
  arguments? Boxing only the nested ones keeps other arguments, such as a measure's type, unboxed.
- **What boxing costs.** Each element of a nested type is a box, a closure block (see `CoreIrLowerBoxes`), so an
  `int` in a `Finger(int)` costs an allocation. A box that holds a value in place, without a closure, would make that
  cheaper, and would help the existing boxed specialisations too.
- **Reuse in place.** A `match` that takes apart a uniform node and builds one of the same shape should still reuse
  its cell. Unboxing and boxing again around it must not count as a new reference.
- **`dbg`, `toString` and `==`.** Derived instances walk a value by its type. On a nested type they must walk the
  uniform layout, unboxing as they go, without unfolding the type without end.

# What waits on it

- **A finger tree in the standard library.** Until nested types compile, one can be written over a single
  uniform tree type instead, `#leaf(a) | #node2(m, Tree(a), Tree(a)) | #node3(m, Tree(a), Tree(a), Tree(a))`, with
  the same algorithms and costs. Its balance is then kept by its own code rather than by its type.
- **Ropes, indexed sequences and interval trees built on a finger tree**, through a measure context (a measure of
  each element, with a `zero` and a `+`).
