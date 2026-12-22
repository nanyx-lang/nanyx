---
title: "Types in depth"
description: "Characters, the built-in types' names, how undefined joins with other types, and precedence in function types"
order: 2.5
---

The rules behind the types the [Tour](../tour/types) introduces, for when you need the exact answer.

# Characters

`char` is one Unicode scalar value: a code point from 0 to 0x10FFFF that isn't a surrogate, as Rust's `char` is. It
is not a UTF-16 code unit, and not what a reader sees as one character, which may be several scalar values. A string
is UTF-8 bytes, as before; a `char` is one of the scalar values it holds.

There is no literal of its own: a string literal is a `char` where a `char` is expected, as `200` is a `UInt8` where a
`UInt8` is expected. Anywhere else it is a `string`, so `def c = "A"` is a string.

```nanyx
def initial: char = "A"
def smile: char = "\u{1F600}"

def isVowel: char -> bool = { c ->
  match c
    | "a" | "e" | "i" | "o" | "u" -> true
    | _ -> false
}

println(isVowel(initial))
println(initial < "B")
-- false
-- true
```

What expects a `char` is a definition's written type, a parameter's, a list or record that is expected to hold chars,
the value a pattern matches, and the other side of `==`, `<` and the other comparisons. There, the literal must be
exactly one scalar value: `""`, `"ab"`, a literal with holes, and `"é"` written as `e` and a combining accent are each
the error [NYX0284](../standard-tools/errors#nyx0284).

A char's code point is `char.toInt(c)`, and `char.toString(c)` is the string of it; `string.chars` gives a string's
chars, and `string.fromChars` a string of them (see [chars](../stdlib/prelude-chars)).

A literal is a `char` only where the code around it already expects one when it is checked. In a function whose
parameter's type nothing gives yet, `{ c -> c == "a" }`, the literal is a string, so `c` is a string too, and giving the
function a `char` is a type mismatch. Write the parameter's type: `{ c: char -> c == "a" }`.

# Built-in type names

Most built-in types have a capitalised name, which is the type, and a lowercase alias, a keyword that means exactly that type, as `string` means `String` in .NET. The string type's name says how it stores text, as UTF-8:

| Alias | Type |
|---|---|
| `string` | `Utf8String` |
| `list` | `List` |
| `array` | `Array` |
| `seq` | `Sequence` |
| `int` | `Int64` |
| `byte` | `UInt8` |
| `float` | `Float64` |
| `bool` | `Boolean` |

The two are the same type everywhere, so `List(int)` and `list(int)` are one type, and so are `def Utf8String.trim` and `def string.trim` (see [Attached definitions](./attached-definitions#attaching-to-a-built-in-type)). The compiler prints the alias: an error message or a hover says `list(string)`. `byte` is the exception: it is printed as `UInt8`, beside the other sized numbers. Hover over an alias in an editor to see the type it stands for.

An alias can still name a value, as in `{ byte: byte -> byte == 0 }`. Where it does, `byte.size` reads the value's field.

The map and set types have no alias: they are written `Map(k, v)` and `Set(a)`, and the compiler prints them so. `map` and `set`, in a type or before a dot, as in `map.fromList`, are their former names, an error with a fix that writes `Map` or `Set`.

`Int`, `Float`, `Bool`, `Char` and `String` are not types at all: writing one is the error `NYX0114`, with a fix that writes `int`, `float`, `bool`, `char` or `string`.

The type of `()` is written `()`, as in `() -> int`, and has no other name: `unit` and `Unit` are `NYX0114` too, with a fix that writes `()`.

# How `undefined` joins

[`undefined`](../tour/types#top-and-bottom-types) is the type of an expression that never gives a value, so it can be given wherever a value of any type is expected, and an `if` or `match` with a branch of that type has the type of its other branches.

The items of a list literal are joined the same way, so `[1, crash("no")]` is a `list(int)`, and `[crash("no")]` is one where a `list(int)` is expected. It only works one way: nothing but an expression that never gives a value can be given where an `undefined` is expected.

`undefined` is joined the same way inside a type, where a value of the type gives it out: a list's or a sequence's
elements, a tag's payload, a record's field, a function's result. So a `list(undefined)`, a list that can hold nothing,
joined with a `list(int)`, by `++` or as another branch, is a `list(int)`:

```nanyx
def none: list(undefined) = []
def numbers = [1, 2] ++ none -- list(int)
def picked = if numbers == [] then none else [3] -- list(int)
```

A type that takes values in is not joined so. A function that takes an `undefined` is not given where one that takes an
`int` is expected. A nominal type's argument is read as its definition uses its parameter: one the type only gives out,
in a field, an element or a function's result, is joined as a list's elements are; one it only takes in, as a function's
input, the other way; and one it does both with, or holds to change, as an `MArray` holds its elements, must be the
same. So a `Stack(undefined)`, an empty stack, is given where a `Stack(int)` is expected, but an `MArray(undefined)` is
not an `MArray(int)`: values of any type could be written into it. A private type's parameters are read the same way,
from its definition, though code outside its module can't see inside it:

```nanyx
type Stack(a) = private list(a)
type Sink(a) = protected (put: a -> ())

def empty: Stack(undefined) = Stack([])
def stack: Stack(int) = empty -- an empty stack is a stack of anything
def ints: Sink(int) = Sink(put = { (n: int) -> () })
def anything: Sink(undefined) = ints -- what takes ints takes what never comes
```

Using a value of type `undefined`, as in `crash("no").name`, or `x + 1` after `def x = crash("no")`, is not an error either: the value is worked out first and stops the program, so what uses it is never reached. `???`, the placeholder for [code not written yet](../tour/error-handling#unimplemented-code), has this type too.

A top-level function that doesn't write its type and never returns is inferred to give back `undefined` too, where its
result is a type variable found nowhere else in its type. No value of such a variable could be made, so the function can
only call itself, or something else that never returns:

```nanyx
def loop = { x -> loop(x) } -- a -> undefined
def first = { (xs: list(int)) -> list.head(xs) } -- list(int) -> #some(int) | #empty
```

`first`'s result comes from its input, so it stays as it is. A type that writes a variable for the result,
`def loop: a -> b`, keeps it, and so does a function that requires a context with a type parameter, which can make a
value of it, as `[Decode(a)] string -> a` can.

`[]` where nothing says what its elements are is a `list(undefined)`, a list that can hold nothing, and so is a value
nothing could make a value of a variable of. Since `undefined` in a list joins with any other type, such a list can
still be given where a list of any type is expected:

```nanyx
def items = [] -- list(undefined)
def first = list.head(items) -- #empty
def empty = { [] } -- () -> list(undefined)
def numbers: list(int) = items
def words: list(string) = items
```

A record's field that is such a list takes the type of the list `with` updates it to:

```nanyx
def holder = (xs = [], n = 0) -- (xs: list(undefined), n: int)
def counted = holder with (xs = [1]) -- (xs: list(int), n: int)
```

A tag whose payload is `undefined`, such as the `#some` of a `list(undefined)`'s head, has no values, so the type
leaves it out and a match needs no arm for it. An arm for it still checks, since it is only code that can't run, as code
after a `crash` is; the [official linter](../standard-tools/official-linter#arm-for-a-tag-that-holds-undefined) points
it out.

A list in a function's input is left generic, as `{ ys -> ys ++ [] }` takes a list of any type, and so is one that
something later says the elements of, as a `[]` that a loop then adds to.

# Function type precedence

In a type, `,` binds tighter than `->`, and `|` binds tighter than both. That means these two annotations are the same type:

```nanyx
def add: int, int -> int = { x, y ->
  x + y
}

def sameAdd: int, int -> int = { x, y ->
  x + y
}
```

Both describe a function whose single argument is a two-field record of ints. The same rule holds inside brackets, so `(int, a -> b)` is that kind of function too, in brackets, like `| a, b -> ...` in a match is a tuple pattern that goes to its body. Brackets only group; they never change what `,` and `->` mean. So:

- A function that is an item of a tuple, a type argument or a tag payload has brackets of its own: `(list(a), (a -> b)) -> list(b)`, `Map(string, (a -> b))`.
- A union never needs them: `#some(int) | #none -> int` is a function from the union.
- In a record and in a lambda's parameter list the comma already separates fields and parameters, so a function with several parameters has them bracketed there: `(combine: (a, a) -> a)`.
- A record of named fields that is a type's only argument can share its brackets, as a tag's payload does: `list(name: string)` is `list((name: string))`, and the formatter writes it so. A tuple can't, because `list(int, string)` would be two arguments.

The compiler prints a type with the fewest brackets the rule allows, with a signature's parameters bare: `#some(int) | r, (int -> string) -> #some(string) | r`.
