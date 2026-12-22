---
title: "prelude: contexts"
description: Equality, ordering, hashing, joining, and converting to and from text
order: 3
---

The contexts the operators are read through, and the `toString` and `fromString` of the built-in types. They are in the [prelude](prelude), so no import is needed. How a context is found, and synthesized from the definitions attached to a type, is described in [Contexts](../language-guide/contexts).

# Converting to text

`int`, `float`, `bool` and `string` each have an attached `toString`. Each writes the value as string interpolation, `"{n}"`, does, and `string.toString` gives back the string itself. Interpolation goes through the [`ToString(a)`](#tostring) context, which a type of your own gets by attaching a `toString` of the same kind. A tag with a payload, a tuple, a record, a list, a map and a set have one the compiler derives from their parts: a map is written as its literal is, `[tea => 3, cake => 1]`, and a set as a list of its elements, `[3, 1]`. Because they are functions, they can be passed where interpolation cannot:

```nanyx
import nanyx/text

def scores = [3, 14, 15]
def text = scores \map(int.toString) \string.join(", ")
-- "3, 14, 15"

def answer = 42 \toString
-- "42"
```

A float is written as the shortest decimal that reads back as the same float, as JavaScript and Python's `repr` write one, and always with a point, so that it never looks like an `int`. From `1e-6` up to (but not including) `1e21` it is written in full; otherwise it is one digit, a point, the rest of its digits and an exponent, which is how a float literal is written in Nanyx. NaN and the infinities are written as words, and negative zero keeps its sign:

```nanyx fragment
"{0.1 + 0.2}"        -- "0.30000000000000004"
"{1.0 / 3.0}"        -- "0.3333333333333333"
"{5.0}"              -- "5.0"
"{0.000001}"         -- "0.000001"
"{0.0000001}"        -- "1.0e-7"
"{1.0e20}"           -- "100000000000000000000.0"
"{1.0e21}"           -- "1.0e21"
"{math.sqrt(-1.0)}"  -- "NaN"
"{1.0 / 0.0}"        -- "Infinity"
"{-1.0 / 0.0}"       -- "-Infinity"
"{0.0 * -1.0}"       -- "-0.0"
```

`ToString` is [synthesized](../language-guide/contexts#context-synthesis) for these types from their `toString`, as it is for any other type with one attached, so nothing in the compiler treats them specially:

```nanyx fragment
def label: [ToString(a)] a -> string = { x -> "<" ++ toString(x) ++ ">" }

label(42)    -- "<42>"
label(true)  -- "<true>"
```

# Reading from text

`int`, `float` and `bool` each have an attached `fromString`, on the [numbers](prelude-numbers) and [prelude](prelude) pages. Each gives back an [option-like](../tour/error-handling#option-like-types) union, with its own tag for text it cannot read: `int.fromString("42")` is `#some(42)`, and `bool.fromString("yes")` is `#invalidBool`. The [sized number types](../language-guide/sized-numbers#reading-from-text) have one each too, `Int8.fromString` to `UInt64.fromString` and `Float32.fromString`, each with its own tag: `UInt8.fromString("300")` is `#invalidUInt8`.

Each is the mirror of the type's `toString`, and, as `toString` gives a type a `ToString`, an attached `fromString` gives it the [`FromString`](#fromstring) context. Its [associated type](../language-guide/contexts#associated-types) `failure` is what `fromString` gives back when the text holds no value, so that each type keeps its own tag. A function that reads a value of any type from text requires it, and a call finds the instance as it finds any other: synthesized from the attached `fromString` of the type it is called at, whose type also fixes `failure`. At `int` that is `#invalidInt`, and a constraint can say so, `[FromString(a, failure = #invalidInt)]`:

```nanyx fragment
def readAll: [FromString(a)] list(string) -> list(#some(a) | failure) = { xs -> xs \list.map(fromString) }

def total: list(#some(int) | #invalidInt) -> int = { results -> results \somes \list.fold(0, { sum, n -> sum + n }) }

def sumAll = { texts -> total(readAll(texts)) }

sumAll(["1", "x", "30"])  -- 31
```

A type of your own gets one by attaching a `fromString`, with a tag of its own for text it cannot read:

```nanyx fragment
def Point.fromString: string -> #some(Point) | #invalidPoint = { s -> ... }
```

Something has to settle `a`: what the call is given, what its result is passed to, or the type the result is expected to have, as in `def ints: list(#some(int) | #invalidInt) = readAll(texts)`.

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

## `Eq`

```nanyx fragment
context Eq(a) = (
  `==`: a, a -> bool
)
```

How two values of type `a` are compared. `x == y` is read through it, and `x != y` is
`not (x == y)`. The compiler has its own for every type that holds no function, which compares
by structure: records field by field, lists element by element, tags by name and then payload.
Functions have no equality, and a private type has only the `==` it attaches. A function that compares values of one of its type variables
requires it: `def same: [Eq(a)] a, a -> bool`.

## `Append`

```nanyx fragment
context Append(a) = (
  `++`: a, a -> a
)
```

The values of type `a` that join, end to end. `x ++ y` is read through it:
`def surround: [Append(a)] a, a -> a = { edge, x -> edge ++ x ++ edge }` works at `string` and
at any `list`. A type gets one by attaching `` def Path.`++` = ... ``.

## `` string.`++` ``

```nanyx fragment
def string.`++`: string, string -> string
```

`x` followed by `y`.

## `` list.`++` ``

```nanyx fragment
def list.`++`: list(a), list(a) -> list(a)
```

The elements of `xs` followed by those of `ys`.

## `Ord`

```nanyx fragment
context Ord(a) = (
  compare: a, a -> #less | #equal | #greater
)
```

How two values of type `a` are put in order. `x < y`, `x <= y`, `x > y` and `x >= y` are read
through it, so the four cannot disagree. The compiler has its own for numbers, `bool` (`false`
first), `string` (by bytes, which is the order of code points), and tuples and lists of them
(position by position, and a list that is a prefix of another first). Records and tags have no
order: a nominal type gets one by attaching `compare`, and a private type has no other, and a list of records is sorted by a key
with [`list.sortBy`](prelude-lists#listsortby). A tuple or a list that holds a type with a `compare` of its own is ordered
through it, position by position. A function that orders values of one of its type variables requires it:
`def largest: [Ord(a)] list(a) -> ...`. `Ord` does not require `Eq`; a type that attaches both
should keep them consistent.

## `int.compare`

```nanyx fragment
def int.compare: int, int -> #less | #equal | #greater
```

Whether `x` is less than, equal to or greater than `y`.

## `float.compare`

```nanyx fragment
def float.compare: float, float -> #less | #equal | #greater
```

Whether `x` is less than, equal to or greater than `y`, with NaN after every other float, as
`__compare` orders floats.

## `bool.compare`

```nanyx fragment
def bool.compare: bool, bool -> #less | #equal | #greater
```

Whether `x` is less than, equal to or greater than `y`, with `false` first.

## `string.compare`

```nanyx fragment
def string.compare: string, string -> #less | #equal | #greater
```

Whether `x` is less than, equal to or greater than `y`, by bytes, which is the order of code
points.

## `Hash`

```nanyx fragment
context Hash(a) = (
  hash: a -> int
)
```

How a value of type `a` is hashed: an `int` that is the same for any two values `==` finds equal,
so that a map can find a key by its hash. The compiler has its own for every type it has its own
`Eq` for, which hashes by structure. A private type has only the `hash` it attaches. A nominal type that attaches its own `==` must attach a
`hash` that agrees with it, or it has none: `def Email.hash = { e -> string.hash(lower(e)) }`
for an `==` that ignores case. A function that hashes values of one of its type variables
requires it: `def bucket: [Hash(a)] a, int -> int`.

## `int.hash`

```nanyx fragment
def int.hash: int -> int
```

The compiler's own hash of `x`, as [`Hash`](#hash) gives it to a type with no `hash` of its own.

## `float.hash`

```nanyx fragment
def float.hash: float -> int
```

The compiler's own hash of `x`, as [`Hash`](#hash) gives it to a type with no `hash` of its own.

## `bool.hash`

```nanyx fragment
def bool.hash: bool -> int
```

The compiler's own hash of `x`, as [`Hash`](#hash) gives it to a type with no `hash` of its own.

## `string.hash`

```nanyx fragment
def string.hash: string -> int
```

The compiler's own hash of `s`, as [`Hash`](#hash) gives it to a type with no `hash` of its own.

## `ToString`

```nanyx fragment
context ToString(a) = (
  toString: a -> string
)
```

How a value of type `a` is written as text. A hole in a string, `"Total: {total}"`, is written
through it, so a type can be interpolated when it has one: a type gets one by attaching a
`toString`, `def Point.toString = { p -> "({p.x}, {p.y})" }`, and a block can load another with
`use`. The compiler has its own for `int`, `float`, `bool`, `string` and tags without a payload,
and derives one for a tag with a payload, a tuple, a record, a list, a map and a set from the
`ToString` of each part: `#some(3)`, `(1, two)`, `(x = 1, y = 2)`, `[1, 2, 3]`, `[a => 1]`. A
measured value is written in the largest unit it is a whole number of: `1500ms`, `2min`.

## `int.toString`

```nanyx fragment
def int.toString: int -> string
```

`n` in decimal, with a leading `-` when it is negative.

## `float.toString`

```nanyx fragment
def float.toString: float -> string
```

`x` in decimal, with the fewest digits that read back as `x`.

## `bool.toString`

```nanyx fragment
def bool.toString: bool -> string
```

`true` or `false`.

## `string.toString`

```nanyx fragment
def string.toString: string -> string
```

`s` itself.

## `FromString`

```nanyx fragment
context FromString(a) = (
  failure: type
  fromString: string -> #some(a) | failure
)
```

How a value of type `a` is read from text, with `failure` for text that does not hold one:
[`int.fromString`](prelude-numbers#intfromstring) gives back `#some(int) | #invalidInt`, so `int`'s `failure` is `#invalidInt`.
A type gets one by attaching a `fromString`, as `int`, `float` and `bool` do,
which also fixes its `failure`, so a function can read a value of whichever type it is called at:
`def readAll: [FromString(a)] list(string) -> list(#some(a) | failure)`.

## `Typed`

```nanyx fragment
context Typed(a) = (
  typeOf: Type(a)
)
```

The type `a` as a value, which the compiler gives for every type: a function that is given a
value of type `a` can require `Typed(a)` and read `typeOf`, instead of also taking a parameter
of type `Type(a)`, `def encode: [Typed(a)] a -> Json = { value -> encodeAt(value, typeOf) }`. A
`use` can load another, but the only `Type(a)` value is `type a`, so it stands for the
same type.

## `Default`

```nanyx fragment
context Default(a) = (
  default: a
)
```

A value of type `a` to fall back on, or to fill with: `def valueOrDefault: [Default(a)] #some(a) |
#none -> a`. A type gets one by attaching a `default` value, `def Point.default = Point(x = 0, y = 0)`,
as each built-in type does.

## `int.default`

```nanyx fragment
def int.default: int
```

`0`.

## `float.default`

```nanyx fragment
def float.default: float
```

`0.0`.

## `Int8.default`

```nanyx fragment
def Int8.default: Int8
```

`0`.

## `Int16.default`

```nanyx fragment
def Int16.default: Int16
```

`0`.

## `Int32.default`

```nanyx fragment
def Int32.default: Int32
```

`0`.

## `UInt8.default`

```nanyx fragment
def UInt8.default: UInt8
```

`0`.

## `UInt16.default`

```nanyx fragment
def UInt16.default: UInt16
```

`0`.

## `UInt32.default`

```nanyx fragment
def UInt32.default: UInt32
```

`0`.

## `UInt64.default`

```nanyx fragment
def UInt64.default: UInt64
```

`0`.

## `Float32.default`

```nanyx fragment
def Float32.default: Float32
```

`0`.

## `string.default`

```nanyx fragment
def string.default: string
```

`""`, the empty string.

## `bool.default`

```nanyx fragment
def bool.default: bool
```

`false`.

## `list.default`

```nanyx fragment
def list.default: list(a)
```

`[]`, the empty list.

## `Yield`

```nanyx fragment
context Yield(a) = (
  yield: a -> seq(a)
)
```

The keyword `yield`, of kind `#yield`: a `seq { ... }` block with `yield x` in it is a lazy
sequence of the values it yields, and none of the block runs until the sequence is pulled that
far. `seq { yield 1  yield 2 }` gives `1` and `2`. A `yield` anywhere else, in a lambda of its own
included, is an error: a function that gives a sequence is `{ x -> seq { ... } }`. Nothing loads
this context: the compiler rewrites the block into calls to `seq.cons` and `seq.empty`, so the
sequence needs no context of its own. A builder that takes every value at once, such as
[`list.build`](prelude-lists#listbuild) or [`list.select`](prelude-lists#listselect), takes a function that calls [`Emit`](#emit)'s `emit` instead, which
pushes each value as it comes and makes no sequence.

## `Emit`

```nanyx fragment
context Emit(a) = (
  emit: a -> ()
)
```

Values pushed one at a time to whatever handles them: `emit(x)` hands `x` to the handler in scope
and carries on once it returns. It is the pushing counterpart of [`Yield`](#yield): nothing is made per value
but what the handler makes, and a `for` loop around an `emit` stays a loop. The builders that take
every value at once, such as [`list.build`](prelude-lists#listbuild) and [`list.select`](prelude-lists#listselect), take a function that requires
`Emit` and run it under a handler that adds each value to what they build: `xs \list.select { x ->
if x > 0 then emit(x) }` keeps the positive ones. A handler of your own is a `use`: `use Emit(int)(emit
= { x -> println(x) }) in walk(tree)` prints each value `walk` emits.

`emit` is a `#collect` keyword: in a lambda given `Emit`, each statement whose value is not `()` is
emitted without writing `emit`, so `list.build { 1; 2 }` is `[1, 2]`, and `xs \list.select { x ->
if x > 0 then x }` keeps the positive ones.

## `Resuming`

```nanyx fragment
context Resuming = protected ()
```

What a block that can be captured requires: a `use` of an instance with a `@resumes` member runs
its block with it, so that the block can stop at a call of the member and carry on when its
continuation is resumed. Only that `use` provides it, so no program names it.

<!-- End of the generated reference. -->
