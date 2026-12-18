---
title: "Type inference and annotations"
description: "How Nanyx infers types and when to annotate"
order: 14
---

Type inference is foundational in Nanyx; type annotations very rarely _need_ to be written as the compiler infers types from values and usage. Annotations are, however, recommended for definitions exported from a module and _strongly_ recommended for definitions exported from a package.

# Inference by value

```nanyx fragment
def message = "Hello world" -- inferred as string

def message: string = "Hello world" -- explicitly annotated
```

# Inference for functions

```nanyx
def double = { a -> a * 2 }
-- inferred as `int -> int` from the usage of `*` on `a` and the int `2`
```

The inferred types on this page are written as an editor shows them, in hovers and in the lens above a definition. A function's parameters are written bare, as `int, int -> int`, which is the same type as `(int, int) -> int`.

An operator on parameters that nothing else makes numbers is inferred as generic, with the [context](../language-guide/contexts#operators-find-their-context) the operator needs:

```nanyx
def add = { a, b -> a + b }
-- inferred as `[Add(α)] α, α -> α`: it adds ints, floats, or any type that has an `Add`
```

Since functions conceptually have exactly one parameter, the parameter types are inferred from how the function is used. If the function is never called, or if the parameter types cannot be inferred from the body of the function, then the parameter types will be inferred as generic type variables, and the function will be inferred as a generic function:

```nanyx
def identity = { x -> x }
-- inferred as `α -> α`, meaning it can take any type `α` and returns the same type `α`
```

A function that calls itself is inferred at one type for all its calls, since its type is what is being worked out. A function that writes its type can call itself at another type, because the type is already known:

```nanyx
def describe: a, int -> string = { x, n ->
  if n == 0 then "{n}" else describe("s", n - 1) ++ describe(true, n - 1)
}

println(describe(1.5, 2))
```

A generic function kept in a local record or tuple, or bound by a local destructuring def, has one type, which its uses settle. Only a local def whose value is itself a lambda is generic, so to use a function at several types, give it a def of its own:

```nanyx fragment
def main = {
  def pair = { x -> [x, x] }
  def r = (f = { x -> [x, x] })
  println(pair(5))
  println(pair("s"))
  println(r.f(5))
  println(r.f("s")) -- error NYX0201: 'string' vs 'int', since `r.f` is used at `int` already
}
```

At the top level, every def is generic, whatever its value holds.

A type variable the compiler made up is named with a Greek letter, `α`, `β`, `γ` and so on, so it is easy to tell from one written in an annotation, which keeps its own name. A [context variable](./contexts#parametric-contexts) it made up is Greek too, from `κ` on: `def apply = { f, x -> f(x) }` is `[κ] ([κ] α -> β), α -> β`. In the source you write type variables in plain letters, as in `def identity: a -> a`. If you would rather see ASCII in the editor too, turn on [`nanyx.asciiTypes`](../standard-tools/vs-code-extension#how-types-are-shown).

## Inferring tag unions

When the branches of an `if` or `match` evaluate to different [tags](./tags), the compiler does not pick one branch's type and reject the others. It collects the tags from every branch into a union, so a function that returns a tag per outcome needs no annotation:

```nanyx
def getMessage = {
  def message = "Hello, from Nanyx!"
  if false then #some(message) else #noMessage
}

-- inferred as `() -> #some(string) | #noMessage`
```

The same applies across the arms of a `match`:

```nanyx
def classify = { n ->
  match n
    | 0 -> #zero
    | 1 -> #one(n)
    | _ -> #many(n)
}

-- inferred as `int -> #zero | #one(int) | #many(int)`
```

Only tags are collected this way. Branches of other types still have to agree, so an `if` with an `int` in one branch and a `string` in the other is an error. Payloads are unified per tag, which means `#some(1)` in one branch and `#some("one")` in another is also an error, because a single `#some` cannot carry both.

An annotation still makes sense when you want the union fixed up front, for example to let a branch you have not written yet return a tag that no current branch produces:

```nanyx
def getMessage: () -> #some(string) | #noMessage | #unreadable(string) = {
  if false then #some("Hello") else #noMessage
}
```

## Positional vs named inference

When functions are unannotated, Nanyx assumes that any deconstructed arguments are positional. If you want to use named parameters, annotate the function type:

```nanyx
import nanyx/math as math

-- Inferred as `float, float -> float` with positional parameters
def magnitude = { x, y -> math.sqrt(x * x + y * y) }
```

```nanyx
import nanyx/math as math

-- The annotation makes field names part of the function signature
def magnitude2: (x: float, y: float) -> float = { x, y ->
  math.sqrt(x * x + y * y)
}
```

Field names in function signatures should be a deliberate choice, since callers must use the field names to call the function:

```nanyx fragment
magnitude2(3.0, 4.0) -- ✗ This will not compile because the function expects named parameters

magnitude2(x = 3.0, y = 4.0) -- The correct way to call a function with named parameters
```

This is the one rule for named fields everywhere in the language: it applies equally when constructing a record from a type alias (see [Constructing records from a type alias](../tour/records#constructing-records-from-a-type-alias)), so `Point(x = 3, y = 4)` is correct and `Point(3, 4)` is an error for a type with named fields.

Also, when fields in a function signature are named, a lambda for it takes them by name, as any deconstruction of named fields does: its parameters are the fields' names, in any order. To give a field another name, deconstruct the input with a record pattern, in brackets, where `field = localName` renames a field and `field` alone is short for `field = field`:

```nanyx
import nanyx/math as math

def magnitude2: (x: float, y: float) -> float = { x, y ->
  math.sqrt(x * x + y * y)
}

-- or

def magnitude3: (x: float, y: float) -> float = { (x = innerX, y = innerY) ->
  math.sqrt(innerX * innerX + innerY * innerY)
}

println(magnitude3(x = 3.0, y = 4.0))

-- 5.0
```

A pattern may name some fields alone and rename others:

```nanyx
def digits: (x: int, y: int) -> int = { (x, y = b) ->
  x * 10 + b
}

println(digits(x = 4, y = 2))

-- 42
```

A parameter that is none of the fields' names, as in `{ a, b -> ... }` for `(x: float, y: float) -> float`, is an error ([NYX0280](../standard-tools/errors#nyx0280)).

# Partial annotations

An annotation does not have to spell out the whole type. Write `_` for any part of it and the compiler infers that part, as it would with no annotation at all:

```nanyx
def xs: list(_) = [1, 2]

-- inferred as list(int)

def add: int, _ -> _ = { a, b ->
  a + b
}

-- inferred as int, int -> int

def answer: #ok(_) | #failed(string) = #ok(42)
-- the payload of #ok is inferred as int
```

This is useful when one part of a type is worth stating, such as a function's input, and the rest is obvious from the code. The parts you do write are still checked, so `def xs: list(_) = "hello"` is a type error.

Each `_` is a type of its own, and is filled in by inference rather than standing for any type. A named type variable is different: `a -> a` promises that the function works for every `a`, while `_ -> _` only says that it takes something and returns something, and leaves the rest to inference. So `def inc: _ -> _ = { x -> x + 1 }` is `int -> int`, where `def inc: a -> a = ...` is an error. A def whose annotation has holes is generalised just as an unannotated one is, so `def id: _ -> _ = { x -> x }` is still `α -> α`.

In an editor, hovering over a `_` shows the type it was inferred to be.

A `_` a context is applied to is the type the body uses the context's members at. Here `bar` and `baz` are called with `a`s, so the type is `[Foo(a)] a, a -> a`:

```nanyx fragment
def doFoo: [Foo(_)] a, a -> a = { a, b -> bar(a, baz(a, b)) }
```

A call finds the context's instance at the type the `_` stands for, so it must be a type the rest of the annotation names, or one written out such as `int`. If the body never uses the context, nothing says what the `_` is, and it is an error (NYX0236).

`_` can be used wherever the type of a value is written: a def's annotation, a local def's or a lambda parameter's. It cannot be used in a `type` definition, which says what a type is and so has nothing to infer it from:

```nanyx
type Names = list(_)
-- error NYX0216: '_' cannot be used in the definition of the type 'Names', only in the type of a value
```

# Exported values

By convention, exported values should be annotated:

```nanyx fragment
export def add = { a, b -> a + b }
-- Linter warning: missing type annotation

export def add: (int, int) -> int = { a, b -> a + b }
```

Although the language itself doesn't mandate this practice, the [official style linter](../standard-tools/official-linter) will emit a warning if this is not followed.

# Target typing

A call can take its type from where it is written: the type a def writes, or the parameter it is passed to. A function
that only gives back a value of a type, such as a decoder, finds the context for the type it is expected to give:

```nanyx
type Person = (name: string)

context Decode(a) = (decode: string -> a)

def Person.decode: string -> Person = { s ->
  Person(name = s)
}

def parse: [Decode(a)] string -> a = { json ->
  decode(json)
}

def person: Person = parse("Ada")

println(person.name) -- Ada
```

A later use doesn't fix a value's type. `def obj = parse("Ada")` followed by `def person: Person = obj` is an error
([NYX0283](../standard-tools/errors#nyx0283)), since nothing in `obj`'s definition says which `Decode` to use. Write the
type on the def, as above, or give the function a [type argument](../language-guide/type-arguments), `type a`, and pass the
type to it: `parse(type Person, "Ada")`.
