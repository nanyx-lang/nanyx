---
title: "Testing"
description: "Writing tests with @test and assert, and running them with nanyx test"
order: 12.5
---

Testing is built into Nanyx, with nothing to install: `assert` checks a value, and
[`nanyx test`](../standard-tools/command-line#nanyx-test) runs every test of a package or a script. The editor lists
and runs them too ([Testing](../standard-tools/vs-code-extension#testing) in the VS Code extension).

# Writing a test

A test is a def marked `@test`: a block, which takes no arguments and gives back `()`, that checks what it is about with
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

# What a test can use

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

# Tests that read real files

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

# Tests that expect a crash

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

# Tests from a table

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

# Tests in doc comments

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
