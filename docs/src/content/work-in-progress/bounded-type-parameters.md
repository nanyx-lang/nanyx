---
title: "Proposal: Bounded type parameters"
description: "What is still to come for generic types whose parameters must have certain contexts"
order: 2
---

> **Status: mostly built.** A type can write a bound, `type [Num(a)] Length(a) = (base: a)`; an argument outside it is
> an error; a function's signature that names the type requires the bound without writing it; and a type that holds
> one has its bound ([Bounded types](../advanced/contexts#bounded-types), and how the compiler does it in
> [Bounded types](../deep-dives/bounded-types)). This page is what is still to come.

# Why

[Units and dimensions](./units-and-dimensions) needs this. A dimension is a type generic in its storage, and its
storage always has a `Num`: a function that takes a `Time` is checked as one that requires `Num` of the `Time`'s
storage. That rule belongs to `dimension` alone today, in `DimensionSignatures`. With bounds, `dimension Time` can
declare a `type [Num(a)] Time(a)`, and the rule can be the bounds' one. Libraries get the same for their own types: a
`Ratio(a)` over any number, or a `Histogram(k)` over keys that have an `Ord`.

A bound is implied rather than written again on every function, because a bound that is checked but not implied must be
repeated everywhere: Haskell's `data Num a => Length a` was like that, and was deprecated for it, and Rust's
`struct Length<T: Num>` is like that for every `impl`, which its implied-bounds work sets out to fix. Swift infers a
function's requirements from the generic types in its signature, as Nanyx now does.

# Decided

- **A bound grants nothing.** It is never in scope in the type's body, its values carry no instance, and it must apply
  each context to the type's own parameters (`type [Console] Hide(a)` is NYX0326). An implied bound is required of the
  callers, as if written.
- **A bound takes only the type's own instance.** An instance a `use` loads can have effects, which an implied bound
  would require of every caller without the signature showing it. So a bound is met only by an instance the type gives
  itself: one made of its attached definitions, or the compiler's own for a well-known context.

# What is still to come

The first three are [#3345](https://github.com/nanyx-lang/nanyx/issues/3345).

- **Lambdas.** A lambda's parameter annotated `l: Length(a)` doesn't imply the bound yet; a def's type, top-level,
  local or attached, does.
- **Synthesized instances.** A context instance synthesized from a bounded type's attached definitions, as an
  `Add(Length(a))` is from an attached `zero` and `+`, should exist only for an `a` with `Num`.
- **Seeing where it comes from.** Hover and `nanyx check` write an implied context out, as if written, but don't mark
  it as implied by the type that gives it. An error about a missing `Num(a)` that a bound implies should say which
  type in the signature implied it, and NYX0327 on a type that inherits its bound, `Span(string)`, should say which
  type it inherits it from.
- **Dimensions.** `dimension Time` declares a `type [Num(a)] Time(a)`, and the storage rule in `DimensionSignatures`
  becomes this one.

# Open questions

1. **Bounds that aren't contexts.** An angle wants any storage with fractions, `F32` or `float`: a storage whose
   `Num`'s `fraction` is itself. That is an equality between types, which a context list cannot write, so
   [Units and dimensions](./units-and-dimensions#open-questions) keeps `dimension Angle(float)` until something can.
2. **Bounds on a context's parameters.** Whether a context, too, can write `context [Ord(k)] Index(k) = (...)`, so
   that an instance of `Index(k)` exists only for keys with an `Ord`, and whether that bound is implied in the same
   way. Today a context's bound is NYX0326.
3. **Associated types in a bound.** Whether `type [Iter(c)] Walker(c) = (source: c, last: Iter(c).elem)` should let
   a type's fields name an associated type of its bound.

# Related

- [#2788](https://github.com/nanyx-lang/nanyx/issues/2788): contexts in front of a bare type variable, as in
  `(val: [ToString(a)] a)`, are accepted and do nothing. That syntax reads as a requirement on using the value, not as
  a bound, and should be an error.
- A value that hides its type and carries its instance is a different feature, an
  [existential type](./existential-types).
