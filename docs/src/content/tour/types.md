---
title: "Types"
description: "Nanyx's type system"
order: 2
---

Nanyx features a strong static type system with Hindley-Milner type inference. Types are descriptive and readable, and you can use record types for structure and tag unions for variants.

# Type inference

Nanyx can infer most types automatically:

```nanyx
-- Type is inferred as: int -> int
def double = { x -> x * 2 }

-- Type is inferred as: string -> int, from the call to string.length
def length = { s -> string.length(s) }
```

# Type annotations

While inference works well, you can (and should) annotate exported functions:

```nanyx
-- Explicit type annotation
def double: int -> int = { x ->
  x * 2
}

-- Multi-parameter function type
def multiply: int, int -> int = { x, y ->
  x * y
}
```

# Basic types

Nanyx has several built-in primitive types:

```nanyx
def count: int = 42
def price: float = 19.99
def name: string = "Alice"
def active: bool = true
```

There is no separate `number` type. Generic code over numbers requires a [context](../advanced/contexts): `Add(a)` to add, `Sub(a)` to subtract, or `Num(a)` to multiply and divide as well. `int` and `float` are the built-in types that have all three.

`int` is a 64-bit integer and `float` a 64-bit floating-point number, on every platform. Numbers of other fixed widths are types of their own: `Int8`, `Int16`, `Int32`, `UInt8`, `UInt16`, `UInt32`, `UInt64` and `Float32`. A literal takes the type the code around it expects, `def small: UInt8 = 200`, their arithmetic stops the program when the result does not fit, and each converts to the others with a definition named after the target, `Int32.toInt` or `int.toUInt8`, which gives `#outOfRange` when the value may not fit; see [Sized numbers](../advanced/sized-numbers).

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
| `seq` | `Sequence` |
| `int` | `Int64` |
| `float` | `Float64` |
| `bool` | `Boolean` |

The two are the same type everywhere, so `List(int)` and `list(int)` are one type, and so are `def Utf8String.trim` and `def string.trim` (see [Attached definitions](../advanced/attached-definitions#attaching-to-a-built-in-type)). The compiler prints the alias: an error message or a hover says `list(string)`.

The map and set types have no alias: they are written `Map(k, v)` and `Set(a)`, and the compiler prints them so. `map` and `set`, in a type or before a dot, as in `map.fromList`, are deprecated: they still mean the types, with the warning `NYX0339` and a fix that writes `Map` or `Set`, and will be an error in a later release.

`Int`, `Float`, `Bool`, `Char` and `String` are not types at all: writing one is the error `NYX0114`, with a fix that writes `int`, `float`, `bool`, `char` or `string`.

The type of `()` is written `()`, as in `() -> int`, and has no other name: `unit` and `Unit` are `NYX0114` too, with a fix that writes `()`.

# Record types

Records are structural types with named fields. They have their own Language Tour page covering record types, structural typing, fields that may be absent, and the unified record/tuple model.

See [Records and tuples](./records) for the full guide.

# Top and bottom types

`any` is the top type (accepts any value), and `undefined` is the bottom type (no values).

`undefined` is the type of an expression that never gives a value, such as a call to a function that stops the program. Since there is no value of it, it can be given wherever a value of any type is expected (as an argument, or as what a function annotated to return some type returns), and an `if` or `match` with a branch of that type has the type of its other branches:

```nanyx
def stop: int -> undefined = { x ->
  stop(x)
}

def double = { n -> if n > 0 then n * 2 else stop(n) } -- int -> int
```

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

Using a value of type `undefined`, as in `crash("no").name`, or `x + 1` after `def x = crash("no")`, is not an error either: the value is worked out first and stops the program, so what uses it is never reached. `???`, the placeholder for [code not written yet](../getting-started/basics#unimplemented-code), has this type too.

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

# Tuple types

Tuples are anonymous records with numbered fields:

```nanyx
-- Tuple type
def point: int, int = 10, 20

-- Named tuple (equivalent to record)
def coords: (x: int, y: int) = (x = 10, y = 20)
```

# Unified tuples and records

In Nanyx, tuples and records are one unified structure. You can mix positional and named fields in the same record, making a tuple just a record with all positional fields.

```nanyx
def mixed = (1, 2, label = "origin", unit = "px")
```

The only restriction is ordering: all positional fields must come before any named fields.

```nanyx
-- Valid
def valid = (10, 20, x = 10, y = 20)

-- Invalid (named field before positional field)
-- def invalid = (x = 10, 20)
```

See [Records and tuples](./records) for more on record shapes and field rules.

# Tag unions

Tag unions (also called sum types or discriminated unions) represent values that can be one of several variants:

```nanyx
-- Simple tag union
type Lookup(a) = #some(a) | #notFound

-- Multiple variants
type Shape = #circle(float) | #rectangle(float, float) | #triangle(float, float)

-- Using tag unions
def area: Shape -> float = { shape ->
  match shape
    | #circle(r) -> 3.14159 * r * r
    | #rectangle(w, h) -> w * h
    | #triangle(b, h) -> 0.5 * b * h
}
```

## Recursive types

A tag union can name itself in the payload of one of its tags, so a value can hold other values of its own type. This is how you write a syntax tree, or a tree of any kind:

```nanyx
type Expr = #num(int) | #add(Expr, Expr)

def eval: Expr -> int = {
  | #num(n) -> n
  | #add(a, b) -> eval(a) + eval(b)
}

println(eval(#add(#num(2), #num(3)))) -- 5

type Tree(a) = #leaf | #node(Tree(a), a, Tree(a))

def size: Tree(a) -> int = {
  | #leaf -> 0
  | #node(l, _, r) -> size(l) + 1 + size(r)
}
```

A type can name itself only inside a tag's payload, where each value ends at a tag that holds no more of it, such as `#num` or `#leaf`. Anywhere else, as in `type Pair = (int, Pair)`, it is the error `NYX0228`. Like every alias, a recursive type is the type it stands for: two types with the same tags, such as `Expr` and a `Term = #num(int) | #add(Term, Term)`, are the same type.

Types can name each other in the same way, through records, lists and tags, which is how a syntax tree with more than one kind of node is written. Each cycle must pass through a tag's payload, or a nominal type, so that a value of them ends:

```nanyx
type Expr = (line: int, kind: #num(int) | #block(list(Statement)))

type Statement = #print(Expr) | #def(string, Expr)

def size: Expr -> int = { e ->
  match e.kind
    | #num(_) -> 1
    | #block(statements) -> 1 + list.sum(list.map(statements, statementSize))
}

def statementSize: Statement -> int = {
  | #print(e) -> size(e)
  | #def(_, e) -> size(e)
}

println(size(line = 1, kind = #block([#print(line = 2, kind = #num(3))]))) -- 2
```

The WebAssembly backend does not compile a nested type yet: one that holds itself at larger type arguments, such as `#node(T(list(a)))` inside `T(a)`. It reports `NYX0301` instead. [Nested types](../work-in-progress/nested-types) is the plan for them.

# Option types

Nanyx has no null values. Use tag unions to represent optional values instead:

```nanyx fragment
def findUser: UserId -> #some(User) | #notFound = { id ->
  def found = ... -- lookup logic
  if found then #some(user) else #notFound
}
```

# Generic types

Types can be parameterized with type variables:

```nanyx
-- Generic function (the type variable `a` is introduced automatically)
def identity: a -> a = { x -> x }

-- Generic list operations
def map: list(a), (a -> b) -> list(b) = { xs, f ->
  match xs
    | [] -> []
    | [head, ...tail] -> [f(head), ...map(tail, f)]
}

def zip: list(a), list(b) -> list((a, b)) = { xs, ys ->
  match (xs, ys)
    | ([], _) -> []
    | (_, []) -> []
    | ([x, ...xs2], [y, ...ys2]) -> [(x, y), ...zip(xs2, ys2)]
}
```

Type variables are automatically created when used in a function definition.

# Type names

The first letter of a name in a type says what kind of name it is:

- **A capital letter starts a type's name**, such as `Shape`, `UserId` or `Lookup(a)`. Every type and context you define must start with one: `type point` is an error ([NYX0116](../standard-tools/errors#nyx0116)).
- **A single lowercase letter**, such as `a`, `b` or `c`, is a type variable. The parameters of a type or a [context](../advanced/contexts) are type variables, so each of them is a single lowercase letter too: `type Pair(a, b)`, `context Store(c, i)`. A longer name, `type Box(item)`, is an error where it is written.
- **Longer lowercase names** are reserved for [associated types](../advanced/contexts#associated-types), so one written in a type that no context in scope has as an associated type is an error too.

The exceptions are the built-in types whose names are lowercase keywords for convenience: `int`, `float`, `string`, `bool`, `list`, `seq`, `any` and `undefined`. The map and set types are written `Map(k, v)` and `Set(a)`: `map` and `set` in a type are deprecated ([NYX0339](../standard-tools/errors#nyx0339)), and still reserved. These lowercase names, and `unit`, are reserved by the language, so none of them can be the name of a type variable, an associated type or a type you define.

# Type aliases

Create meaningful names for complex types:

```nanyx
type UserId = int
type Email = string
type Age = int

type UserProfile = (
  id: UserId
  name: string
  email: Email
  age: Age
)
```

# Function types

Functions have specific type signatures:

```nanyx
-- Simple function type
type Validator(a) = a -> bool

-- Function with multiple parameters (takes a record)
type Transformer(a, b) = a -> b

-- Higher-order function type
type Mapper(a, b) = (list(a), (a -> b)) -> list(b)
```

## Function type precedence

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

# typeof

`typeof x` is a type expression that means "whatever the type of the value `x` is", in the same way as TypeScript's `typeof`. It can be used anywhere a type is expected:

```nanyx
def defaults = (host = "localhost", port = 8080)

-- Same shape as `defaults`, without restating the record type
def override: typeof defaults = (host = "example.com", port = 443)
```

This is useful for referring to the type of a value whose type was inferred rather than declared, such as a record of settings passed around a module.

What follows `typeof` is a value's name or a path of fields, such as `typeof config.server.port`, never an arbitrary expression. Brackets only group it, so `typeof(defaults)` is the same type. The value can be declared later in the module, and a generic value gives a fresh copy of its type each time, as using it would. A type definition is not in the scope of any value, so `typeof` can only be written in the type of a value: a def's annotation or a lambda parameter's.
