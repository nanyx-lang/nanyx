---
title: "Format patterns"
description: "Reading a string back through a format: string patterns with typed holes, scan, and the Scan context"
order: 39
---

> **Status: decided, being built.** The [decisions](#decisions) are at the end, with what is still open. It is built in
> stages: string patterns and `Scan` (built in [#3494](https://github.com/nanyx-lang/nanyx/issues/3494)), `Scan` for
> `Instant` and unit quantities ([#3499](https://github.com/nanyx-lang/nanyx/issues/3499)), `scan` ([#3495](https://github.com/nanyx-lang/nanyx/issues/3495)), `Request.segments`
> ([#3496](https://github.com/nanyx-lang/nanyx/issues/3496)), and the todo API routed through them
> ([#3501](https://github.com/nanyx-lang/nanyx/issues/3501)). Code in plain
> blocks is proposed syntax, which the compiler does not read.

# Why

A hole writes a value into a string, by its `ToString` or, after a `:`, by a format spec that the value's
[`Format`](../stdlib/prelude-format) reads (see [Strings](../getting-started/basics#strings)). Nothing runs that the
other way. `FromString` reads a whole string as one value, but no spec, and nothing reads several values out of one
string. Today that takes `split` and a match on the pieces, a [custom pattern](../advanced/custom-patterns) written by
hand, such as `#SplitOn`, or a regular expression from [`nanyx.regex`](../cookbook/regular-expressions), whose groups
come back as strings that are then read one by one.

The format a program writes a line in already says everything needed to read it back: where each value is, what type
it is, and how it was written. This page proposes letting the same template do both.

# String patterns

Built: see [String patterns](../advanced/string-patterns) for the language and its [Deep
dive](../deep-dives/string-patterns) for how it is built. A string pattern, `"{name}: {age:d}"`, matches a string its
text and holes could have written; a hole is a `string`, the type its spec gives, or a type written for it; and a hole
with a spec reads through `Scan`, which has an instance for each number type, `string`, `char` and `bool`. `Scan` for an
`Instant` and for a unit quantity is still to build
([#3499](https://github.com/nanyx-lang/nanyx/issues/3499)).
# `scan`

`scan` reads a string by a template and gives back a record of the holes, named as they are:

```
match "Ann: 32" \scan("{name}: {age:d}")
  | #some(person) -> println("{person.name} is {person.age}")
  | #badScan(bad) -> println("at {bad.at}: {bad.expected}")
```

Here `scan` gives `#some((name: string, age: int)) | #badScan(BadScan)`, the same failure tag as `Scan`'s `tryScan`. Its template must be a string literal, as a
hole's spec must, so that the compiler can work out the record's type and check each spec. `BadScan` says where the
text stops matching and what the template has there, as `BadFormat` does for a spec. Where a hole's text doesn't read,
`expected` names the hole's type. `BadScan` is a plain type, not one that carries a `FromString` failure.

So `"{name}: {age:d}"` writes `(name = "Ann", age = 32)` as `"Ann: 32"`, and `scan` reads `"Ann: 32"` back as
`(name = "Ann", age = 32)`.

# Which formats can be read back

Two things can be asked of a template `F`: whether it can be read at all, and whether reading gives back what was
written, `scan(format(F, v), F) == #some(v)`. That law is the one a prism keeps
(`preview p (review p a) == Just a`).

**A template that can't be read is an error as the program compiles.** Each hole needs a type that has `FromString`, or
`Scan` if it has a spec, and no two holes may be next to each other without a width: both are built. Still to build
([#3499](https://github.com/nanyx-lang/nanyx/issues/3499)): a strftime spec must give an `Instant` a day: a year, a month and a day of the month, or a year and `%j`. `%I` without `%p` doesn't say which half
of the day, so it is an error too.

**A template that can be read may still lose something.** Some specs throw information away as they write:

| Spec | What it loses |
| --- | --- |
| `.2f`, `.3e`, `.1%` | digits past the precision, by rounding |
| `.3` on a string | characters past the precision |
| `z` | the sign of a negative zero |
| `<8`, `>8`, `^8` on a string | spaces at the string's own ends, which read as padding |
| `%y` | the century |
| `%A`, `%a` | nothing, but the day of the week must agree with the date |

These still read, but only the other way round holds: `format(scan(s, F), F)` is `s`. `d`, `b`, `o`, `x`, `#x`,
grouping, a sign, zero padding, padding a number, `e` and `g` at full precision, and a unit quantity with a named unit
lose nothing. Since the compiler reports no warnings, this isn't one: a default-linter rule could say so later, if it
turns out to matter.

The law can also fail because of the values, not the template: a `name` with `": "` in it, written by
`"{name}: {age:d}"`, doesn't read back. The compiler can't see that coming, so the docs state it as the law's
condition.

# Routing

The use that matters most is a web handler choosing a route. Today the
[todo API](https://github.com/nanyx-lang/nanyx/tree/main/examples/todo.api) splits `Request.path` on `/` and matches
the list, `#get, ["", "todos", id]`, then reads `id` with `int.fromString` in a helper, `todoAt`, that fails with a
404 when it isn't a number.

## Not the raw path

Matching a template against `Request.path` itself looks like the natural thing to do, `"/todos/{id}"`, but it goes wrong
in three ways:

- **A hole crosses segments.** The last hole runs to the end of the string, so `"/todos/{id}"` matches
  `/todos/1/comments` with `id` as `"1/comments"`.
- **Percent-encoding.** `Request.path` is the path as the URL writes it. A segment that holds a `/` is written `%2F`,
  so the path has to be split before it is decoded, not after. A template over the raw string reads `%20` into its
  holes too.
- **The route depends on the rule for strings.** The delimiter rule is right for `"{key}={value}"`. For paths, every
  hole should stop at a `/` whatever follows it, and no rule for strings says that.

## Segments, then templates

So a route matches the path's segments, already split and decoded, and a string pattern reads each one:

```
match Request.segments(request)
  | ["todos"] ->
    match request.method
      | #get -> #some(answer(200, allTodos()))
      | #post -> create(request.body)
      | _ -> #some(notAllowed("GET, POST"))
  | ["todos", "{id:d}"] ->
    match request.method
      | #get -> todoAt(id) \mapSome { t -> answer(200, t) }
      | #patch -> change(id, request.body)
      | #delete -> remove(id)
      | _ -> #some(notAllowed("GET, PATCH, DELETE"))
  | ["files", ...rest] -> serve(rest)
  | _ -> #problem(404, "There is nothing at {Request.path(request)}")
```

This needs nothing beyond string patterns and the list patterns there are now:

- `Request.segments` is new in `nanyx.http`. It is the path split at `/`, without the empty segment before the first
  `/`, each segment percent-decoded after splitting.
- **A hole can't cross a segment,** because each string pattern reads one element of the list. `...rest` takes what is
  left, as Flask's `<path:rest>` and ASP.NET's `{*rest}` do.
- **A typed hole is a condition.** `"{id:d}"` matches only a number, so `/todos/abc` falls through to the 404, and
  `todoAt` no longer reads `id` itself.
- **Path first, method second.** Matching the method inside the path's arm sends a path whose hole doesn't read to the
  404, and a path that matched but whose method doesn't to the arm's 405. Matching both at once, `_, ["todos", _]`,
  would answer `/todos/abc` with a 405, since `_` matches what `"{id:d}"` doesn't.
- **A segment can be a template of its own:** `["reports", "{year:04d}-{month:02d}.csv"]`.

Elm's `Url.Parser`, `s "todos" </> int`, works the same way: it parses typed segments and tries the next route when
one doesn't read.

## A path as one string, later

`"/todos/{id:d}"` reads better than `["todos", "{id:d}"]`. It could be sugar: a string pattern matched against a
`list(string)` is split at its `/`s into a list pattern, and `{...rest}` is `...rest`. It would be defined entirely by
that translation, but it builds `/` into the language for every list of strings, so it waits until the list form has
been used for a while (see [still open](#still-open)).

## Links from routes

The todo API writes the `location` of a new todo as `"/todos/{t.id}"`, separately from the route that reads it, so the
two can drift apart. A template that is a custom pattern's body ([below](#how-it-fits-with-the-rest)) could be used both
ways, so the route and the link come from one declaration, as Servant's safe links, Yesod's type-safe URLs and Rails'
path helpers do. This is the strongest reason for bidirectional templates.

# How it fits with the rest

**Custom patterns.** A string pattern is the built-in case of what `#SplitOn` does by hand, and is built as a custom
pattern the compiler declares for it. A custom pattern could
later take a template as its body,

```
pattern string -> #Person(name: string, age: int) | _ = "{name}: {age:d}"
```

and since the compiler would write that pattern, it could write its inverse too, so `#Person(name = "Ann", age = 32)`
as a value would be `"Ann: 32"`. That is GHC's bidirectional pattern synonyms, or Scala's `apply` and `unapply`. It
isn't part of the first version: it waits on its own questions (see [still open](#still-open)), though it is what would
make links come from routes.

**Regular expressions.** A regular expression says which characters match and gives strings; a template says which
values are where, and gives them typed. The two combine with `&`, `"{n:d}" & #Matches('^\d{3}$')`. Because a template
is matched by its literal text, it doesn't need `nanyx.regex`, which is a package, not part of the prelude. If a hole
ever needs a character class, a template could be compiled as Python's `parse` compiles one, with a regular expression
for each type's text. Nothing here rules that out.

# Prior art

- **C's `scanf` and Go's `fmt.Sscanf`** let each type read as much as it can, and skip spaces: `%s` stops at a space.
  Those are the surprises this design avoids.
- **F#'s `sscanf`** types its results from a literal format as the program compiles, as holes here are typed from
  their specs.
- **Rust's `scan_fmt`** splits a string at the format's literal text and reads each piece, which is the rule here.
- **Python's `parse`** is `format()` run backwards with the same spec language, and gives named fields back by name.
  Nanyx's specs are Python's, so it is the closest model.
- **Haskell's invertible syntax** (Rendel and Ostermann's partial isomorphisms) **and prisms** give one description
  that parses and prints, and the law above.
- **GHC's bidirectional pattern synonyms and Scala's extractors** are the model for a pattern that is also a
  constructor.

# Decisions

1. **A hole without a spec is a `string`.** Another type is written as an annotation, `"{(id: TodoId)}"`, and read
   through `FromString`. It is never inferred from how the name is used.
2. **Reading is strict.** A hole reads only what its spec writes. A lenient mode is still open.
3. **The context is `Scan`.**
4. **Templates as custom pattern bodies are left for later.** The first version is string patterns, `Scan`, `scan`,
   `Request.segments` and the todo API routed through segment patterns, with no links built from routes.
5. **A path stays a list of segments.** Whether `"/todos/{id:d}"` should be sugar for `["todos", "{id:d}"]` is still
   open.
6. **`scan` and `tryScan` both fail with `#badScan(BadScan)`.**
7. **A hole that doesn't read fails the arm.** `FromString`'s own failure is dropped, `BadScan`'s `expected` names
   the hole's type, and `BadScan` is a plain type.

## Still open

- **Lenient reading.** Whether `"1234"` should read for `{n:,}`, or `"7"` for `{n:05d}`, for text a person typed, and
  if so, whether by a spec flag or a second function beside `scan`.
- **A path as one string** (see [A path as one string, later](#a-path-as-one-string-later)).
- **Templates as pattern bodies** ([How it fits with the rest](#how-it-fits-with-the-rest),
  [#3500](https://github.com/nanyx-lang/nanyx/issues/3500)), whose own questions follow,
  each with its options and the one recommended so far.
  - **How the pattern is declared.** (a) The signature names the tag and its fields, and the body is the template:
    `pattern string -> #Person(name: string, age: int) | _ = "{name}: {age:d}"`, each hole naming a field and taking
    its type, so no hole needs an annotation. (b) The signature is inferred from the template, `pattern #Person =
    "{name}: {age:d}"`. (c) Either. Recommended: (a), since every pattern spells out its signature today.
  - **How a value is built.** (a) The tag as an expression, `#Person(name = "Ann", age = 32)` is `"Ann: 32"`, its
    arguments as a tag's payload's; a capitalised tag as a value is an error today, so nothing changes meaning. (b) A
    generated function, `Person.format(...)`. (c) `format(#Person(...))`. Recommended: (a), GHC's and Scala's model.
  - **What a body may be.** (a) A string template only, so no pattern covers a whole route and links don't come from
    routes. (b) Any pattern that runs backwards: literals, string templates, lists, tuples, tags and names bound to
    fields, with `...rest` for a field of list type, so that `pattern list(string) -> #TodoAt(id: int) | _ =
    ["todos", "{id:d}"]` matches a route and `#TodoAt(id = 3)` is `["todos", "3"]`, which `nanyx.http` writes as
    `/todos/3`. Recommended: (b), the only one that gives links from routes.
  - **Whether building can fail.** (a) It gives a plain value, and the docs state the law with its condition. (b) It
    checks that the result reads back and gives `#some(v) | #badScan(BadScan)`. Recommended: (a); a fallible
    constructor would make every link a match.
  - **Arguments.** (a) None in the first version: a template-bodied pattern with arguments is an error. (b) Allowed,
    with a hole marked as an argument, `{^key}`. Recommended: (a).
  - **Tags.** (a) Exactly one tag and `_`, so the pattern is always partial. (b) Several tags, each with its own
    template. Recommended: (a).
