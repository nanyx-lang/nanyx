---
title: "Proposal: Bounded type parameters"
description: "Generic types that exist only for type arguments with certain contexts"
order: 2
---

> **Status: partly built.** A type can write a bound, `type [Num(a)] Length(a) = (base: a)`, and a concrete argument
> outside it is an error where the type is written and where its constructor makes one
> ([Bounded types](../advanced/contexts#bounded-types), [#3338](https://github.com/nanyx-lang/nanyx/issues/3338)).
> This page is what is still to come, chiefly the implied bound. Its code is proposed, and the compiler doesn't read it
> yet.

**The bound will be implied.** A def whose type mentions `Length(a)` will require `Num(a)` without writing it, so the
two signatures below will be the same:

```nanyx fragment
def total: list(Length(a)) -> Length(a)
def total: [Num(a)] list(Length(a)) -> Length(a)
```

# Why

[Units and dimensions](./units-and-dimensions) needs this. A dimension is a type generic in its storage, and its
storage always has a `Num`: a function that takes a `Time` is checked as one that requires `Num` of the `Time`'s
storage. As that page stands, the rule belongs to `dimension` alone. A library that wants the same of its own types,
a `Ratio(a)` over any number or a `Histogram(k)` over keys that have an `Ord`, has no way to say it, and the
standard library's types should use the features users have. With bounds, `dimension Time` declares a
`type [Num(a)] Time(a)`, and the rule is this page's.

# Bounds are implied, not stored

A bounded type stores nothing extra. A `Length(int)` is the record `(base: int)` at run time, with no instance in it.

Nothing needs storing because `a` is part of the type. Every signature that holds a `Length(a)` can see `a`, so the
instance comes from where `a` is known, as it does for any `[Num(a)]` function: at a call with a `Length(int)`, the
`Num(int)` is found at the call, and generic code passes its own on. The implied requirement can always be met,
because a `Length(a)` can only exist where `Num(a)` holds.

That is what makes a bound worth writing. A bound that is checked but not implied must be written again on every
function that mentions the type. Haskell's `data Num a => Length a` was like that, and was deprecated for it; Rust's
`struct Length<T: Num>` is like that for every `impl`, which its implied-bounds work sets out to fix. Swift infers a
function's requirements from the generic types in its signature, as this page proposes.

A bound grants nothing, and that stays so when it is implied: a def that mentions `Length(a)` requires `Num(a)` of its
callers, as if written, so a context only ever comes from the caller that supplies it. A bound can't name a context
none of the type's parameters is given (`type [Console] Hide(a)` is NYX0326), and it is never in scope in the type's
body.

**A bound takes only the type's own instance (decided).** An instance a `use` loads can have effects, and an implied
bound would require it of every caller without the signature showing it. So a bound is met only by an instance the
type gives itself: made of its attached definitions, or the compiler's own for a well-known context. This is built for
concrete arguments (NYX0327); when the bound is implied, an instance for a type variable must come the same way, from
the type it turns out to be at each call.

A value that hides its type and carries its instance instead, such as a list of things that can each be printed,
is a different feature (an [existential type](./existential-types)) and not part of this proposal. A record of
functions does that job today:

```nanyx fragment
type Printable = (show: () -> string)

def printable: [ToString(a)] a -> Printable = { x -> Printable(show = { toString(x) }) }
```

# What is still to come

- **Implied bounds.** A def's type, a lambda's parameter annotated `l: Length(a)`, and a local def's type imply the
  bound of each bounded type they mention.
- **Type variables checked.** `Length(b)` in a signature that neither writes nor implies `Num(b)` is an error; today
  only concrete arguments are checked.
- **Record literals.** A record literal checked against a `Length(a)` requires the bound, as the constructor does.
- **Types that hold one.** A type whose definition mentions `Length(a)` with `a` one of its own parameters has the
  bound too, without writing it: `type Span(a) = (start: Length(a), end: Length(a))` is a `[Num(a)] Span(a)`, and
  `Span(string)` is an error that says why.
- **Attached definitions and instances.** A definition attached to a bounded type is checked with the bound in scope,
  so `Length.add: Length(a), Length(a) -> Length(a)` can use `+` on the `base`s. A context instance synthesized from
  attached definitions, as an `Add(Length(a))` is from an attached `zero` and `+`, exists only for an `a` with `Num`.
- **No storage in the result alone.** `() -> Length(a)` implies `Num(a)` with nothing at a call to say what `a` is,
  which is already an error ([NYX0236](../advanced/contexts)); the type-argument rule for a type variable only the
  result names (#2531) applies unchanged.
- **Dimensions.** `dimension Time` declares a `type [Num(a)] Time(a)`, and the storage rule in `DimensionSignatures`
  becomes this one.

# Seeing the bound

An implied requirement is easy to miss, so the tools will show it:

- **Hover** on a def shows its type with the implied contexts written out, marked as implied by the type that gives
  them.
- **An error** about a missing `Num(a)` that a bound implies says which type in the signature implied it.
- **The formatter** leaves signatures as they are written. It neither adds the implied contexts nor removes ones
  written by hand, and writing one by hand is not an error.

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
- [Units and dimensions](./units-and-dimensions), whose storage rule this generalises.
