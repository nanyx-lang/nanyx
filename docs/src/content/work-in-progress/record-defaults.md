---
title: "Record defaults"
description: "Fields of a named record type that a literal may leave out, and the package manifest as an ordinary record"
order: 38
---

> **Status: decided, not built.** Record defaults are
> [#3387](https://github.com/nanyx-lang/nanyx/issues/3387). The manifest's `from` tags are
> [#3388](https://github.com/nanyx-lang/nanyx/issues/3388), and checking a manifest with the type checker is
> [#3389](https://github.com/nanyx-lang/nanyx/issues/3389). Defaults on a function's parameters are an
> [open question](#open-questions). Code in plain blocks is proposed syntax, which the compiler does not read.

# Why

Every field of a record is written where the record is made. A field that may have nothing to say is a union, such as
`#some(string) | #none`, and is still written, as `#none`
([Fields that may be absent](../tour/records#fields-that-may-be-absent)).

A package manifest is described as a Nanyx record, but it isn't one: most of its fields may be left out, and
`sources` has a default. The compiler checks it by hand, in `Manifest.fs`, not with the type checker. Record defaults
close that gap for the manifest and for any other configuration-like record.

Optional fields have been in the language before and were removed. `name?: T` meant `T | #none`, which didn't fit
the `#some(T) | #none` the rest of the language uses
([#171](https://github.com/nanyx-lang/nanyx/issues/171)). Optional parameters and default values for parameters
were also left out ([#953](https://github.com/nanyx-lang/nanyx/issues/953)).

# Defaults on a named record type

A field of a record type that a `type` declares may have a default, a constant:

```
type Package = (
  name: string
  version: string
  sources: list(string) = ["**/*.nyx"]
  repository: #some(string) | #none = #none
  hostLibrary: bool = false
)

def p = Package(name = "acme.web", version = "1.2.0")
-- p.sources is ["**/*.nyx"], p.repository is #none
```

- **A default belongs to the type's name.** The structural type is unchanged: `Package` is the record of all five
  fields, and a record of that type has all five. Two names for the same structure may have different defaults, since
  a default isn't part of a type.
- **A default is filled in at a literal whose expected type is the named type.** That is a call of the type's
  constructor, `Package(...)`; a literal in a def annotated with it, `def p: Package = (...)`; and a literal nested in
  either where the expected type reaches it: a field's value, a list's items, a tag's payload.
- **A record value that already exists is never filled in.** Given `def x = (name = "a", version = "1")`,
  `def p: Package = x` is the missing-field error it is today. There is no subtyping between records with and without
  a field, and no conversion. A function value or generic code never meets a default.
- **Once built, a record has every field.** Reading a field, patterns, `with` and spread are unchanged.
- **A default is constant data:** a literal, a tag, or a list, tuple or record of them, as a manifest holds. It has
  no names, calls or operators, so it is a constant the compiler writes in, and there is no question of when it runs.
- **There is no `?`.** A field that may be absent says so with its type and its default:
  `repository: #some(string) | #none = #none`.

How other languages compare:

- **TypeScript's `x?: T`** makes the field absent at runtime, and a record without it a subtype of one with it.
  Nanyx's records are closed and their layout fixed, so that would change both.
- **F# and Elm** have no optional fields. They copy a value of defaults and change some fields,
  `{ defaults with port = 9000 }`, which Nanyx writes `defaults with port = 9000` or `(...defaults, port = 9000)`.
  That still works; record defaults save naming the defaults value at every literal.

# The manifest

The manifest gets there in two steps.

**First, every entry of a list has one shape**
([#3388](https://github.com/nanyx-lang/nanyx/issues/3388)). Today a dependency is one of several records told apart
by which fields it has: `(package, path)`, `(package, version)`, `(package, github, rev)` or `(module, github, rev)`.
No record type can say that. Where a package is found becomes a tag in one field, `from`:

```
package = (name = "acme.app", version = "0.1.0")
dependencies = [
  (package = "acme.core", from = #path("../core"))
  (package = "acme.web", from = #version("1.2"))
  (package = "acme.http", from = #github(repo = "acme/http", commit = "<SHA>"))
]
modules = [(name = "retry", from = #github(repo = "acme/snippets/retry.nyx", commit = "<SHA>"))]
host = (package = "acme.server", from = #path("../server"))
```

- A file from GitHub that the package takes as one of its modules moves to a `modules` list of its own, so a
  dependency always names a `package`.
- `rev` goes, and `commit` is the only pin. A `commit` that names a tag or a branch is the not-pinned error, whose fix
  writes in the commit it names now.
- A package the compiler ships is still `#version` at the compiler's version. A linter or a host with no `from` is
  one the compiler ships.
- Which fields may be left out doesn't change in this step.

**Then the manifest is checked against record types declared in Nanyx**
([#3389](https://github.com/nanyx-lang/nanyx/issues/3389)), with their defaults, by the ordinary type checker. A
misspelt or a missing field is then a type error like any other. What a type can't say stays a check after type
checking: a package name's form, a semantic version, a commit SHA, a dependency listed twice, and a shipped package at
the compiler's version. A manifest is still data only, read without running anything.

# Open questions

- **Defaults on a function's parameters.** A function's parameters are a record, so record defaults raise the
  question for parameters too. The likely shape is defaults that belong to a `def`, as defaults belong to a type's
  name: a direct call of the def, `s \split` or `split(s)`, fills in `on = " "`, but the def passed as a value,
  `xs \map(split)`, has its full type, `(string, on: string) -> list(string)`, with no defaults. Only named parameters
  would have them, so a call's positional arguments are still exactly the ones the type lists. Putting defaults in a
  function's type was set aside: two functions that differ only in a default would need different types, or a
  conversion where one is passed as the other. Undecided.
- **A host's and a linter's `settings`.** A linter's `rules` record has keys that come from the linter, and one type
  of value, a severity, so it is a map more than a record. A host's settings have values of several types. Whether
  each package exports the type of its settings is [#2746](https://github.com/nanyx-lang/nanyx/issues/2746).
- **Where the manifest's types live,** in a shipped package or in the compiler, and whether its diagnostics keep their
  own codes or become the type checker's ([#3389](https://github.com/nanyx-lang/nanyx/issues/3389)).
- **Shorthand.** Whether `x?: T` comes back as shorthand for `x: #some(T) | #none = #none`, once defaults show how
  often that pattern is written.
