---
title: "Format patterns"
description: "What is still open about reading a string back through a format: Scan for instants and units, lenient reading, paths as one string, and templates as pattern bodies"
order: 39
---

> **Status: the first version is built; what is left is below.** String patterns and `Scan`
> ([#3494](https://github.com/nanyx-lang/nanyx/issues/3494)), `scan`
> ([#3495](https://github.com/nanyx-lang/nanyx/issues/3495)), `Request.segments`
> ([#3496](https://github.com/nanyx-lang/nanyx/issues/3496)) and the todo API routed on them
> ([#3501](https://github.com/nanyx-lang/nanyx/issues/3501)) are described in [String
> patterns](../language-guide/string-patterns) and its [Deep dive](../deep-dives/string-patterns). Code in plain blocks is
> proposed syntax, which the compiler does not read.

# Why

A hole writes a value into a string by its `ToString`, or by a format spec that its [`Format`](../stdlib/prelude-format)
reads. A [string pattern](../language-guide/string-patterns), `"{name}: {age:d}"`, and `scan` read one back through the same
template, the holes with a spec through [`Scan`](../stdlib/prelude-scan). What follows is what that doesn't do yet.

# `Scan` for instants and unit quantities

[#3499](https://github.com/nanyx-lang/nanyx/issues/3499). `Scan` has an instance for each number type, `string`,
`char` and `bool`, but not yet for an `Instant` or a unit quantity, so `"{(at: Instant):%Y-%m-%d}"` doesn't compile.
When it does, a strftime spec in a template must give an `Instant` a day: a year, a month and a day of the month, or a
year and `%j`. `%I` without `%p` doesn't say which half of the day, so it is an error too.

# Specs that lose something

A template `F` that can be read may still not give back what was written, `scan(format(F, v), F) == #some(v)`, the
law a prism keeps (`preview p (review p a) == Just a`). Some specs throw information away as they write:

| Spec | What it loses |
| --- | --- |
| `.2f`, `.3e`, `.1%` | digits past the precision, by rounding |
| `.3` on a string | characters past the precision |
| `z` | the sign of a negative zero |
| `<8`, `>8`, `^8` on a string | spaces at the string's own ends, which read as padding |
| `%y` | the century |
| `%A`, `%a` | nothing, but the day of the week must agree with the date |

These still read, and only the other way round holds: `format(scan(s, F), F)` is `s`. A spec that names no precision is
the reverse case: `f`, `e` and `%` then write as many digits as the value needs and read any number, so `scan(format(F,
v), F)` holds but `"5.000"` read by `{n:f}` is written back as `"5"`. The compiler reports no
warnings, so this isn't one; a default-linter rule could say so later, if it turns out to matter. The law can fail
because of the values too: a `name` with `": "` in it, written by `"{name}: {age:d}"`, doesn't read back.

# Lenient reading

A hole reads only what its spec writes: `"1234"` doesn't read by `{n:,d}`, nor `"7"` by `{n:05d}`. Text a person typed
may want more. Should there be a way to accept it, and if so, is it a spec flag or a second function beside `scan`?

# A path as one string

A route matches `Request.segments`, the path split and decoded, with a list of string patterns:
`["todos", "{id:d}"]`. `"/todos/{id:d}"` would read better. It could be sugar: a string pattern matched against a
`list(string)` is split at its `/`s into a list pattern, and `{...rest}` is `...rest`. It would be defined entirely by
that translation, but it builds `/` into the language for every list of strings, so it waits until the list form has
been used for a while.

# Templates as pattern bodies, and links from routes

[#3500](https://github.com/nanyx-lang/nanyx/issues/3500). The todo API writes the `location` of a new todo as
`"/todos/{t.id}"`, apart from the route that reads it, so the two can drift apart. A custom pattern that took a
template as its body could be used both ways, so the route and the link would come from one declaration, as Servant's
safe links, Yesod's type-safe URLs and Rails' path helpers do:

```
pattern string -> #Person(name: string, age: int) | _ = "{name}: {age:d}"
```

and `#Person(name = "Ann", age = 32)` as a value would be `"Ann: 32"`: GHC's bidirectional pattern synonyms, or Scala's
`apply` and `unapply`. It was left out of the first version until its own questions are settled. Each has its options,
with the one recommended so far:

- **How the pattern is declared.** (a) The signature names the tag and its fields, and the body is the template, each
  hole naming a field and taking its type, so no hole needs an annotation. (b) The signature is inferred from the
  template, `pattern #Person = "{name}: {age:d}"`. (c) Either. Recommended: (a), since every pattern spells out its
  signature today.
- **How a value is built.** (a) The tag as an expression, `#Person(name = "Ann", age = 32)`, its arguments as a tag's
  payload's; a capitalised tag as a value is an error today, so nothing changes meaning. (b) A generated function,
  `Person.format(...)`. (c) `format(#Person(...))`. Recommended: (a), GHC's and Scala's model.
- **What a body may be.** (a) A string template only, so no pattern covers a whole route and links don't come from
  routes. (b) Any pattern that runs backwards: literals, string templates, lists, tuples, tags and names bound to
  fields, with `...rest` for a field of list type, so that `pattern list(string) -> #TodoAt(id: int) | _ =
  ["todos", "{id:d}"]` matches a route and `#TodoAt(id = 3)` is `["todos", "3"]`, which `nanyx.http` writes as
  `/todos/3`. Recommended: (b), the only one that gives links from routes.
- **Whether building can fail.** (a) It gives a plain value, and the docs state the law with its condition. (b) It
  checks that the result reads back and gives `#some(v) | #badScan(BadScan)`. Recommended: (a); a fallible constructor
  would make every link a match.
- **Arguments.** (a) None in the first version: a template-bodied pattern with arguments is an error. (b) Allowed,
  with a hole marked as an argument, `{^key}`. Recommended: (a).
- **Tags.** (a) Exactly one tag and `_`, so the pattern is always partial. (b) Several tags, each with its own
  template. Recommended: (a).

# Regular expressions

A regular expression says which characters match and gives strings; a template says which values are where, and gives
them typed. The two combine with `&`, `"{n:d}" & #Matches('^\d{3}$')`. Because a template is matched by its text, it
doesn't need `nanyx.regex`, which is a package, not part of the prelude. If a hole ever needs a character class, a
template could be compiled as Python's `parse` compiles one, with a regular expression for each type's text.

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
- **Elm's `Url.Parser`**, `s "todos" </> int`, parses typed segments and tries the next route when one doesn't read,
  as routing on `Request.segments` does.

# Decisions

1. **A hole without a spec is a `string`.** Another type is written as an annotation, `"{(id: TodoId)}"`, and read
   through `FromString`. It is never inferred from how the name is used.
2. **Reading is strict where the spec says something.** A hole reads only what its spec writes, and only what the spec
   writes out is checked: `f`, `e` and `%` with no precision write as many digits as a value needs, so they read any
   number of digits after the point (decided 2026-12-02, when Python's default of six places was dropped). A lenient
   mode for what a spec does say is [still open](#lenient-reading).
3. **The context is `Scan`.**
4. **Templates as custom pattern bodies are left for later** ([above](#templates-as-pattern-bodies-and-links-from-routes)).
5. **A path stays a list of segments.** Whether a path should be one string is [still open](#a-path-as-one-string).
6. **`scan` and `tryScan` both fail with `#badScan(BadScan)`.**
7. **A hole that doesn't read fails the arm.** `FromString`'s own failure is dropped, `BadScan`'s `expected` names
   the hole's type, and `BadScan` is a plain type.
