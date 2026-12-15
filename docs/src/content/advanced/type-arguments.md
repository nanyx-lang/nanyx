---
title: "Type arguments"
description: "Passing a type to a function with type, and matching on a type's description to read and build its values"
order: 2.7
---

A function can take a type as an argument. This is how a caller says which type it wants where nothing else says it, as for a function that only gives back a value of the type, such as a decoder.

A type argument is a value. The expression `type int` is a value that stands for the type `int`, and its type is `Type(int)`: `Type(a)` is the built-in type of a value that stands for the type `a`. So a parameter that takes a type is written with that type, `Type(a)`, as any other parameter is written with its own, and the caller passes the type with `type` in front of it:

```nanyx
context Decode(a) = (decode: string -> a)

def int.decode: string -> int = { text ->
  text.length
}

def bool.decode: string -> bool = { text ->
  text == "yes"
}

def deserialise: [Decode(a)] Type(a), string -> a = { t, text ->
  decode(text)
}

println(deserialise(type int, "abc")) -- 3
println(deserialise(type bool, "yes")) -- true
```

`a` is a type variable like any other: passing `type int`, a `Type(int)`, where a `Type(a)` is expected fixes `a` as `int`, which picks the [context](./contexts) instance `Decode(int)`. Inside generic code, `type a` passes on a type variable of its own.

A named parameter can take a type too, as `into: Type(a)`. Like any [named parameter](../tour/functions#named-parameters), it is passed by name, `into = type int`, and the lambda names it as the field:

```nanyx
context Decode(a) = (decode: string -> a)

def int.decode: string -> int = { text ->
  text.length
}

def parse: [Decode(a)] (string, into: Type(a)) -> a = { text, into ->
  decode(text)
}

println(parse("abcd", into = type int)) -- 4
```

A positional and a named type argument differ only in whether the parameter has a name. The field's name and the type variable are separate, but a signature can make them one, `into: Type(into)`, and then names the type `into` in its contexts and its result, `[Decode(into)] (string, into: Type(into)) -> into`. That name can't be a built-in type's, as `list: Type(list)` would be (NYX0270).

A type argument is not an [associated type](./contexts#associated-types). An associated type, written `elem: type` in a context, is a member whose value is a type, which an instance fixes and a signature names; a type argument is a value that stands for a type, which a caller passes. The two meet where a generic function passes its associated type on as a value, `type elem`.

Earlier releases wrote a type argument's parameter `type a`, or `into: type` for a named one. Those forms are errors now (NYX0282), whose fix rewrites them.

`type` is always written at the call, and a type argument is never left out, even where the type the call gives back would say what it is: `def n: int = deserialise("abc")` is an error that says to pass `type int` (NYX0271). A function that takes a type argument is otherwise a function like any other, so it can be piped into, wrapped in a lambda and passed as a value.

A type argument is known at compile time: it is never chosen with `if` or `match`, and a list never holds two of different types (NYX0272). It costs nothing when the program runs.

A function that is given a value of type `a` needn't take a `Type(a)` as well: it can require the prelude's context `Typed(a)`, whose one member is the value `typeOf: Type(a)`. The compiler gives an instance of it for every type, so the caller passes nothing more:

```nanyx
context Show(a) = (show: a -> string)

def int.show: int -> string = { n ->
  "int {n}"
}

def showAt: [Show(a)] a, Type(a) -> string = { value, t ->
  show(value)
}

def describe: [Typed(a), Show(a)] a -> string = { value ->
  showAt(value, typeOf)
}

println(describe(5)) -- int 5
```

`Typed` doesn't replace type arguments: in `[Typed(a)] string -> a`, nothing at the call says what `a` is. A `use` can load an instance of `Typed` as of any context, but the only `Type(int)` value is `type int`, so it stands for the same type.

# Inspecting a type

Generic code inspects a type argument by matching on it. Each arm is a tag of the type's description, and an arm that says what the type is tells the checker too: in the `#int` arm below, `a` is `int`, so `value + 1` checks, and in the `#string` arm it is `string`. The function is checked once, as all generic code is, not once for each type it is called at:

```nanyx
def describe: a, Type(a) -> string = { value, t ->
  match t
    | #int -> "the int {value + 1}"
    | #string -> "the string " ++ value
    | #list(elem) -> value \list.map { x -> describe(x, elem) } \string.join(", ")
    | #record(r) ->
      r.fields
        \list.map { f -> f.name ++ " = " ++ describe(f.get(value), f.type) }
        \string.join(", ")
    | else -> "something else"
}

println(describe(41, type int)) -- the int 42
println(describe((x = 1, y = 2), type (x: int, y: int))) -- x = the int 2, y = the int 3
```

The tags are:

- `#int`, `#float`, `#bool`, `#string`, `#unit`, `#char` for a [character](./types-in-depth#characters), and `#int8` to `#uint64` and `#float32` for the [sized numbers](../tour/types#basic-types), `#int32` for `Int32` and `#uint8` for `UInt8`: the type is that one.
- `#list(elem)`, `#array(elem)` and `#set(elem)`, and `#map(key, value)`: the type is that collection, of an element type the checker never learns, which `elem` is the `Type` of. So the `#list` arm above calls `describe` again for each element, with `elem`.
- `#function`: the type is a function's. Its input and output aren't described.
- `#record(r)`: the type is a record, a tuple, or a nominal type made from one, seen from its home module. `r` is a `RecordInfo(a)`, with the type's `name`, its `module` (a file's name, or a standard-library module's import path) and its `doc` comment, each empty for a record written out, the `parameters` it is applied to, and its `fields` in the order the type writes them.
- `#union(u)`: the type is a union of tags. `u` is a `UnionInfo(a)` with the same `name`, `module`, `parameters` and `doc`, and its `cases`.
- `#nominal(n)`: a nominal type seen from outside its home module, which shows only its `name`, `module`, `parameters` and `doc`, so its own module decides how it is written and read. Where a `Type` value is seen from is where its `type X` is written, so the `typeOf` of a [`Typed`](./contexts#typeda) instance, which the prelude writes, sees every nominal type of yours as `#nominal`.

Each field of `r.fields` has a type of its own, which the checker never learns: a field `f` has its `name`, its `type`, a `Type` of it, `get`, which takes a value of `a` and gives the field's value, the [`attributes`](../tour/attributes#attributes-on-fields) written before it, each with its `name` and its `arguments` as pairs of text, and `default`, `#some` of the field's [default](../tour/records#fields-with-defaults) if its type gives it one, as it gives `#none` to a field that [may be absent](../tour/records#fields-that-may-be-absent), and `#none` if it has none. Since `f.get(value)` and `f.type` are of the same type, the call `describe(f.get(value), f.type)` checks, whatever the field's type is. A case of `u.cases` has its `name`, its payload's `type` (`()` for a tag without one), and `get`, which gives `#some(payload)` for a value of that case and `#none` otherwise. A value of a field's or an element's type can only be used where it is opened: giving it back from the lambda or the arm is an error (NYX0274), as it could then be given where another field's type is expected.

A `match` on a type that leaves out a tag and has no `else` is a non-exhaustive match (NYX0203), and a pattern that isn't a description's tag is NYX0273. A function that calls itself at the type of a part, as `describe` does, must write its type, so that it can be called at other types.

# Building a value

A description builds a value as well as taking one apart, which is what a decoder needs. A record's `r.build` is given a function that gives each field's value, as `#some(value)`, or fails; it calls it with each field in turn and gives `#some` of the record, or the first failure, with no record made. A case's `c.build` makes a value of its union from a payload of the case's type:

```nanyx
def zeroOf: Type(a) -> #some(a) | #noCases | #noZero = { t ->
  match t
    | #int -> #some(0)
    | #string -> #some("none")
    | #record(r) -> r.build { f -> zeroOf(f.type) }
    | #union(u) ->
      match u.cases
        | [c, ..._] ->
          match zeroOf(c.type)
            | #some(payload) -> #some(c.build(payload))
            | failure -> failure
        | [] -> #noCases
    | else -> #noZero
}

type Size = #small(int) | #large

println(zeroOf(type (name: string, size: Size))) -- #some(name = none, size = #small(0))
println(zeroOf(type (ratio: float))) -- #noZero
```

A decoder that finds no value for a field can give its `default` when it has one, `match f.default | #some(value) -> #some(value) | #none -> #missing(f.name)`, so that a record read from text written before the field was added still reads.

The function given to `r.build` must give a value of whichever field it is given, so the checker gives it a field whose type is one of its own, which it never learns, and checks that it gives a value of that type: `f.type` is how to make one, as `zeroOf(f.type)` does. A function that gives a value of one particular type, as `{ f -> #some(1) }` would, is a type mismatch. A nominal type seen from outside its home module has no `build`, since its description shows no structure.
