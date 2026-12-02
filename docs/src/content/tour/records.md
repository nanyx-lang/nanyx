---
title: "Records and tuples"
description: "Structural records, tuples, and field rules"
order: 2.5
---

Records and tuples are a core way to model data in Nanyx; they allow you to group related values together with fields on a single object. 

Fields can be either _positional_ or _named_, meaning that you can mix and match named and positional fields in the same value, as long as all the positional fields come first.

Records and tuples are actually one unified feature in Nanyx; a tuple is just a special case of record where all the fields are positional.

# Record values

Create a record by listing its fields and values inside parentheses. For named fields, use `name = value`:

```nanyx
-- Record with named fields
def alice = (name = "Alice", age = 30, email = "alice@example.com")
```

You can also use positional fields:

```nanyx
-- Record with positional fields (aka a tuple)
def point = 10, 20
```

A tuple is written in brackets, `(10, 20)`, but for a def's value, after the `=`, where it needs none.

A positional field's name is its position: the fields of `(10, 20)` are `` `0` `` and `` `1` ``. So a field written with a number for its name, `` (`0`: int, `1`: int) ``, is a positional field, the same as `(int, int)`, and the formatter writes it that way.

Because records and tuples are unified, both styles can be combined in one value:

```nanyx
-- Mixed record with both positional and named fields
def mixed = (1, 2, label = "origin", unit = "px")
```

# Record types

A record type uses the same shape as a record value, but with type annotations on fields:

```nanyx
def config: (host: string, port: int) = (host = "localhost", port = 8080)
```

When you use the same structure in multiple places, define a named type alias:

```nanyx
type Person = (name: string, age: int, email: string)
```

Then reference that alias in annotations:

```nanyx fragment
def alice: Person = (
  name = "Alice"
  age = 30
  email = "alice@example.com"
)
```

# Constructing records from a type alias

A record type alias is also callable as a constructor. Calling it builds a value of that shape:

```nanyx
type Point = (x: int, y: int)

def p = Point(x = 3, y = 4)
```

The arguments follow exactly the same rule as any other call: positional fields are passed positionally and named fields are passed by name. Since `Point` has named fields, `Point(3, 4)` is an error. For a type with positional fields, such as `type Pair = (int, int)`, the constructor is called positionally: `Pair(3, 4)`.

# Fields with defaults

A named field of a type may have a default, written after its type. A record of the type that leaves the field out
gets the default:

```nanyx
type Options = (url: string, timeout: int = 30, tags: list(string) = [])

def o = Options(url = "https://example.com")
println("{o.timeout} {o.tags}") -- 30 []
```

A default is filled in wherever a record is written where the type is expected: in a call of its constructor, in a def
annotated with it, and in a record nested in one of those, as a field's value, an item of a list or a tag's payload:

```nanyx fragment
def p: Options = (url = "https://example.com", timeout = 5)

type Config = (main: Options, mirrors: list(Options))

def c: Config = (main = (url = "a"), mirrors = [(url = "b"), (url = "c", timeout = 1)])
```

A record that already exists is never filled in: given `def x = (url = "a")`, `def o: Options = x` is an error, as
`x` has no `timeout`. To make a record of the type from one with some of its fields, spread it in the constructor.
What the spread gives is kept, and the defaults fill in the rest:

```nanyx fragment
def partial = (url = "a")
def o = Options(...partial, timeout = 5)  -- tags = []
```

A default belongs to the type's name, not to its shape: `Options` is still the record of all three fields, and another
name for the same shape has defaults of its own, or none. A pattern never fills in a default either: one that leaves a
field out ends in `...`.

A default can be any expression of the field's type that needs no context. It is evaluated each time it is filled in,
so two records never share one, and its names are those of the module the type is declared in, so it can call a
private def there, even when a module in another package fills it in. It can't read the record's other fields.

Only a named field of a type a `type` declares at the top level of its module has a default. A default on a positional
field ([NYX0330](../standard-tools/errors#nyx0330)), or on a field of a record type no `type` names, such as a field's
own type, `(limits: (requests: int = 100))` ([NYX0331](../standard-tools/errors#nyx0331)), is an error.

# Structural typing

Record types are structural, meaning compatibility is based on shape rather than explicit inheritance. If two types have compatible fields, they can be used interchangeably where appropriate.

```nanyx
type Named = (name: string)
type Person = (name: string)

def john: Named = Person(name = "John")
```

# Closed and open records

A record type is _closed_: it has exactly the fields it lists, no more and no fewer. A record with an extra field is a different type, so it can't be passed where the smaller record is expected:

```nanyx
def f: (x: int, y: int) -> int = { x, y ->
  x + y
}

def data = (x = 1, y = 2, z = 3)

f(data) -- ✗ error NYX0201: `f` takes no field `z`
```

This is what makes named arguments safe. A function's parameters are a record, so a misspelled argument such as `f(x = 1, y = 2, verbos = true)` is an error rather than silently ignored.

To accept any record that has _at least_ some fields, end the type with `...`. This makes it _open_:

```nanyx
def g: (x: int, y: int, ...) -> int = { x, y ->
  x + y
}

def data = (x = 1, y = 2, z = 3)

println(g(data)) -- 3: `z` is one of the other fields
```

Give the other fields a name, as in `...r`, when a type needs to say that two records have the same ones. Here, whatever else the input has, the output has too:

```nanyx
def moveRight: (x: int, ...r) -> (x: int, ...r) = { p ->
  p with (x = p.x + 1)
}

def moved = moveRight(x = 1, y = 2, label = "a")
-- moved: (label: string, x: int, y: int)

println("{moved.label} is at {moved.x}") -- a is at 2
```

A spread does the same: `(...p, x = p.x + 1)` is `p` with its `x` set, of `p`'s own type. It can set only the fields the
type says `p` has, since whatever else `p` has may already be any of the others: a spread of an open record can't add a
field (NYX0231).

`...` only covers named fields. A record's positional fields are always exactly the ones its type lists, so a function of two positional parameters can't be called with three.

You rarely need to write `...` yourself. When the compiler infers a function's type from the fields it reads, the type it infers is already open:

```nanyx
def area = { r -> r.width * r.height }
-- inferred as `(height: int, width: int, …) -> int`

println(area(width = 2, height = 3, colour = "red")) -- 6: the extra field is fine
```

An editor writes a record's fields in the order they are written, in its type or where it is made, and those of a record inferred from the fields read in alphabetical order, with its other fields as an ellipsis, `…`, where you would write `...`. The order is only how it is shown: `(x: int, y: int)` and `(y: int, x: int)` are one type. The other fields get a name, such as `…ω`, only where the type uses them twice.

An annotation is taken exactly as written, so annotate with `...` when you mean "at least these fields".

[Record patterns](./pattern-matching#records) follow the same rule. A pattern names every field of the record, or ends in `...` to leave the others out, whether it writes them with `=` or not:

```nanyx fragment
match person
  | (name = "Alice", ...) -> "Found Alice"
  | (name = n, age = a) -> "{n} is {a}"
```

# Records vs tuples

In Nanyx, tuples and records are one unified structure. A tuple is just a record whose fields are all positional.

This is why you can mix positional and named fields in the same value:

```nanyx
def mixed = (1, 2, label = "origin", unit = "px")
```

The one ordering rule is: all positional fields must come before any named fields.

```nanyx
-- Valid
def valid = (10, 20, x = 10, y = 20)

-- Invalid (named field before positional field)
-- def invalid = (x = 10, 20)
```

# Fields that may be absent

A field that may have no value says so in its type, with a union of tags. The usual one is `#some(T) | #none`, the same type the standard library gives back when it may find nothing:

```nanyx
type Person = (name: string, petsName: #some(string) | #none)

def alice = Person(name = "Alice", petsName = #some("Rex"))
def bob = Person(name = "Bob", petsName = #none)

def describe = { (person: Person) ->
  match person.petsName
    | #some(pet) -> "{person.name} has a pet called {pet}"
    | #none -> "{person.name} has no pet"
}

println(describe(alice))
println(describe(bob))
```

The field is always there, so a record of this type is built with a value for it, `#none` when there is nothing to say. Tags of your own can say why a value is missing, as `#unknown | #declined | #some(string)` does.

A field of a type can say this in short with `?`. `petsName?: string` is `petsName: #some(string) | #none` with the
default `#none` (see [Fields with defaults](#fields-with-defaults)), and its type is that union wherever it is read. A
record of the type gives it a `string`, which is wrapped in `#some`, gives it an option as it is with `?` after the
field's name, or leaves it out:

```nanyx
type Pet = (name: string, nickname?: string)

def found = #some("Rexy")

def describe = { (pet: Pet) ->
  match pet.nickname
    | #some(nick) -> "{pet.name}, called {nick}"
    | #none -> pet.name
}

println(describe(Pet(name = "Rex", nickname = "Rexy"))) -- Rex, called Rexy
println(describe(Pet(name = "Rex", nickname? = found))) -- Rex, called Rexy
println(describe(Pet(name = "Rex"))) -- Rex
```

Which one is meant depends on how the field is written, never on the value's type, so a field whose type is itself an
option, `value?: #some(int) | #none`, wraps it once more. `x? = o` for a field that isn't marked optional is an error
([NYX0332](../standard-tools/errors#nyx0332)), and so is `?` where a default couldn't be, such as on a field of a
record type no `type` names. A type alone can't be marked optional: `string?` is an error, which says to write the union
instead.

`with` sets a field to what it is given as it is, since the record it updates may not carry the type's name: it sets an
optional field to an option, `p with (nickname = #some("Rexy"))`. To give it a `string`, make the record with the
type's constructor and a spread, `Pet(...p, nickname = "Rexy")`. `p with (nickname = "Rexy")` is an error that says both
([NYX0333](../standard-tools/errors#nyx0333)).
# Fields that hold functions

A field can hold a function. Call it as you would call a function, through the record: `counter.add(1, 2)` calls the function in `counter`'s `add` field.

```nanyx
type Counter = (add: (int, int) -> int, describe: () -> string)

def make = { (start: int) ->
  Counter(add = { x, y -> start + x + y }, describe = { "starts at {start}" })
}

def counter = make(10)
println(counter.add(1, 2)) -- 13
println(counter.describe()) -- starts at 10
```

The record must be a name in scope, as `counter` is here. A function attached to the record's type is still called with a pipe, `counter \reset`, not with a dot.

# Copy and update (non-destructive mutation)

Records are typically treated immutably. To create a modified copy, use `with`, and write the fields it changes in brackets after it.

Update a single field:

```nanyx
def alice = (name = "Alice", age = 30)
def olderAlice = alice with (age = 31)
```

Update multiple fields at once:

```nanyx
def user = (name = "Alice", age = 30, email = "old@example.com")
def updatedUser = user with (age = 31, email = "alice@example.com")
```

You can also chain `with` for nested records:

```nanyx
def line = (range = (start = (character = 0)))

def updatedLine = line with (
  range = line.range with (start = line.range.start with (character = 4))
)
```

The brackets are always written, so a `with` in a call's arguments or a list ends where they do: `move(p with (x = 1), 2)`
passes two arguments. Without them, `p with x = 1` is a syntax error.

This preserves the original value and returns a new record with only the specified fields changed. This means that the result of a `with` expression is always of the same type as the input record.

# Record spread (`...`)

Nanyx also supports record spread using the `...` sigil (similar to JavaScript).

Spread can combine any number of source objects, interleaved with explicit field definitions:

```nanyx
def defaults = (host = "localhost", port = 8080)
def env = (port = 9000)
def cli = (logLevel = "debug")

def config = (...defaults, protocol = "https", ...env, ...cli)
```

The parts are evaluated in the order they are written, and a later part's field replaces an earlier one's: here `config.port` is `9000`. Each record spread must be one whose fields are known where it is spread; a lambda's parameter whose type nothing has fixed yet can't be spread. The other fields of a record with a spread are written by name.

`with` and spread solve related but different problems:

- `with` has exactly one input object.
- The result of `with` is always the same type as that input object.
- Spread can merge any number of objects and new field definitions.
- The result of spread can be any arbitrary record type.

--- 

For the broader type-system overview, see [Types](./types).
