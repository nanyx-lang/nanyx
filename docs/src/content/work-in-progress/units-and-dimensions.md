---
title: "Proposal: Units and dimensions"
description: "Compile-time units for numbers"
order: 2
---

> **Status: step 1 and derived dimensions built; dimension variables and exponents open.** Dimensions, their units,
> numbers with units, the arithmetic on them, derived dimensions written with `*` and `/`, printing, `Time` and `Instant`
> are built, and [Units of measure](../language-guide/units-of-measure) describes them ([Units of
> measure](../deep-dives/units) in Deep dives says how the compiler does it). This page keeps what is still open: the
> rest of [Step 2](#step-2-derived-dimensions), [home units](#home-units) with a plain zero, and the
> [open questions](#open-questions).

# Step 2: derived dimensions

Derived dimensions written with `*` and `/` are built: [Derived dimensions](../language-guide/units-of-measure#derived-dimensions)
describes them, and [Units of measure](../deep-dives/units#derived-dimensions) in Deep dives says how. A storage is
written on each part, `Length(float) / Time(float)`, since a part is already a type the parser reads and a type printed
that way reads back as the same type. A derived dimension has units of its own, defined from its parts' units,
`unit kmh: Speed = 1km / 1hr`, which make values of it, and a value of one prints in its parts' default display units,
`1.0m/s` ([Units of a derived
dimension](../language-guide/units-of-measure#units-of-a-derived-dimension)). What is still open:

- **Dimension variables.** `def square: d -> d^2` (spelling open) needs unification that solves equations such as
  `d * d = Length^2`. This is the largest piece of the work; Kennedy's "Types for Units-of-Measure" gives an algorithm
  that fits a Hindley–Milner checker. `Time(a)` already means a `Time` stored as `a`, so a dimension variable needs a
  spelling of its own ([#2817](https://github.com/nanyx-lang/nanyx/issues/2817),
  [#2627](https://github.com/nanyx-lang/nanyx/issues/2627)).
- **Dimensionless dimensions.** A percentage is a plain number in meaning but should not be passed as one, and scaling
  a measured value by it leaves the value's dimension as it was. [Dimensionless units](./dimensionless-units) proposes
  a prelude `Ratio` with `pc`, `bp` and `ppm`.
- **Affine quantities.** `Instant` and `Time` are a point and a distance, and a library type of its own answers it, with
  the operators it attaches: `i - j` is a `Time(int)` and `i + t` an `Instant` (see
  [Instant](../language-guide/units-of-measure#instant)). Temperature has the same shape (a temperature and a temperature
  difference). Open: `i - t`, an instant moved back, which needs a second `-` for other operands, and `t + i`, with the
  measured value on the left, whose type has no `+` for an `Instant`; and whether the language has a general form for
  this, or each is a library type. Who decides that a dimension is affine is settled by [home units](#home-units).

# Home units

A dimension's **home units** are the units declared in the dimension's own module, in any of its `@partial` files.
They decide everything about the dimension, and a unit declared anywhere else is checked against what they decide and
never changes it. That is already the rule for storage: a unit another module declares, `unit tick: Time = 10ns`, never
changes `Time`'s default storage unit, and can't be marked `@baseUnit` or `@storageUnit` (`NYX0287`), since adding a
unit in one module must not change what every `Time(int)` holds ([Units of measure](../deep-dives/units)). This
proposal names the rule and states it once:

- **The home units decide** a dimension's default storage unit, its default display unit, and whether it is on a
  ratio scale, where every unit is a multiple of another and zero is the same value in each, or on an affine scale,
  where a unit has an offset, as `°C` and `°F` do.
- **Any other unit is checked** against those decisions: it must be a whole multiple of the default storage unit, as
  today; it can't be marked `@baseUnit` or `@storageUnit`, as today; and it can't have an offset on a ratio-scale
  dimension, which would be a new error: "`Length`'s units are all ratio units, so a unit declared outside its module
  can't have an offset." On an affine dimension a unit from elsewhere may have one, since that changes no decision.

So whether a dimension is ratio or affine is part of its declaration, and no import changes what code written against
it means.

## A plain zero

Zero is the same value in every unit of a ratio-scale dimension, `0m`, `0mm` and `0km`, so a plain `0` (or `0.0`) is no
more ambiguous than `zero`. On a ratio-scale dimension, a plain `0` is a value of it wherever one is expected:
`| t when t > 0 ->`, `max(t, 0)`, `(timeout = 0)`. Any other number with no unit is still an error, `sleep(500)` among
them, and `zero`, from `Add`, stays the zero of any dimension in generic code.

On an affine scale zero is a choice, the freezing point of water or the epoch, so a plain `0` is an error there:
"`Temperature` is on an affine scale, so `0` needs a unit: `0°C`." A point that is a library type of its own, as
`Instant` is, gets the same answer for free, since it is no measured value: "An `Instant` is a point, so it has no
zero: write `Instant.epoch`, or a value with a unit."

Every dimension today is on a ratio scale, so a plain zero can be built before affine dimensions are. Open: whether a
plain `0` is a pattern too, `| 0 ->`, which, since it is exact in every storage, avoids the trouble with
[units in patterns](#open-questions) that other numbers have.

# Unit symbols

A unit's name is a name today, one that starts with a letter, so the library writes microseconds `us`, and a currency
can't be written with its sign. This proposal lets a unit's name be written with the symbols units are written with:

```
dimension GBP(int)

@baseUnit unit £: GBP
unit p: GBP = 0.01£

def price = 4£ + 99p
```

- **Which symbols.** The Unicode currency symbols (`£`, `€`, `¥`, `₹` and the rest), `°` and `µ`, alone or followed by
  a name's letters, as in `°C` and `µs`. Nothing that is syntax already: `5%` would read as `5 %` the remainder, and
  `$` stays free for the language.
- **Only for units.** These characters make a name only where a unit is named: its `unit` line, after a number, and
  where it is imported or renamed. `def € = 3` stays an error, so names elsewhere are as they are.
- **After the number.** A unit follows its number, `5£`, as every unit does, though `£5` is how a price is written. A
  unit before its number in code is new grammar with nothing else to gain, so it isn't proposed. How a value prints is
  another matter: a unit that prints before its number is part of [how a unit prints](#open-questions) (question 7).
- **An ASCII unit beside it.** Not every keyboard has `£` or `€`, so a library declares a unit spelt in letters beside
  one spelt with a symbol, `unit gbp: GBP = 1£`, and completion offers both.

A currency is a dimension of its own here, as [question 3](#open-questions) suggests, since one currency is no fixed
multiple of another.

# Open questions

1. **Reading a generic time as an `int`.** A host's `sleep` wants whole milliseconds, `t // 1ms`, which is an `a` for a
   `Time(a)`; `Num` turns an `int` into an `a` (`fromInt`) but not back. Either `Num` gains a member that does, or the
   storage of a dimension needs a context of its own. Until then `sleep` takes a `Time(int)`, which every literal of a
   whole number of nanoseconds, `0.5s` included, is when it is passed to it.
2. **Constraining a dimension to a context.** `dimension Bytes(int)` names one type. An angle (`deg` is `pi / 180` of a
   `rad`) has no unit that the others are whole multiples of, so it wants any type with fractions, `Float32` or `float`,
   which would need a constraint by context. Until then it is `dimension Angle(float)`. The spelling of an
   irrational scale, as in `unit deg: Angle = (pi / 180)rad`, is open too.
3. **Currencies.** A currency is not a fixed multiple of another, so `usd` and `eur` are not units of one `Money`
   dimension: each currency is a dimension, or the currency is a value.
4. **Units in patterns.** A number with a unit is not a pattern yet: `| 0ms ->` is a syntax error, and a guard,
   `| == 0ms ->`, compares with one. Open: whether a pattern matches a measured value exactly, which for a `float`
   storage is as fragile as matching a `float`, and whether a range of them, `0ms..1s`, is a pattern.
5. **Dividing two dimensions with the types unwritten.** `def speed = { d, t -> d / t }` reads `/` through `Num`, whose
   `/` takes its operands as one type, so `speed(100cm, 2s)` is a mismatch, which says to write the parameters' types,
   `{ d: Distance(int), t: Time(int) -> d / t }` (#2880). Inferring the quotient instead would read an unwritten `/` and
   `*` through a context of three types, the operands' and the result's, `[Div(a, b, c)] a, b -> c`, with an instance for
   each type with a `Num` and one the compiler derives for each two dimensions. Open: whether that is worth what it
   changes, the type inferred for every unannotated division and which context an operator is read through (see
   [Operators find their context](../language-guide/contexts#operators-find-their-context)).
6. **Dividing two values of one dimension with the types unwritten.** A dimension has no `Num`, since `Num`'s `*` would
   make `m * m` a length, so `def ratio = { a, b -> a / b }` can't take two lengths: `ratio(4cm, 2cm)` is a missing `Num`,
   which says to write the parameters' types (#3238). Giving a dimension `/` through a context would mean splitting
   `Num`'s operators into contexts of their own, which moves which context every operator on a type variable is read
   through. Open: whether that is worth it, and whether question 5's `Div(a, b, c)` would answer this one too.
7. **How a unit prints by default.** Printing picks a unit by fixed rules, the unit after its number, which suits a
   time but not a price: `150p` should print `£1.50`. A dimension or a unit could say which of its units printing picks,
   whether the unit goes before its number, whether a space goes between, how many digits follow the point, and
   whether digits are grouped, with a `format` spec still overriding it. Open: the spelling, whether it belongs to the
   unit or the dimension, whether only home units may set it, and how `"£1.50"` reads back
   ([#3741](https://github.com/nanyx-lang/nanyx/issues/3741)).
8. **A measured value's type description.** For now, `Typed` describes a measured value as its storage, `#int` or
   `#float`, holding its number of default storage units, so the browser host carries a model with a `Time` in it
   across a reload as that number, exactly ([#3836](https://github.com/nanyx-lang/nanyx/issues/3836)). This is an
   interim answer. Open: whether a description of its own, naming the dimension and its storage, should let a `Type`
   match tell a `Time` from an `int`, and let what a description writes, as `browser.carry` does, write it in its units,
   `1500ms`, as `dbg` and the timeline already do.

# Prior art

- **F#** puts the unit in the type: `float<ms>` and `float<s>` are different types, and converting is multiplying by a
  constant. Nanyx puts the dimension in the type, so `sleep` takes any `Time`.
- **Rust's uom** types quantities by dimension and stores them in a default storage unit, as Nanyx does, and is generic over the
  storage type, as Nanyx's dimensions are.
- **Kotlin's `Duration`**, Go's `time.Duration` and Rust's `std::time::Duration` are one dimension stored as whole
  nanoseconds, as a `Time(int)` is.
