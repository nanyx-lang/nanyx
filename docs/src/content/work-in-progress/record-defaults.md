---
title: "Defaults"
description: "Fields and parameters that a literal or a call may leave out, and the package manifest as an ordinary record"
order: 38
---

> **Status: decided; being built.** The manifest's `from` tags
> ([#3388](https://github.com/nanyx-lang/nanyx/issues/3388)), defaults on a type's fields
> ([#3387](https://github.com/nanyx-lang/nanyx/issues/3387), [Fields with defaults](../tour/records#fields-with-defaults)),
> optional fields ([#3513](https://github.com/nanyx-lang/nanyx/issues/3513),
> [Fields that may be absent](../tour/records#fields-that-may-be-absent)) and defaults on a def's parameters
> ([#3514](https://github.com/nanyx-lang/nanyx/issues/3514), [Defaults](../tour/functions#defaults)) are built, with
> [a Deep dive](../deep-dives/field-defaults). The rest is filed in stages:
>
> 1. Defaults on a type's fields, [#3387](https://github.com/nanyx-lang/nanyx/issues/3387): built.
> 2. Optional fields, `x?: T`, [#3513](https://github.com/nanyx-lang/nanyx/issues/3513): built.
> 3. Defaults and `?` on a def's parameters, [#3514](https://github.com/nanyx-lang/nanyx/issues/3514): built
>    ([Defaults](../tour/functions#defaults)).
> 4. The tools, [#3515](https://github.com/nanyx-lang/nanyx/issues/3515), and `nanyx bump`,
>    [#3516](https://github.com/nanyx-lang/nanyx/issues/3516), which is built ([Versions](../tour/packages#versions)). Built of
>    the tools: hover, `api.json` and the generated reference write defaults and `?` as written, a def used as a value
>    has its full type, a misspelt field's suggestion includes the defaulted ones, and the extension's opt-in inlay
>    hints show what a literal or a call fills in, and signature help shows a call's defaults and the named parameters
>    still to give, and completion offers a call's or a literal's named fields not given yet. The fill-in-fields actions are
>    still to come.
> 5. The manifest as a type-checked record, [#3389](https://github.com/nanyx-lang/nanyx/issues/3389), then a host's
>    and a linter's settings, [#2746](https://github.com/nanyx-lang/nanyx/issues/2746).
>
> Code in plain blocks is proposed syntax, which the compiler does not read.

# Why

Every field of a record is written where the record is made, and every argument of a call. A field that may have
nothing to say is a union, such as `#some(string) | #none`, and is still written, as `#none`
([Fields that may be absent](../tour/records#fields-that-may-be-absent)). A function with options takes each one at
every call.

A package manifest is described as a Nanyx record, but it isn't one: most of its fields may be left out, and
`sources` has a default. The compiler checks it by hand, in `Manifest.fs`, not with the type checker. Defaults close
that gap for the manifest, for any other configuration-like record, and for functions with options.

Optional fields have been in the language before and were removed. `name?: T` meant `T | #none`, which didn't fit
the `#some(T) | #none` the rest of the language uses ([#171](https://github.com/nanyx-lang/nanyx/issues/171)).
Optional parameters and default values for parameters were left out too
([#953](https://github.com/nanyx-lang/nanyx/issues/953)), until the call-site rules were settled. This page settles
them.

# One feature: a default belongs to a name

A function's parameters are a record, so a default on a parameter and a default on a field are one feature. A default
belongs to a name: to a type's name for its fields, and to a def's name for its parameters. It isn't part of a type,
so the structural type is unchanged, and two names for one structure may have different defaults.

```
type Options = (
  url: string
  timeout: Time = 30.s
  headers: Map(string, string) = Map.empty
)

def split: (string, on: string = " ") -> list(string) = { s, on -> ... }

def o = Options(url = "https://example.com")   -- timeout = 30.s, headers = Map.empty
"a b" \split                                   -- on = " "
split(s, on = ",")
```

A default needs a name to belong to, so it is written only where a name declares fields or parameters:

- **A `type` declaration's record fields.**
- **A `def`'s named parameters,** top-level or local, attached definitions such as `string.split` included. An
  `import ... as` keeps them, since it is the same def.
- **A context member's named parameters,** declared in the context. An instance can't change or add one, so a call
  fills in the same values whichever instance it reaches.

Anywhere else a default is an error at it: an anonymous record type, a function type, a lambda that isn't a def's
value. So far a `type` declared in a block can't have one either: its default would need a function declared in the
block, which the first stage doesn't do. A tag is structural, so its payload has no defaults of its own, but a payload whose expected type is a named
record type is filled in as any nested literal is.

**Only a named field or parameter has a default.** A positional argument is always passed, so the positional part of a
call is exactly the one its type lists, and an argument a call may leave out is written by name where it is given:
`round(x)`, `round(x, digits = 2)`. A default on a positional field is an error at it, so a tuple type has none.

## Where a default is filled in

- **A type's defaults are filled in at a literal whose expected type is the named type:** a call of its constructor,
  `Options(...)`; a literal in a def annotated with it, `def o: Options = (...)`; and a literal nested in either where
  the expected type reaches it: a field's value, a list's items, a tag's payload.
- **A def's defaults are filled in at a direct call of it,** by its name, `split(s)` or `s \split`. The def passed as
  a value, `xs \map(split)`, has its full type, `(string, on: string) -> list(string)`, with no defaults. So
  `def split2 = split` has none, unless it declares its own.
- **A record value that already exists is never filled in.** Given `def x = (url = "a")`, `def o: Options = x` is the
  missing-field error it is today. There is no subtyping between records with and without a field, and no conversion.
  A function value or generic code never meets a default.

## What a default may be

A default is any expression of its field's or parameter's type that needs no context: `30.s`, `Map.empty`,
`RetryPolicy.standard`.

- **It is evaluated each time it is filled in,** so two records or two calls never share one value.
- **Its names resolve where the default is written,** not where it is filled in, so a default may use a private def
  of its own module, even when a literal in another package fills it in.
- **It can't read the record's other fields or the def's other parameters.** That would bring in an order, cycles,
  and names for positional parameters, which a signature doesn't have.
- **A default that needs a context is an error at it,** so filling one in never performs an effect the caller didn't
  write.

## Optional fields and parameters: `?`

A field or parameter that may be absent is written `x?: T`, shorthand for `x: #some(T) | #none = #none`, and its
type is that union wherever it is read. Where it is filled in, the call or literal says which it gives: `x = v` gives
a `T`, which is wrapped in `#some`, and `x? = o` gives a `#some(T) | #none` as it is. Leaving it out gives `#none`.

```
type Package = (name: string, repository?: string)
def connect: (Url, timeout?: Time) -> Connection

Package(name = "a", repository = "acme/web")   -- #some("acme/web")
Package(name = "a", repository? = maybeRepo)   -- maybeRepo as it is
Package(name = "a")                            -- #none
connect(url, timeout = 5.s)
```

Which one is meant never depends on the value's type, so a `T` that is itself a union with `#none` or `#some` in it
is no problem. `?` belongs to the name, as a default does: it is written only where a default may be, and filled in
only where a default is.

## Where a def writes its defaults

A def writes its defaults and `?` in its signature when it has one, and otherwise in the lambda that is its value,
never in both:

```
def split: (string, on: string = " ") -> list(string) = { s, on -> ... }
def connect = { url, timeout?, retries = 3 -> ... }
```

A default or `?` in an unannotated lambda makes its parameter named. One in the lambda of an annotated def is an
error at it, with a fix that moves it into the signature.

## `with`, spread and patterns

- **Once built, a record has every field.** Reading a field and patterns are unchanged. A pattern never fills in a
  default: a field it leaves out is ignored with `...`, not matched against its default.
- **`with` is structural,** as it is today, since a record value's type is a structural alias, or an open record, and
  may not carry the name a default belongs to. `p with (repository = #some("acme/web"))` sets an optional field.
- **To update a value with `?` and defaults, spread it in the constructor,** which is a literal of the named type:
  `Package(...p, repository = "acme/web")`. A field the spread gives is never defaulted. `repository = "x"` in a
  `with`, where the field is an option, is an error that suggests either form.

## Versions

A default isn't part of a type, so adding a field or a parameter, with a default or `?` or not, changes the type, and
`nanyx bump` calls it major, as any other change to an exported type is
([Versions](../tour/packages#versions)). A literal or a direct call still compiles, but an exhaustive record pattern,
a record built without the type's name, a def used as a value and a context's instances need not. The API in
`api.json` records each default and each `?` too:

- **Major:** a field or parameter added or removed, a default removed, `x?: T` made `x: T` or the other way round, or
  `x: #some(T) | #none = #none` made `x?: T`, since `x = #some(v)` then gives a `#some(T)` where a `T` is wanted.
- **Minor:** a default added to a field or parameter that had none.
- **Patch:** a default's value changed. That is behaviour, not API, but the reference shows the new value.

## Tools

- **Hover and the reference** show a def or type as written, its defaults and `?` in it:
  `split: (string, on: string = " ") -> list(string)`, `repository?: string`. A default is its source text,
  formatted, not a value. Hover cuts a long one to `= …`; the reference shows it whole.
- **A def used as a value,** `xs \map(split)`, shows the type it has there, with no defaults.
- **Signature help** shows each named parameter's default, and lists the named parameters still to give, required
  ones first.
- **Completion** in a call or a literal of a named type offers the missing named fields: required ones first, then
  defaulted ones with their defaults, then optional ones, as both `x =` and `x? =`.
- **Code actions:** "fill in fields" adds the required fields, and a second one writes out every default too.
- **Errors:** a missing-field error lists only the required fields, and a misspelt field's suggestion includes the
  defaulted ones.
- **Inlay hints** at a call or literal that leaves defaults out, `connect(url) ‹timeout = 30.s›`, are a setting of the
  extension, off by default. Hover on the call shows what it fills in either way.

## How other languages compare

- **TypeScript's `x?: T`** makes the field absent at runtime, and a record without it a subtype of one with it.
  Nanyx's records are closed and their layout fixed, so that would change both. Nanyx's `x?: T` is always present, as
  `#some(T) | #none`.
- **OCaml** marks how an optional argument is given at the call, `~x:v` or `?x:o`, as Nanyx's `x = v` and `x? = o` do.
- **Kotlin, C# and Swift** let trailing positional parameters have defaults too. Nanyx doesn't, so a call always names
  what it gives beyond the positional arguments.
- **F# and Elm** have no optional fields. They copy a value of defaults and change some fields,
  `{ defaults with port = 9000 }`, which Nanyx writes `defaults with (port = 9000)` or `(...defaults, port = 9000)`.
  That still works; defaults save naming the defaults value at every literal.

# The manifest

The manifest gets there in two steps.

**First, every entry of a list has one shape**, which is built
([#3388](https://github.com/nanyx-lang/nanyx/issues/3388)): where a package is found is a tag in one field, `from`,
`#path(...)`, `#version(...)` or `#github(repo = ..., commit = ...)`, and a file from GitHub is listed in `modules`
([Package dependencies](../tour/packages#package-dependencies)). Before, entries were told apart by which fields they
had, which no record type can say.

**Then the manifest is a literal of record types declared in Nanyx**
([#3389](https://github.com/nanyx-lang/nanyx/issues/3389)), checked by the ordinary type checker. A misspelt or a
missing field is then a type error like any other. What a type can't say stays a check after type checking: a package
name's form, a semantic version, a commit SHA, a dependency listed twice, and a shipped package at the compiler's
version. A manifest is still data only, read without running anything.

- **The types are a standard library module, `nanyx/manifest`,** exporting `Package` and the types of its entries,
  with doc comments, so the Packages reference is generated from them. A shipped package can't hold them: a manifest
  names its dependencies, so it is read before any package is resolved. An optional field is `?`, so a manifest
  writes `repository = "acme/web"`.
- **Their defaults are constant data,** which a test checks, so reading a manifest runs nothing. `sources` is
  `sources?: list(string)`, and what `#none` means, `[]` for a package with tests and `["**/*.nyx"]` otherwise, stays
  a check after type checking.
- **The manifest's own diagnostics go.** `UnknownManifestField`, `MissingManifestField` and `InvalidManifestValue`
  become the type checker's errors, and only the checks a type can't make keep codes of their own.

## Settings

Each host and each linter exports a `Settings` record type, with defaults and `?`, and a manifest entry's `settings`
is a literal of it, checked once the package is resolved
([#2746](https://github.com/nanyx-lang/nanyx/issues/2746)):

```
-- in nanyx.http.host
/// How the HTTP host serves requests.
export type Settings = (port: int = 3000, timeout: Time = 30.s, tlsCert?: string)

-- in nanyx.lint
export type Settings = (unusedBindings: Severity = #warning, shadowedPrelude: Severity = #warning)

-- an application's manifest
hosts = [(package = "nanyx.http.host", settings = (port = 8080))]
```

This replaces a host declaring its settings as values in its own manifest, `settings = (port = 3000)`, and the
compiler's own check of a linter's `rules`. A misspelt setting or rule is an ordinary type error, and each package's
settings get a reference from their doc comments. A linter's rules are fields, so adding one is a major change.

# Set aside

None of these is planned. Each could be added later without breaking what is decided here.

- **Defaults in a function's type.** Two functions that differ only in a default would need different types, or a
  conversion where one is passed as the other.
- **Defaults on trailing positional parameters,** if real code shows naming them is too wordy.
- **A default that reads other fields or parameters.**
- **A marker on a type, like Rust's `#[non_exhaustive]`,** that forbids exhaustive patterns and literals without the
  type's name outside its package, so adding a defaulted field to it could be minor.
