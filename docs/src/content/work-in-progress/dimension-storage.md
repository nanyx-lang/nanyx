---
title: "Proposal: Every dimension has a default storage"
description: "A dimension written without its storage means its default storage, not a hidden type parameter"
order: 2.5
---

> **Status: proposal.** Nothing here is built. It changes how [Units of measure](../language-guide/units-of-measure)
> reads a dimension written without its storage.

Today a dimension written without its storage, `Time` or `Mass`, stands for a storage that isn't written anywhere.
In a signature it is a hidden type variable that requires `Num`. In a type's field it is a hidden parameter of the
type. This proposal makes it mean one thing everywhere: **the dimension's default storage**, which its declaration
names. A different storage is still allowed, but it has to be written.

```nanyx fragment
dimension Mass  -- stored as a float, the default when none is written

@baseUnit unit kg: Mass
unit g: Mass = 0.001kg

type Product = (sku: string, weight: Mass)  -- weight is a Mass(float); Product has no parameters

def isWeightless: Product -> bool = { p -> p.weight <= 0kg }  -- float has Ord, so nothing more to write
```

# Why

The hidden storage is behind most of the trouble with units in real code. These came up rewriting nanyx-10k to use
units:

- **Types pick up a parameter that nobody wrote.** `type Product = (sku: string, weight: Mass)` is generic in the
  weight's storage (#3984), so the type shows up as `Product(int)` in hovers and messages, and a function that prints
  the field has to write `[ToString(a)] Product(a)`.
- **A signature adds `Num` but not `Ord`.** `def f: Mass -> bool = { m -> m <= m }` is `NYX0205: Missing context
  'Ord(a)'`. The fix is to write `[Ord(a)] Mass(a) -> bool`, at which point the short form has bought nothing.
- **Literals have to guess.** A literal's storage comes from what the code around it expects. When nothing expects one,
  the literal is an `int` if it's a whole number of default storage units and a `float` if it isn't, so `0.5s` is an
  `int` and `0.25ns` is a `float`. Beside a value of generic storage, `0kg` is read as `zero` and `5kg` as
  `fromInt(5)`, which is where PR #4286's bug came from: inside `proc`, `zero` was the block's own.
- **A field's storage settles in surprising places.** In `def check: Request -> _`, a `0.0ms` in the body fixes the
  hidden storage, so `check` takes only a `Request(int)`, though its signature reads as taking any `Request`.

Each item needs its own rule and diagnostic, and fixing one has turned up the next.

# The design

## Declaring a dimension

A dimension's declaration names its default storage: `dimension Bytes(int)`. A dimension declared without one is
stored as a `float`, `dimension Mass`, because most physical quantities are fractional. The prelude declares
`dimension Time(int)`, so a time is still an exact whole number of nanoseconds unless the code says otherwise.

The storage must still be a number type ([NYX0290](../standard-tools/errors#nyx0290)).

## Writing a dimension in a type

- `Mass` means `Mass(float)`, and `Time` means `Time(int)`, wherever they are written: in a signature, a field, a
  value's type, or an `@extern`.
- `Time(float)` is a time stored as a `float`. The games in `examples/` use it for frame slices
  (`def slice: Time(float) = 4.0ms`), and they keep doing so.
- `Time(a)` is generic in its storage, and the function requires what it uses of `a`, as for any type variable. To
  keep that short, a signature that writes `Time(a)` requires `Num(a)` and `Ord(a)` without writing them (open
  question 1).

There are no hidden parameters. `type Request = (url: string, timeout: Time)` has a `timeout` of `Time(int)`, and a
type that wants a generic storage says so: `type Sample(a) = (at: Time(a), value: float)`.

## Literals

A number with a unit is of the storage the code around it expects. When nothing expects one, it is of its dimension's
default storage. A literal that isn't a whole number of default storage units in an `int` storage is an error, as it
already is beside a `Time(int)`:

```nanyx fragment
def t = 0.5s              -- Time(int), 500_000_000ns
def u: Time(float) = 0.25ns
def v = 0.25ns            -- error NYX0201: '0.25ns' is 1/4 of a 'ns', ... write it as a Time(float)
```

The error says to write the type, `def v: Time(float) = 0.25ns`. Beside a value of a generic storage `a`, a literal is
still `zero` or `fromInt` of `a`, as for a plain number beside a value of a type variable.

## Derived dimensions

A derived dimension's parts share one storage, as today. Its default storage is its parts' default when they agree:
`dimension Area = Length * Length` is a `float`. When they don't, as for `dimension Speed = Length / Time` (a `float`
over an `int`), the declaration names it, `dimension Speed(float) = Length / Time`. Without that it is an error. In a
type, `Speed` is then `Length(float) / Time(float)`.

A quotient written in a type with no storage, `Length / Time`, has the same rule: it is the parts' shared default, or
an error asking for a storage.

# What goes away

- **Hidden storages.** The implicit storage variable and the `_` that `DimensionSignatures` writes in a signature,
  and `TypeDefInfo.WrittenParameters` with the hidden parameters of types whose fields are dimensions alone (#3984,
  `TypeResolution.hiddenStorages` and `withHiddenArguments`). Also the message in `InterpolationHoles` that tells
  someone to write a storage they never saw.
- **The `int`-or-`float` guess** for an unexpected literal in `NumericLiterals`: the default storage replaces it.
- **"Constrained" dimensions.** `dimension Bytes(int)` stops meaning "only `int`" and means "`int` unless written", so
  `Bytes(float)` is allowed and [NYX0294](../standard-tools/errors#nyx0294) is retired.
  [NYX0293](../standard-tools/errors#nyx0293) stays, for a written `Time(a)` in an `@extern`'s result that no
  parameter fixes, which is just an unbound type variable.

# Migration

1. **Prelude.** `dimension Time` becomes `dimension Time(int)`. `Instant`, `Clock`, and `nanyx.http` already write
   `Time(int)`, which now can be just `Time`.
2. **Examples.** The games' `Time(float)` and `Speed(float)` stay as written. Their derived dimensions gain a storage
   on the declaration where the parts disagree. A `Time(int)` can be shortened to `Time` in a later formatting-only
   PR.
3. **Docs.** Rewrite "Dimensions in types" and "Numbers with units" on
   [Units of measure](../language-guide/units-of-measure), update the error reference, and regenerate the stdlib
   pages.
4. **Tests.** The tests for hidden field storages (`DimensionFieldTests`) and for a dimension with no storage in a
   signature (`DimensionTypeTests`) are rewritten for the new reading. The literal tests in `UnitLiteralTests` keep
   their expected-type cases and drop the guessing ones.

This is a breaking change to the language. Nothing outside this repository relies on it yet.

# Open questions

1. **What a written `Time(a)` implies.** Today a signature naming a dimension implies `Num` of its storage. With no
   hidden storage, should `Time(a)` imply `Num(a)` and `Ord(a)`, which every storage has, or nothing, as any other
   type variable? Implying both keeps generic unit code short. Implying nothing is one less special rule.
2. **The default for a dimension declared without a storage.** `float` is the friendliest for physical units. The
   alternative is to require a storage on every declaration, which is explicit but adds noise to the common case.
3. **`Time`'s default.** `int` keeps `Instant` arithmetic exact and is what `Clock` and `nanyx.http` already take, but
   a game's frame time reads more naturally as a `float`. `Time(float)` still covers games, so `int` is the
   recommendation.
4. **Mixing storages in a product or quotient.** `slideSpeed * span`, with a `Speed(float)` and a `Time(int)`, is a
   mismatch today, and stays one. Should `*` and `/` between measured values convert an `int` storage to a `float`
   one? That's an implicit conversion, which Nanyx otherwise avoids.
