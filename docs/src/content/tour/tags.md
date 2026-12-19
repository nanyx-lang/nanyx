---
title: "Tags"
description: "Literal tags and tag unions"
order: 9
---

Tags are a foundational feature in Nanyx, somewhat similar to symbols/atoms in Ruby and Erlang or string literal types in TypeScript and Scala. They are the building blocks of _tag unions_, where a tag represents a single named case and tags can be combined into types that represent a choice between cases, with each case optionally carrying its own data. This gives Nanyx a lightweight and structural way to model enums, alternatives, and discriminated unions without introducing a separate kind of type declaration.

A tag is both a value and its own type. The tag name identifies the exact value, which makes tags useful for precise modelling and pattern matching. Tags use camel-cased names in the same way as other value identifiers, such as `#ok`, `#error`, `#notFound`.

> Tags that start with a capital letter are reserved for use as custom patterns. For the full model and examples, see [Custom patterns](../language-guide/custom-patterns).

# Tags as values and types

You can use tags directly as values:

```nanyx
def x = #myTag
```

You can also annotate with a specific tag type:

```nanyx
def y: #mySecondTag = #mySecondTag
```

# Tag unions

Tag types are most useful when combined into unions. A tag union is a type that can be one of several tagged cases, and can be used anywhere a type is expected. For example, a function that can return either an `#ok` or a `#notFound` tag can be typed as follows:

```nanyx fragment
def f: string -> #ok | #notFound = { s ->
  ...
}
```

```nanyx
type Color = #red | #green | #blue

def myFavoriteColor: Color = #green
```

Using plain tags gives you an enum-like shape (while remaining structural).

You rarely have to write a union out by hand. When different branches of a function return different tags, the compiler infers the union for you; see [Inferring tag unions](./type-inference-and-annotations#inferring-tag-unions).

# Payloads

Tags can also carry payloads, allowing them to function as discriminated unions or sum types:

```nanyx
type Color = #red | #green | #blue | #custom(string)
```

In type syntax, a tag with payload is written `#tagName(PayloadType)`. The payload can be any type, including a record or another tag union:

```nanyx
type Shape = #circle(float) | #rectangle(width: float, height: float)
```

```nanyx
type AuthResult = #authenticated(username: string) | #rejected(#invalidCredentials | #expiredToken)
```

A record payload shares the tag's brackets, positional fields and all, as a record type writes them:
`#rect(string, width: float, height: float)` is `#rect((string, width: float, height: float))`.

A tag that carries the unit value `()` is written with empty brackets, in values and in types alike, just as a function that takes nothing is called `f()`. `#done()` is `#done(())`:

```nanyx
def finished: #done() | #rejected(string) = #done()
```

One such tag has a name of its own: `ok` is `#some()`, success with nothing to give. It is a reserved word, written without a `#`, and it is the same in a value, a type and a pattern. A function that is run for what it does, such as one that writes a file or changes an array, gives `ok` or a failure, and because `ok` is a `#some`, `try` and the [option helpers](../stdlib/prelude-results) work on it as they do on any result:

```nanyx
def check: int -> ok | #negative = { n ->
  if n < 0 then #negative else ok
}
```

A tag without a payload is the same tag with the unit payload: `#some` is `#some()`, as a type, a value and a pattern. So a tag without a payload fits wherever the tag with any payload is expected, its payload `()`: a function that gives `#some | #failed(string)` can be used with `try` and the other helpers written for `#some(a) | r`, which take it as `#some(())`. At run time the two are one value, the tag's code, and neither is ever on the heap.

```nanyx fragment
def write: int -> #some | #failed(string) = { n -> if n > 0 then #some else #failed("bad {n}") }

def done: #some() | #failed(string) = write(1)
```

# Tags for function flags

Tag unions are great for readable flags and mode parameters. They make legal options explicit in the function type:

```nanyx fragment
def openFile: (string, (#read | #readwrite)) -> File
  = { fileName, mode ->
    ...
  }

def file = openFile("file.txt", #readwrite)
```

# Polymorphic tag unions

Because tag unions are structural, functions can be written that require specific cases while allowing unknown cases to pass through. This is a common pattern for reusable APIs.

For example, the prelude has a `mapSome` function that transforms only the `#some` case of a given union type and preserves everything else:

```nanyx
def mapSome: (#some(a) | r), (a -> b) -> #some(b) | r = {
  | #some(a), f -> #some(f(a))
  | other, _ -> other
}
```

This preserves non-success cases while still transforming success values:

```nanyx
import nanyx/math as math

def x: #some(string) | #notFound = #some("hello")
def y: #some(int) | #divideByZero = #some(-3)

println(x \mapSome { .length })
println(y \mapSome { \math.abs })
```

The variable `r` is the union's *rest*: the tags it has besides those it names. A union has at most one rest, so `#some(b) | r | s` is an error (NYX0259): two rests would stand for the same other tags.

`other` can be returned as an `r` because the arm before it takes every `#some`, so `other` is never one. The same holds for a catch-all inside a pattern, in a list's item, a tuple's field or a tag's payload, when an earlier arm takes every value of a tag there and is a catch-all everywhere else:

```nanyx
def allSomeOnto: list(#some(a) | r), list(a) -> #some(list(a)) | r = {
  | [], acc -> #some(list.reverse(acc))
  | [#some(x), ...rest], acc -> allSomeOnto(rest, [x, ...acc])
  | [other, ...rest], acc -> other
}
```

For broader union and matching patterns, see [Pattern matching](./pattern-matching) and [Types](./types).

# Runtime behavior

Despite their similarity to string literal types, tags are **not** strings at runtime. A tag is its own runtime value kind, so `#ok` is not the same thing as `"ok"`.

That said, converting a tag to text gives the expected name:

```nanyx
def t = #readwrite

println("{t}") -- #readwrite
```

This is useful for logging and debugging, but it does not change the underlying runtime type of the value.
