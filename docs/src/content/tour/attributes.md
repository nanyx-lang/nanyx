---
title: "Attributes"
description: "Metadata annotations such as @entry and @partial"
order: 13
---

Attributes are annotations that start with `@` and modify how the compiler treats the declaration that follows.

# Basic syntax

Place an attribute immediately before the declaration it applies to:

```nanyx fragment
@entry
def main = { ... }
```

```nanyx fragment
@partial module utils
```

A declaration can have one or more attributes, each on its own line. An attribute may also precede a member in a `context` declaration.

An attribute that takes an argument has it in parentheses straight after its name, written as a tag's payload is: `@customKeywordType(#bind)`. Several values make a tuple and named ones a record. `@entry` takes no argument.

# Common attributes

## `@entry`

Marks the program entry point: the function the runtime calls when the package is run. A package may contain at most one `@entry`.

```nanyx
module main

@entry
def main = {
  println("Hello, World!")
}
```

See [Hello, World!](../getting-started/hello-world) and [Entrypoints](./packages#entrypoints).

## `@partial`

Marks a file's module declaration as one fragment of a module split across files. It is written on the declaration's line, and every file of the module must have it.

```nanyx fragment
@partial module utils
```

See [Partial modules](./modules#partial-modules).

## `@customKeywordType(...)`

Says how a custom keyword of a workflow behaves. A workflow builder runs its block under a context whose members are its keywords, and the attribute is placed before the member's declaration in that `context`.

```nanyx fragment
context Async = (
  @customKeywordType(#bind)
  await: [c] (Task(a), ([c] a -> Task(b))) -> Task(b)
)
```

See [Workflows](../advanced/workflows).

## `@extern(...)`

Declares a foreign function: a function the WebAssembly module imports from its embedder, such as a WASI call. Its two arguments are the import's module and name, and the def has a type and no value. The type takes and returns only WebAssembly's value types (`Int32`, `Int64`, `Float32`, `Float64`, or `()` for no result), and requires `HostRuntime`, so only a [host](../advanced/hosts) can call it.

```nanyx fragment
@extern("wasi_snapshot_preview1", "args_sizes_get")
def argsSizesGet: [HostRuntime] Int32, Int32 -> Int32
```

See [Foreign functions](../advanced/hosts#foreign-functions).

## `@component`

Exports a function from the component that `nanyx build` writes, for a component written in another language to call.
The def must be exported from its module, whose name is the WIT interface it is exported in, and its type is written
into the component's WIT as it is: a `float` is an `f64`, a `string` a `string`, a named record a `record` and a
named tag union a `variant`. A function, a context or a type variable can't cross a component's boundary, so a type
that has one is an error.

```nanyx fragment
module shapes

@component
export def area: float, float -> float = { width, height -> width * height }
```

An export whose type writes the contexts it requires, as `[Clock] int -> int` does, runs under its host's, as the
entry point does; a context the host doesn't provide is an error at the attribute. A package with `@component` defs and
no `@entry` is a library component: `nanyx build` writes a component that exports them and has no `run`. See [Components](../deep-dives/components#a-programs-own-exports).

## `@import(...)`

Declares a function another component exports, which the component that `nanyx build` writes imports and calls. Its
arguments are the WIT interface's full name, with its version, the function's name, which is the def's in kebab case
if it is left out, and the names of the function's parameters, which are `p0`, `p1` and on if they are left out. The
def has a type and no value, and its type crosses a component's boundary as `@component`'s does.

```nanyx fragment
@import("acme:geometry/shapes@1.0.0", "area", ["width", "height"])
def area: float, float -> float
```

Only a component can call it, so `nanyx run` and `nanyx test` report an error where a program calls one. See
[Components](../deep-dives/components#a-programs-own-imports).

## `@test`

Marks a def as a test: a block, which takes no arguments and gives back `()`, that checks what it is about with
`assert`. It can sit beside the code it tests, where it sees the module's private definitions, or in a file the
manifest's `tests` selects, or a test package, which see only what a module exports
([Test files](./packages#test-files)). Tests beside their code suit a script or a small program; in a library or a
larger program they are poor style, and its tests belong in test files or a test package, where they check what its
users can see.

```nanyx fragment
def double: int -> int = { n -> n * 2 }

@test
def `doubles` = {
  assert(double(2) == 4)
}
```

Tests are part of a test build alone, and every other build leaves them out, so only another test may refer to one
(`NYX0311`), and linters don't report a test as unused. A def of another type is an error (`NYX0310`).
[`nanyx test`](../standard-tools/command-line#nanyx-test) runs them.

A test runs under the test host, which provides `Console`, whose output it keeps and shows only for a test that fails,
`Random`, seeded so that a test draws the same numbers when it runs with the same seed, and `Async`, so it can call
code that waits, as code that reads files does. A test that requires any other context is an error (`NYX0312`), as an entry point is that requires one its host doesn't provide, so a test never
touches the file system or the environment unless it says so. It loads what it needs with `use`, as a fake that does
what the test wants:

```nanyx fragment
@test
def `loads the defaults when there is no config file` = {
  use FileSystem(readFile = { _ -> #notFound }, pathExists = { _ -> false })
  assert(config.load("app.toml") == Config.default)
}
```

For code that reads and writes files, [`filesystem.inMemory`](../stdlib/filesystem) runs a block with a `FileSystem`
that holds its files in memory, starting from the files it is given, so a test writes files and reads them back without
faking each member, and nothing reaches the disk:

```nanyx fragment
@test
def `saves the new port` = {
  filesystem.inMemory([("app.toml", "port = 8080")], {
    assert(config.save("app.toml", Config(port = 9090)) == #ok)
    assert(file.read(path.of("app.toml")) == #some("port = 9090"))
  })
}
```

[`filesystem.overlay`](../stdlib/filesystem) is the same over the real files, for a `@test(#io)` that reads the
package's own sample files: it reads them as they are, and keeps what the test writes in memory.

`@test(#io)` runs a test with the console host's real `Console`, `Env` and `FileSystem`, for a test that is
meant to read the package's files or the environment. It runs in the package's directory, or the script's, and what it
prints is still kept:

```nanyx fragment
@test(#io)
def `reads the sample config` = {
  assert(config.load("tests/sample.toml") == #some(Config(port = 8080)))
}
```

Where a test lacks only contexts `#io` provides, `NYX0312` says so, and an editor offers to mark the test
`@test(#io)`.

A test can't catch a crash, so `@test(#crashes)` marks one that passes only if it crashes, as `crash`, `orCrash` and a
failed `assert` do, and fails if it finishes. `@test(#crashes("text"))` passes only if the crash's message contains the
text. With `#io`, the two are written together, `@test(#io, #crashes)`:

```nanyx fragment
@test(#crashes("no first element"))
def `first of an empty list crashes` = {
  println(first([]))
}
```

An error the compiler found and deferred, such as a type error or a `match` that doesn't handle every case, isn't a
crash a test can expect, and fails it as it fails any test, and so do a runtime error, such as an integer overflow, and
running past the time a test has.

### Tests from a table

`@test(#cases(rows))` runs a test once for each row of a list of records, such as a
[table literal](../getting-started/basics#table-literals). The test takes one argument, the row, and takes it apart by
field name:

```nanyx
def double: int -> int = { n ->
  n * 2
}

def doubles = [
  | input | expected |
  | 1     | 2        |
  | 21    | 42       |
]

@test(#cases(doubles))
def `doubles each` = { (input, expected) ->
  assert(double(input) == expected)
}
```

Each row is a test of its own: it runs in an instance of its own, passes or fails alone, and keeps a trace of its own.
It is named by its number, from 1, with its values after it, as `nanyx test` reports it:

```
PASS main.`doubles each` [1] (input = 1, expected = 2)
PASS main.`doubles each` [2] (input = 21, expected = 42)
```

The rows are written out, so that `nanyx test --list` and the editor list them without running anything: a list in the
attribute, `@test(#cases([(word = "a", length = 1)]))`, or the name of a def of the same module whose value is one.
Anything else, such as a list a function builds, is an error (`NYX0013`). A row the test can't take is a type error at
`#cases`. `#cases` goes with `#io` and `#crashes`, `@test(#io, #cases(rows))`, and each row then runs with the real
contexts, or expects the crash.

### Tests in doc comments

A code block in a [doc comment](../getting-started/basics#doc-comments) fenced ```` ```nanyx test ```` is a test too:
its code is what a `@test` def's block would be, `assert`s and all, so an example in the documentation is checked
whenever the tests run.

````nanyx fragment
--| Doubles `n`.

  ```nanyx test
  assert(double(21) == 42)
  ```
export def double: int -> int = { n -> n * 2 }
````

It sees what its module exports and nothing else, as a user of the module would: its module is imported, unqualified
and under the last part of its name, so the block can write `double(21)` or `geometry.double(21)`. An `import` at the
top of the block imports another module for it. `@test`'s arguments follow `test`, as ```` ```nanyx test(#io) ```` and
```` ```nanyx test(#crashes("no")) ````, and ```` ```nanyx test skip=#123 ```` is a test that doesn't run until issue
#123 is fixed and the skip removed. A block fenced ```` ```nanyx fragment ```` is an example that isn't run.

In a script, which nothing imports, an example sees all the script's definitions, as its other tests do. The block is a
test's, so it gives back nothing: one that ends in a value, as `add(2, 3) == 5` does, is an error (`NYX0310`) until the
value is checked, `assert(add(2, 3) == 5)`.

Each is named by what its comment documents and its number there, from 1, and reported at its line in the comment:

```
PASS geometry.double.`example 1`
FAIL geometry.double.`example 2`  src/geometry.nyx:16:3
```

A block in the module's own doc comment is named by the module alone, `` geometry.`example 1` ``.

## `@allow(...)`

Lets a definition break [linter](../standard-tools/official-linter) rules: before a def, a local one too, or a top-level type, it suppresses the diagnostics of the rules it names inside that definition. Each rule is written as its linter and its name, with no spaces around the `/`, and several are separated by commas. It is the only attribute a block can hold.

```nanyx fragment
@allow(default/unusedBindings, default/unusedResults)
def draft: [Console] () -> int = { ->
  def rate = 2
  readLine()
  100
}
```

An `@allow` that suppresses nothing is itself reported, whenever a linter runs, under `lint/unusedAllows` (see [`@allow` that suppresses nothing](../standard-tools/official-linter#allow-that-suppresses-nothing)).

## `@baseUnit`

Marks a unit declaration as the default display unit of its dimension: the unit its values are written in when no other unit is chosen, as zero is. It may be a multiple of another unit, and is optional: a dimension with no `@baseUnit` is written in its default storage unit.

```nanyx fragment
@baseUnit unit s: Time = 1_000ms
```

## `@storageUnit`

Marks a unit declaration as the default storage unit of its dimension: the unit its values are stored as a number of. Without it, the compiler works it out, as the largest unit every unit declared with the dimension is a whole number of. Marking it keeps it from changing: a smaller unit added later is an error, not a change to what every value holds.

```nanyx fragment
@storageUnit unit ns: Time
```

See [Units of measure](../advanced/units-of-measure#dimensions-and-units).

## `@keepsDimension`

Marks a conversion of a number to another number type as one that keeps a measured value's dimension. Given a value of
a dimension, it converts the value's number and gives a value of the same dimension in the new storage, called or
piped. The number is the conversion's first parameter, and it may take more after it, as `float.toInt` takes a rounding
mode. The prelude's conversions, such as `int.toFloat` and `float.toInt`, are marked so.

```nanyx
@keepsDimension
def int.twiceAsFloat: int -> float = { n ->
  int.toFloat(n) * 2.0
}

println(int.twiceAsFloat(3))
println(1500ms \twiceAsFloat)
-- 6.0
-- 3.0s
```

It takes no argument, and on a def that isn't a conversion of a number to a number type, written with its type, it is
an error ([NYX0008](../standard-tools/errors#nyx0008)). See
[Changing the storage](../advanced/units-of-measure#changing-the-storage).

# Attributes on fields

A field of a record type's definition can have attributes of any name, written on the lines before it. The compiler gives them no meaning: a library reads them from the [type's description](functions#inspecting-a-type), as a JSON encoder reads the name to write a field under:

```nanyx fragment
type Account = (
  @json(name = "user_id")
  id: int
  @range(1, 10)
  level: int
)
```

An attribute's argument is made of literals: a string, a number, a bool or a tag, or a record or tuple of them (NYX0013 otherwise). A field's description gives each value as text, by its field's name or its position: `@json(name = "user_id")` has the argument `("name", "user_id")`, and `@range(1, 10)` the arguments `("0", "1")` and `("1", "10")`. An attribute on a field of any other record type, such as one written in a signature, is misplaced (NYX0008).

# Notes

- Attributes are compile-time metadata.
- Their meaning is defined by the compiler and language features that consume them.
- Prefer using documented attributes and patterns from the language guides.
