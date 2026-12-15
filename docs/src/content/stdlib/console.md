---
title: console
description: Reading from and writing to the terminal
order: 11
---

`Console` is in the console host's interface package, `nanyx.cli`, and the console host's prelude brings it, with
`print`, `println`, `eprint` and `eprintln`, into every module of a program, so it needs no import. A library
lists `nanyx.cli` in its dependencies and imports `nanyx.cli/console`. The program's `@entry` function runs in `Console`, so `print` and the rest are available in `main` without any setup; any other function that calls them must declare `[Console]` in its type.

```nanyx
match readLine()
  | #some(line) -> println("You said: {line}")
  | #endOfInput -> println("No input")
```

# dbg

`dbg` is built into the language rather than defined in this module, and needs no context:

```nanyx fragment
dbg: a -> a
```

It prints any value after where it was called, the file and the line, and gives the value back, so it can be put in
the middle of a pipeline. It prints to standard error, or wherever the host puts it: the HTTP host writes it to the
server's log ([Where `dbg` prints](../standard-tools/hosts#where-dbg-prints)).

```nanyx fragment
[1, 2, 3]
  \map { * 2 }
  \dbg
-- Prints: [main.nyx:3] [2, 4, 6]
```

The file is named by its path in its package, such as `src/main.nyx`, or for a script by its name. It doesn't print the
expression, which for a `dbg` in a pipeline would be the whole pipeline. A release build (`--release`) leaves `dbg` out:
`dbg(x)` compiles to `x`, which prints nothing, so a `dbg` left in code costs nothing there.

A value is printed as you would write it in code, from its type, whatever `toString` the type has:

| Value | Printed |
| --- | --- |
| `42`, `1.5`, `true` | `42`, `1.5`, `true` |
| `"Ada"` | `"Ada"`, in quotes and escaped |
| `#some(5)`, `#pair(1, "a")` | `#some(5)`, `#pair(1, "a")` |
| `(1, "a")`, `(name = "Ada", age = 36)` | `(1, "a")`, `(age = 36, name = "Ada")` |
| `[1, 2]` | `[1, 2]` |
| `["tea" => 3, "coffee" => 1]`, an empty map | `Map["tea" => 3, "coffee" => 1]`, `Map[]` |
| `Set.fromList([1, 2])`, an empty set | `Set[1, 2]`, `Set[]` |
| `Money(250)` | `Money(250)` |
| `()` | `()` |
| `{ n -> n + 1 }` | `<function int -> int>` |

A record's fields are printed in alphabetical order. A map's entries and a set's elements are printed in the order the map or set holds them, after its type's name. A nominal type is printed by its name around its shape, in its own module or any other.

# assert

`assert` is built into the language too, and needs no context:

```nanyx fragment
assert: bool -> ()
```

It does nothing when its condition is `true`. When it is `false`, the program crashes, with where the `assert` is, the
`assert` as written, and the values in it, each printed as `dbg` prints it. For `==`, those are what was `expected`,
its right side, which is shown though it is written out in full, and what came back, its `actual` left side; for
another comparison, each side that isn't written out in full; then each name the condition reads:

```nanyx fragment
def p = Point(x = 1, y = 2)
assert(scale(p, 2) == Point(x = 2, y = 4))
-- Crashes: main.nyx:2:1: assert(scale(p, 2) == Point(x = 2, y = 4))
--   expected: (x = 2, y = 4)
--   actual:   (x = 2, y = 5)
--   p = (x = 1, y = 2)
```

When both sides are strings, a caret under what came back marks the first character in which it differs from what was
expected:

```nanyx fragment
assert(clock(5s) == "0:05")
-- Crashes: main.nyx:1:1: assert(clock(5s) == "0:05")
--   expected: "0:05"
--   actual:   "00:05"
--               ^
```

`nanyx test --format json` gives the two sides of a failed `==` as its failure's `expected` and `actual`, which the VS
Code extension shows as a diff ([JSON](../standard-tools/command-line#json)). Each value is the one the condition used:
the side `scale(p, 2)` is computed once. A name bound inside the condition, a
lambda's parameter as in `xs \all { x -> x > 0 }`, isn't shown. `assert` takes no message: the values are its message.
Unlike `dbg`, a release build keeps every `assert`.

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

How a program talks to the terminal.

[`Console`](#console) is a context. Code that needs the terminal declares `[Console]` and calls its members,
which come from whichever `Console` instance its caller supplies. The members are primitives that
take text as it is: [`print`](#print), [`println`](#println), [`eprint`](#eprint) and [`eprintln`](#eprintln) are written on top of them,
so an instance supplies `write` and `writeError` and gets all four. The console host's prelude
brings them into every module of a program; a library depends on `nanyx.cli` and imports
`nanyx.cli/console`.

## `IoError`

```nanyx fragment
type IoError = #endOfInput
```

Why reading from standard input gave no line: the input has ended.

## `Console`

```nanyx fragment
context Console = (
  write: string -> ()
  writeError: string -> ()
  readLine: () -> #some(string) | #endOfInput
  readToEnd: () -> #some(string) | #endOfInput
  flush: () -> ()
)
```

The terminal: standard output, standard error and standard input. Code that needs it declares
`[Console]`, and its caller supplies an instance; the host supplies one to the program's entry point
(the console host's, `nanyx.cli.host`, reads and writes the standard streams). `print`, `println`, `eprint` and `eprintln` write through it.

- `write`: Writes `text` to standard output, as it is.
- `writeError`: Writes `text` to standard error, as it is.
- `readLine`: The next line of standard input, without its line break, or `#endOfInput` when the
  input has ended.
- `readToEnd`: Everything left on standard input (the empty string when nothing is).
- `flush`: Writes out anything the streams hold back. The console host holds nothing back, so there it
  does nothing.

## `print`

```nanyx fragment
def print: [Console, ToString(a)] a -> ()
```

Writes `value` to standard output as its `toString` writes it: a string as it is, `print(42)`
as `42`, `print([1, 2])` as `[1, 2]`. A value with no `ToString`, such as a function, is an error
at the call.

## `println`

```nanyx fragment
def println: [Console, ToString(a)] a -> ()
```

Writes `value` followed by a line break to standard output, as `print` writes it.

## `eprint`

```nanyx fragment
def eprint: [Console, ToString(a)] a -> ()
```

Writes `value` to standard error, as `print` writes it.

## `eprintln`

```nanyx fragment
def eprintln: [Console, ToString(a)] a -> ()
```

Writes `value` followed by a line break to standard error, as `print` writes it.

<!-- End of the generated reference. -->
