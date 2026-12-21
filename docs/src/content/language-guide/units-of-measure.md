---
title: "Units of measure"
description: "Numbers with units, checked at compile time: dimensions, units, arithmetic, and points in time"
order: 3.7
---

A number can carry a unit: `500ms`, `2km`, `50MiB`. The compiler checks the units, so a length is never added to a time,
and a function says what it takes: `sleep` takes a time, not "an `int` of milliseconds". The checks cost nothing at
run time: a time is stored as the number it is in nanoseconds, and the units are gone once the program has been
checked.

```nanyx
def timeout = 1min + 30s
println(timeout)
println(timeout / 1s)
println(timeout // 1min)
-- 90s
-- 90.0
-- 1
```

# Dimensions and units

A **dimension** is a kind of quantity: `Time`, `Length`, `Bytes`. A dimension is a type, generic in the number that
stores it, as a `[Num(a)]` function is generic in its number type: `500ms` and `0.5s` are a `Time(int)` and `0.25ns` a
`Time(float)`.

A **unit** is a named scale within one dimension: `ns`, `ms`, `s`. Units make values, `500ms`, and read them back,
`t / 1s`, but are never part of a type: a function takes a `Time`, not a time in milliseconds.

The prelude declares `Time` and its units, so every module sees them, on every host, as it sees `int`: `ns`, `us`, `ms`,
`s`, `min`, `hr` and `d` (see [prelude: time](../stdlib/prelude-time)). Months and years are not units, as their
lengths vary.

A module declares a dimension of its own with `dimension`, and its units with `unit`:

```nanyx
dimension Length(float)

@baseUnit unit m: Length
unit km: Length = 1_000m
unit mm: Length = 0.001m

dimension Bytes(int)

@baseUnit unit B: Bytes
unit KB: Bytes = 1_000B
unit KiB: Bytes = 1_024B

def walk = 2km + 350m
println(walk)
println(5mm)
println(2KiB)
println(50.5KB)
-- 2.35km
-- 5.0mm
-- 2KiB
-- 50500B
```

- **Dimensions.** `dimension Time` declares a dimension that any number type can store. `dimension Length(float)`
  constrains one to a storage: a `Length` is always a `float`, and a `Bytes` an `int`. The storage must be a number
  type ([NYX0290](../standard-tools/errors#nyx0290)).
- **Units.** One unit of a dimension is no multiple of another, `unit m: Length`, and every other unit is a constant
  multiple of a unit of the same dimension, so of that one in the end. The multiple need not be whole, and the first
  unit need not be the smallest: `mm` is `0.001m`. A dimension with no units, or with two that are no multiple of
  another, is an error ([NYX0286](../standard-tools/errors#nyx0286)), and so are units defined in a circle, or in another
  dimension's units ([NYX0288](../standard-tools/errors#nyx0288), [NYX0289](../standard-tools/errors#nyx0289)).
- **The default storage unit.** A dimension's values are stored as a number of its **default storage unit**: the largest
  unit that every unit declared with the dimension is a whole number of. It is usually the smallest, `mm` above, but
  not always: with `mm` and `inch = 25.4mm`, an inch is no whole number of millimetres, so no declared unit is one, and
  the compiler makes one up, `0.2mm`. It has no name, so a value that is a whole number of no unit is written as an exact
  decimal of the smallest unit it is one of, `2.6mm`. `@storageUnit` marks it by hand,
  `@storageUnit unit ns: Time`, so that adding a smaller unit is an error rather than a change to what every value
  holds ([NYX0300](../standard-tools/errors#nyx0300)).
- **The default display unit.** `@baseUnit` marks the unit a dimension is written in when no other unit is chosen, as
  zero is: `0m`. It may be a multiple, as `m` is of `mm`, and is optional: a dimension with no `@baseUnit` is written in
  its default storage unit, or, if that is made up, in the smallest unit it is a decimal of. A dimension has at most one of each mark ([NYX0287](../standard-tools/errors#nyx0287)).
- **Units are names of their own kind**, apart from values and types: `500ms` means the unit `ms` even where a value
  named `ms` is in scope. `dimension` and `unit` are not reserved words either: they begin a declaration only at the
  start of a top-level line, with a name after them.
- **Exporting and importing.** A module exports dimensions and units as it does types, with `export` before the
  declaration, and an import brings in the units its module exports, unqualified, or only those it selects:
  `import physics as (Length, m, km)`. A module's own unit, or an imported one, is the one its name means there, over
  the prelude's. A module can add units to a dimension another declares, `unit tick: Time = 10ns`, but each must be a
  whole number of the dimension's default storage unit, so that it doesn't change what a value holds
  ([NYX0300](../standard-tools/errors#nyx0300)), and it can't mark them ([NYX0287](../standard-tools/errors#nyx0287)).

The default storage unit is what a dimension's values can hold exactly. `Time`'s is `ns`, so a `Time(int)` holds every
whole number of nanoseconds for about 292 years either side of zero, and sums of whole units are exact: `100ms + 200ms
== 300ms`. Every unit declared with a dimension is a whole number of its default storage unit, so a `Length(float)`
holds `5mm` as exactly `5.0`.

# Numbers with units

A number followed by a unit with no space between them is one literal: `500ms`, `1_000ns`, `0.5s`, `1.5e3ms`. Its type
is the unit's dimension, and the compiler scales it to the default storage unit: `0.5s` is stored as `500_000_000`. `100 ms`, with
a space, is the number `100` followed by the name `ms`.

A literal's storage is the one the code around it expects, as a plain number's type is. Where nothing expects one, it
is the constrained dimension's, or else an `int` when the literal is a whole number of default storage units that fits
one, and a `float` when it isn't. How the number is written doesn't matter: `0.5s` and `500ms` are both 500_000_000
nanoseconds, so both are a `Time(int)`, and `0.25ns` is a `Time(float)`. Literals of one storage, as in `2.0 * 1.5s`
or `[0.5s, 0.25ns]`, are a `float` together if one of them must be. A whole number is stored as a `float` where a
`float` is expected: `def v: Time(float) = 500ms`.

```nanyx
def t = 0.5s
def u = 500ms
def v: Time(float) = 500ms
def w = 0.25ns
println(t)
println(u == t)
println(v)
println(w)
-- 500ms
-- true
-- 500.0ms
-- 0.25ns
```

A program doesn't mix two storages by accident, and in an `int` storage a literal must be a whole number of default
storage units:

```nanyx
def t: Time(float) = 0.5s
def u = 500ms
def both = t + u  -- error NYX0201: 'float' vs 'int'
def x: Time(int) = 1.5ns  -- error NYX0201: '1.5ns' is 3/2 of a 'ns', which is no whole number of 'ns', ...
```

A number with no unit is never a measured value, so `sleep(500)` is an error: write `sleep(500ms)`. `zero`, from `Add`,
is the zero of any dimension. A number with a unit is not a pattern: compare with one in a guard, `| == 0ms ->`.

# Dimensions in types

A dimension is written with its storage, as `Time(a)` or `Time(float)`, or without it, as `Time`. Those a function is
passed that are written without one share one storage, and those in its result are of whatever storage its body makes
them, as a [`_`](../tour/type-inference-and-annotations#partial-annotations) there is:

```nanyx fragment
def isLong: Time -> bool  -- [Num(a)] Time(a) -> bool
def overlap: Time, Time -> bool  -- [Num(a)] Time(a), Time(a) -> bool
def total: list(Time) -> Time  -- [Num(a)] list(Time(a)) -> Time(a), from its body
```

So `overlap(t, u)` is an error for a `t` stored as an `int` and a `u` stored as a `float`. Writing the storages says
otherwise: `Time(a), Time(b)` takes two, and in `Distance(a), Time` the bare `Time` has a storage of its own, apart from
`a`. A signature that names a dimension requires `Num` of its storage without writing it. A function with no body to say
what its result is, as an [`@extern`](../tour/attributes#extern) has, writes a storage its parameters fix, or a number
type, in its result ([NYX0293](../standard-tools/errors#nyx0293)). A constrained dimension is written without a storage,
`Bytes`, since it has only one ([NYX0294](../standard-tools/errors#nyx0294)).

A type whose field is declared at a dimension alone is generic in that field's storage, as in a parameter it doesn't
write. Each value of it has a storage of its own, in its own module and in any that imports it:

```nanyx
type Request = (url: string, timeout: Time)

def quick = Request(url = "a", timeout = 3s)
def slow = Request(url = "b", timeout = 1.5s)
println(quick.timeout)
println(slow.timeout)
-- 3s
-- 1500ms
```

The type is written without its storage, `Request`, wherever nothing names it. A function that needs a context of it,
as one that prints the field does, writes it as the type's last argument, and requires the context there:

```nanyx
type Request = (url: string, timeout: Time)

def describe: [ToString(a)] Request(a) -> string = { r ->
  "{r.url} times out after {r.timeout}"
}

println(describe(Request(url = "a", timeout = 3s)))
-- a times out after 3s
```

A measured value is written the same in such a function as at the storage it is given: `3s`, not a count of its
storage unit. Hover and messages write the storage the same way, only where a context names it. A function that prints
the field with its type left out is inferred to be one of these:

```nanyx
type Request = (url: string, timeout: Time)

def describe = { (r: Request) -> "{r.url} times out after {r.timeout}" }

println(describe(Request(url = "a", timeout = 3s)))
-- a times out after 3s
```

# Arithmetic

`+`, `-` and the comparisons take two values of one dimension, and `*` and `/` scale one by a plain number of its
storage. A value divided by another of its dimension is a plain number: how many of the one are in the other. `/` is
fractional division and `//` floored, as on numbers ([Num(a)](./contexts#numa)), so a function that halves a time says
which it means:

| Expression | Type | |
|---|---|---|
| `a + b`, `a - b`, `-a` | `Time(a)` | Both `Time(a)` |
| `a == b`, `a < b`, ... | `bool` | Both `Time(a)` |
| `a * n`, `n * a` | `Time(a)` | Scaling by an `a` |
| `a / n` | `Time(fraction)` | A `Time(int)` divided by `2` is a `Time(float)` |
| `a // n` | `Time(a)` | Floored to a whole number of default storage units |
| `a / b` | `fraction` | How many `b`s in `a`, with the fraction: `t / 1s` |
| `a // b` | `a` | How many whole `b`s in `a`: `t // 1s` |
| `a % b` | `Time(a)` | What is left: `-1500ms % 1s` is `500ms` |

```nanyx
def half: Time(a) -> Time(fraction) = { t ->
  t / 2
}

def halfDown: Time(a) -> Time(a) = { t ->
  t // 2
}

def total: list(Time(a)) -> Time(a) = { ts ->
  list.sum(ts)
}

println(half(3ns))
println(halfDown(3ns))
println(total([100ms, 200ms, 1s]))
println(-1500ms // 1s)
println(-1500ms % 1s)
println(1s > 999ms)
-- 1.5ns
-- 1ns
-- 1300ms
-- -2
-- 500ms
-- true
```

A dimension has `Add`, `Sub`, `Negate` and `Offset` instances, whose `delta` is the dimension itself, so generic code such as `list.sum` sums times. It has no `Num` instance:
`Num`'s `*` takes two values of one type, and a `Time` times a `Time` is no `Time` but a `Time * Time` (see [Derived
dimensions](#derived-dimensions)). Two dimensions, or a number with no unit, in a sum are errors:

```nanyx
dimension Length(float)

@baseUnit unit m: Length

def far = 5m + 2s  -- error NYX0201: `+` takes two values of one dimension, and 'Length' and 'Time' are two
```

## Changing the storage

The prelude's conversions of one number type to another keep a measured value's dimension, called or piped:
`int.toFloat(t)` of a `Time(int)` is a `Time(float)`, and `float.toInt(t, #round)` of a `Time(float)` a `Time(int)`, rounded
to a whole number of default storage units. The value is the same number of them, converted as a number is:

```nanyx
def took: Time(int) = 1500ms
def half: Time(float) = 2.5ns

println(took \toFloat)
println(float.toInt(half, #round))
println(half \toInt(#floor))
-- 1.5s
-- 3ns
-- 2ns
```

A conversion of a program's own keeps the dimension too when it is marked
[`@keepsDimension`](../tour/attributes#keepsdimension).

# Derived dimensions

Dimensions joined by `*` and `/` in a type are a **derived dimension**: `Length / Time` is a speed, `Time * Time` a time
squared, and `Length / (Time * Time)` an acceleration. `dimension Speed = Length / Time` names one, generic in its
storage as its parts are: `Speed(float)` is the same type as `Length(float) / Time(float)`. A storage is written on each
part, `Length(float) / Time(float)`, and the parts share it; a part written without one takes the others'. Hover and the
compiler's messages show a product with a multiplication sign, `Mass(float) × Time(float)`, so that it reads as a
product of dimensions; source writes it with `*`.

`*` and `/` between measured values multiply and divide their dimensions, and dimensions that cancel leave a plain
number. A quotient is of the storage's `fraction`, so dividing two `int`-stored values is not rounded, and `//` rounds
only within one dimension or by a number. There is no syntax for a power yet: a square is `t * t`.

```nanyx
dimension Length

@baseUnit unit m: Length
unit km: Length = 1_000m

dimension Speed = Length / Time

def speed: Length(float), Time(float) -> Speed(float) = { d, t ->
  d / t
}

def sprint = speed(100.0m, 9.58s)
println(sprint * 9.58s)
println(2m * 3m)
println(1km / 1m)
-- 100.0m
-- 6m*m
-- 1000.0
```

Two storages on its parts, and a part that is no dimension, are errors
([NYX0295](../standard-tools/errors#nyx0295), [NYX0296](../standard-tools/errors#nyx0296)).

A function that divides or multiplies two of its parameters writes their types, as `speed` does. Without them, `/` is
read through [`Num`](./contexts#operators-find-their-context), whose `/` takes its operands as one type, so
`def speed = { d, t -> d / t }` called with a `Length` and a `Time` is a mismatch, which shows the def with the
parameters' types written. Called with two `Length`s, it is a missing `Num`, since a dimension has none (`Num`'s `*` would
make `m * m` a length), which shows the same.

## Units of a derived dimension

A derived dimension's units are defined from its parts' units, multiplied and divided, on one line and read from the
left: `unit kmh: Speed = 1km / 1hr`, or `unit g: Acceleration = 9.80665m / 1s / 1s`. It has no default storage or
display unit of its own, since its values are stored in its parts' default storage units and displayed in their default
display units, so a unit of one marked `@baseUnit` or `@storageUnit`, or not defined, is an error
([NYX0297](../standard-tools/errors#nyx0297)), as is a definition of another dimension
([NYX0289](../standard-tools/errors#nyx0289)). A unit can be defined from another of the dimension's units, its own or
imported: `unit mph: Speed = 1.609344kmh`.

A number with one is a value of the dimension, `90kmh`, stored as its number of the parts' default storage units, as
`500ms` is.
That is seldom a whole number, a kilometre an hour being 1/3_600_000_000 of a metre a nanosecond, so it is a `float`
unless the code around it expects an `int`, where it is an error that says so.

A value prints in its parts' default display units, joined by `*` and `/` with no spaces, and a divisor of more than
one part in brackets: `m/s`, `m*m`, `m/(s*s)`. Its own units make values but never print them: the units come from the
declarations, not from the value's size, so the output is predictable, as a ratio has no best unit (`1.0m/s`,
`1.0km/ks` and `0.001mm/ms` are one value). An `int` that is no whole number of the display units prints in the parts'
default storage units, the only ones it is exact in, and so does a value whose part's display unit the module can't
see. If it can't see a part's default storage unit either, the value prints as its dimension around its number of
default storage units, in brackets for a derived dimension: `(Length / Time)(0.000001)`.

```nanyx
dimension Length

unit mm: Length
@baseUnit unit m: Length = 1_000mm
unit km: Length = 1_000m

dimension Speed = Length / Time

unit kmh: Speed = 1km / 1hr

def cruise = 90kmh
println(cruise)
println(36km / 0.5hr)
println(1m / 1s)
println(2000mm * 1000mm)
println(1500mm * 1mm)
-- 25.0m/s
-- 20.0m/s
-- 1.0m/s
-- 2m*m
-- 1500mm*mm
```

A `float` is printed exactly, so what arithmetic has rounded shows: `90kmh + 10m / 1s` prints `34.99999999999999m/s`.
A unit defined as nothing, `0m`, or divided by nothing, `1m / 0s`, is an
error ([NYX0298](../standard-tools/errors#nyx0298)).

# Printing

A measured value prints in a unit chosen by its storage:

- **An `int`** prints in the largest unit it is a whole number of, the only units it is exact in, and in the default
  storage unit when it is a whole number of no other: `1500ms`, `2min`.
- **A `float` or `Float32`** prints in the largest unit its magnitude is at least 1 of, `1.5s`, `16.5ms`, `-1.5s`, and in
  the smallest unit when it is under 1 of every unit: `0.25ns`. It is written as a `float` is, so a whole number keeps
  its decimal point, as `println(2.0)` writes `2.0`: a `Time(float)` of `120s` prints `2.0min`. It has the fewest
  digits that read back as the same value in that unit, as a `float` does, so `0.30000000000000004s` prints
  `300.00000000000006ms`, not `300.0ms`, which is another value. One that no `float` of the unit is exactly prints in
  the next unit down.
- **Zero** prints in the default display unit, which is `s` for a `Time`: `0s`, `0.0s`.

```nanyx
def asFloat: Time(float) -> Time(float) = { t -> t }

println("{1500ms} {120s} {asFloat(1.5s)} {asFloat(16.5ms)}")
println("{asFloat(120s)} {0.25ns} {0s} {asFloat(0s)}")
println([1s, 2min, 3hr])
-- 1500ms 2min 1.5s 16.5ms
-- 2.0min 0.25ns 0s 0.0s
-- [1s, 2min, 3hr]
```

Only the units the printing module can write are tried: its own, and those it imports. A generic `Time(a)` needs
`ToString(a)`, and is printed as its storage's text read back as a number would be: as an `int`, `1500ms`, or else as a
`float`. One whose storage's text is no number is printed in the default storage unit, `1500000000ns`. A value of a derived dimension is written in its
parts' default display units (see [Units of a derived dimension](#units-of-a-derived-dimension)), and an `int` that is
no whole number of them in their default storage units. A module that can't see a dimension's default storage unit
prints its value as the dimension around its number of default storage units, `Time(1500000000)`.

`dbg` writes a measured value as `toString` does, in the units the program's main module sees, and so does the
debugger. A test's output writes it in the units the modules with tests see, their own and those they import. In a generic function it can do better than `toString` there: it is compiled for the storage the
function is called with, so a `Time(a)` called with a `Time(int)` is written `1500ms`, where the function's `toString`
writes `1500000000ns`.

A dimension can be written another way with a `toString` attached to it, as any type can. It is the dimension's
`ToString`, in place of its units: interpolation, `println`, a function that requires `ToString`, `dbg`, the debugger and
an `assert`'s values, a test's among them, all write its values with it. A format spec still writes a value in the
unit it names, and a value of a derived dimension, `GBP / Time`, is still written in its parts' units:

```nanyx
dimension GBP(int)
@baseUnit unit gbp: GBP
unit p: GBP = 0.01gbp

def GBP.toString: GBP -> string = { m ->
  format(m, ".2f gbp")
}

println("{150p} {[1gbp, 25p]}")
println("{150p:.1f p}")
-- 1.50gbp [1.00gbp, 0.25gbp]
-- 150.0p
```

[`format`](../stdlib/prelude-format) writes a measured value with a float's spec, in the unit named after a space at the
spec's end, or else in the unit it prints in, then the unit:

```nanyx
println(format(1500ms, ".1f ms"))
println(format(1500ms, "+.2f"))
println(format(2hr, ",.0f s"))
println(format(5430s, "g min"))
-- 1500.0ms
-- +1.50s
-- 7,200s
-- 90.5min
```

`g` with no precision writes the number as it prints, so `"{elapsed:g min}"` names a unit and leaves the number as it is.

The spec may name any unit of the dimension the module can write, a derived dimension's own units among them, `kmh`,
or a composite of its base parts' units, joined by `*` and `/` and read from the left, whose powers make the dimension:
`{speed:.1f km/hr}`, `{area:.0f mm*mm}`. One whose units make another dimension, `km*hr` for a speed, says what they make.
A hole takes the same spec after a `:`, `"{elapsed:.1f ms}"`, and a unit the module can't write there is an error as the
program compiles ([NYX0307](../standard-tools/errors#nyx0307)).
Formatting needs the number as a float, so only a dimension stored as an `int`, a float or a sized integer narrower
than 64 bits has it.

## Segments

After the space, a spec may name several units, largest first, with a separator between each two: a segment list. The
first segment written holds the whole value in its unit, and each after it what is left, so `{t:g min:s}` writes two
hours as `120:00`. Only the last segment has a fraction, and the spec before the space is its precision and type: `f`,
`F`, `g` or `G`, a precision, both, or neither. A segment in `[` and `]` is left out while it, and every segment
before it, counts 0.

Separators that aren't all spaces make a clock. They are written as they are, and every number but the first is padded
with zeros to the digits its unit can count up to, two for minutes in an hour and three for milliseconds in a second:

```nanyx
def clock: Time(int) -> string = { t ->
  "{t:g [hr:]min:s}"
}

println("{clock(3127s)} {clock(6330s)} {clock(307s)}")
println("{90061s:g [d ][hr:]min:s} {65250ms:.3f min:s} {7025ms:g s.ms}")
-- 52:07 1:45:30 5:07
-- 1 01:01:01 1:05.250 7.025
```

Separators that are all spaces write each number with its unit's name, as a value prints, and leave out the segments
at the end that count 0:

```nanyx
println("{6330s:g hr min s}, {5400s:g hr min s}, {3127s:g [hr ]min s}")
-- 1hr 45min 30s, 1hr 30min, 52min 7s
```

The last segment is rounded to its precision before the others are counted, so `{119960ms:.0f min:s}` writes `2:00`,
not `1:60`. A negative value has one `-` in front. A unit that isn't one of the dimension's, or that is larger than
the one before it, is an error as the program compiles, as any spec's is.

## Clocks

A `Time` takes a spec whose type is `t`, which writes it as a clock, `[d.][h:]m:ss`: days and hours only when they
aren't 0, minutes always, the first number as it is and every other in two digits. `0` writes the first number in two
digits too, and a width is the fewest characters the clock has. With `0` it is filled with whole `00:` segments, never
bare zeros, up to hours; without, with spaces on the left, so a column of durations lines up. A clock wider than the
width is written whole:

| Spec | `5s` | `330s` | `6330s` | `90061s` |
|---|---|---|---|---|
| `{d:t}` | `0:05` | `5:30` | `1:45:30` | `1.01:01:01` |
| `{d:0t}` | `00:05` | `05:30` | `01:45:30` | `1.01:01:01` |
| `{d:08t}` | `00:00:05` | `00:05:30` | `01:45:30` | `1.01:01:01` |
| `{d:8t}` | `    0:05` | `    5:30` | ` 1:45:30` | `1.01:01:01` |

So a pace is `{pace:t}/mi`, `5:30/mi`, and a table of durations `{d:08t}`. A precision is the digits after the
seconds' point, and with none a clock has as many as the value needs, to the nanosecond. The value is rounded before it
is taken apart, as a segment list's is, and a negative one has one `-` in front:

```nanyx
println("{330s:.1t} {50us:t} {119960ms:.0t} {-330s:t}")
-- 5:30.0 0:00.00005 2:00 -5:30
```

A pace, a `Time` per one of another dimension, takes `t` too. It doesn't remember the unit it was written in, as no
value does, so the spec names it, after a space: `{pace:t /mi}` writes the time per mile as the same clock, then `/mi`.
With no unit named, it is the time per one of the denominator's default display unit. `0`, the width, which counts the
clock alone, and the precision are as for a `Time`:

| Spec | `390s / 1mi` |
|---|---|
| `{x:t /mi}` | `6:30/mi` |
| `{x:.0t /km}` | `4:02/km` |
| `{x:.3t}` | `0:00.242/m` |
| `{x:08t /mi}` | `00:06:30/mi` |

```nanyx
dimension Length
@storageUnit unit mm: Length
@baseUnit unit m: Length = 1000mm
unit km: Length = 1000m
unit mi: Length = 1_609_344mm

def pace = 390s / 1mi

println("{pace:t /mi} {pace:.0t /km} {pace:.3t}")
-- 6:30/mi 4:02/km 0:00.242/m
```

`t` takes no fill, align, sign, `z`, `#` or grouping, and a value that is neither a `Time` nor a pace doesn't take it,
a speed, `Length / Time`, among them: either is an error as the program compiles
([NYX0307](../standard-tools/errors#nyx0307)). So is a pace's unit that isn't one of what it is per.

A [string pattern](./string-patterns)'s hole with a `t` spec, and a [`scan`](../stdlib/prelude-scan)'s, reads back what
it writes, as a `Time(int)` unless the hole names its type, and nothing else: `"5:30"` doesn't read by `0t`, which
writes `05:30`. A pace's hole names its type, as `t` alone can't say what the pace is per:
`"{(p: Pace(float)):t /mi}"`, with `dimension Pace = Time / Length`, reads `6:30/mi`.

```nanyx
match "took 1:45:30 in all"
  | "took {d:t} in all" -> println(d)
  | _ -> println("no time")

println(scan("00:05:30", "{d:08t}"))
-- 6330s
-- #some(d = 330s)
```

# Time in the standard library

`Clock`'s [`sleep`](../stdlib/clock) takes a `Time(int)`, `sleep(500ms)`, and waits at least that long, and `ticks()` is
the time since a start the host chooses, so the difference between two is a `Time`:

```nanyx
def took: [Clock] () -> Time(int) = { _ ->
  def start = ticks()
  ignore(list.sum([1, 2, 3]))
  ticks() - start
}

println(took() >= 0ns)
-- true
```

An HTTP request's `timeout` is a `Time(int)` too: `Request.of(#get, url) with (timeout = 5s)` (see
[request](../stdlib/request)).

# Instant

`Instant` is a point in time: an `int` of nanoseconds since the start of 1970, UTC. `Clock`'s `now()` gives one. An
instant is moved and measured with times, by the operators and functions attached to it, and written and read as ISO
8601 writes it (see [prelude: instant](../stdlib/prelude-instant)):

| Expression | Type |
|---|---|
| `i \since(j)` | `Time(int)`: the time from `j` to `i`, exactly |
| `i - j` | `Time(int)`: the same, as an operator |
| `i \plus(t)`, `i + t` | `Instant`: `i` moved on by a `Time(int)` `t` |
| `i \minus(t)` | `Instant`: `i` moved back by `t` |
| `i \shift(t)` | `Instant`: `i` moved by `t`, on if it is positive and back if it is negative, as `i \shift(-5s)` |
| `Instant.epoch` | `Instant`: the start of 1970 |

```nanyx
match Instant.fromIsoString("2026-11-25T19:20:57.25+01:00")
  | #some(start) ->
    def later = start + 90s
    println(start)
    println(later - start)
    println(later \Instant.toIsoDate)
  | _ -> println("not ISO 8601")

-- 2026-11-25T18:20:57.25Z
-- 90s
-- 2026-11-25
```

An instant prints as its UTC date and time, with a fraction of a second only when it isn't whole. `-` between two
instants is the time between them, so an instant is moved back by name, `i \minus(t)` or `i \shift(-t)`: a type
attaches one `-`, and `i - 5s` is an error. `5s + i`, with the time on the left, is one too, as the operator is the one
its left operand's type has.
