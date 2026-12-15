---
title: "String patterns"
description: "Reading values out of a string with a pattern that has holes, and the Scan context"
order: 13.5
---

A hole writes a value into a string (see [Strings](../tour/numbers-and-strings#strings)). A string with holes written as a
pattern does the opposite: it matches a string that its text and holes could have written, and binds what each hole
reads.

```nanyx
def describe = { (line: string) ->
  match line
    | "{name}: {age:d}" -> "{name} is {age + 1} next year"
    | "# {_}" -> "a comment"
    | _ -> "not a line I know"
}

println(describe("Ann: 32"))
println(describe("Bob: old"))
println(describe("# to do"))
-- Ann is 33 next year
-- not a line I know
-- a comment
```

A string pattern works wherever a pattern does: in an `is`, inside another pattern, or as an element of a list pattern.

```nanyx
if "port=8080" is "{key}={value:d}" then println("{key} is {value}")

match #some("3-4")
  | #some("{low:d}-{high:d}") -> println(high - low)
  | _ -> println("no range")

-- port is 8080
-- 1
```

# Holes

A hole is a name, or `_` to match without binding, with a [format spec](../stdlib/prelude-format) after a `:` if it has
one. Text outside the holes matches itself exactly, spaces included, and `\{` and `\}` are braces.

What a hole reads, and its type, depend on what is written in it:

- **A hole without a spec** reads a `string`: the text it runs over, as it is.
- **A hole with a spec** reads the type the spec's type letter gives: `d`, `b`, `o`, `x` and `X` an `int`; `e`, `f`,
  `g` and `%` a `float`; and any other spec a `string`. It reads the value through [`Scan`](#the-scan-context).
- **A hole with a type written,** `{(id: TodoId)}`, reads that type: through its `FromString` without a spec, and its
  `Scan` with one, `{(n: Int8):d}`.

A hole's type never depends on what its arm does with the name, so which strings an arm matches can't change when its
body does. A spec is checked against the hole's type as the program compiles, as an expression's hole's is
([NYX0307](../standard-tools/errors#nyx0307)).

When the text a hole runs over doesn't read as its type, the arm doesn't match, and the next is tried:

```nanyx
def route = { (segments: list(string)) ->
  match segments
    | ["todos"] -> "all the todos"
    | ["todos", "{id:d}"] -> "todo {id}"
    | ["reports", "{year:04d}-{month:02d}.csv"] -> "the report for {month}/{year}"
    | _ -> "nothing here"
}

println(route(["todos", "17"]))
println(route(["todos", "abc"]))
println(route(["reports", "2026-11.csv"]))
-- todo 17
-- nothing here
-- the report for 11/2026
```

A web handler routes this way on [`Request.segments`](../stdlib/request), its request's path split at each `/`,
as in the [HTTP server walkthrough](../walkthroughs/http-server).

A string pattern might not match, so a match that uses one needs a `_` arm
([NYX0203](../standard-tools/errors#nyx0203)), as one that uses a partial [custom pattern](custom-patterns) does.

# How a pattern matches

Each hole runs to the first place after it where the text that follows it is, and the last hole runs to the text that
ends the pattern. Then each hole reads the text it ran over. Nothing is tried again: when the first `": "` of
`"a: b: 3"` leaves `"b: 3"` for `{age:d}`, which doesn't read, the pattern doesn't match.

```nanyx
def parts = { (s: string) ->
  match s
    | "{key}: {value}" -> "{key} | {value}"
    | _ -> "no"
}

def file = { (s: string) ->
  match s
    | "{name}.csv" -> name
    | _ -> "not a csv"
}

println(parts("a: b: 3"))
println(file("data.tar.csv"))
-- a | b: 3
-- data.tar
```

So a pattern takes time in proportion to the string, and needs no regular expressions.

Two holes with nothing between them are an error ([NYX0328](../standard-tools/errors#nyx0328)), since nothing says where
the first ends, unless the first has a width in its spec. It then reads exactly that many characters:

```nanyx
match "202611"
  | "{year:04d}{month:02d}" -> println("{month}/{year}")
  | _ -> println("not a month")

-- 11/2026
```

# Reading only what a spec writes

A hole with a spec reads only text that its spec could write. `{n:05d}` writes `7` as `"00007"`, so it doesn't read
`"7"`; `{n:,d}` writes a thousand as `"1,000"`, so it doesn't read `"1000"`. What a spec doesn't say isn't checked:
`{n:f}` names no precision, so it reads `"5"`, `"5.5"` and `"5.000"` alike, and only `{n:.2f}` insists on `"5.00"`. That
way, two arms with different specs match different strings:

```nanyx
def kind = { (s: string) ->
  match s
    | "{n:05d}" -> "a padded number, {n}"
    | "{n:d}" -> "a number, {n}"
    | _ -> "not a number"
}

println(kind("00042"))
println(kind("42"))
-- a padded number, 42
-- a number, 42
```

Some specs lose something as they write: `.2f` rounds, and `.3` on a string cuts it to three characters. A hole with
one reads the value its spec writes as the text, which may not be the one that was written: `{x:.2f}` reads `"3.14"`
as `3.14`, though it was written from `3.14159`.

# `scan`

`scan` reads a string by a template written in the call, and gives back a record of its holes, named as they are, or
`#badScan` with a [`BadScan`](../stdlib/prelude-scan) that says where the text stops matching and what the template has
there:

```nanyx
match "Ann: 32" \scan("{name}: {age:d}")
  | #some(person) -> println("{person.name} is {person.age}")
  | #badScan(bad) -> println("at {bad.at}: {bad.expected}")

match scan("Bob: old", "{name}: {age:d}")
  | #some(person) -> println(person.name)
  | #badScan(bad) -> println("at {bad.at}: {bad.expected}")

-- Ann is 32
-- at 5: a value of `int` written by `d`
```

Here `scan` gives `#some((name: string, age: int)) | #badScan(BadScan)`. A hole that is `_` has no field, and a
template with no named holes gives `#some(())`. Its holes and their types are a string pattern's, and it reads the text
by the same rules, so `"{name}: {age:d}"` writes `(name = "Ann", age = 32)` as `"Ann: 32"`, and `scan` reads that back.

The template is written in the call, `scan(text, "...")` or `text \scan("...")`, so that its holes can be typed. A call
of `scan` with anything else is an ordinary call: `[1, 2, 3] \scan(0) { + }` is [`list.scan`](../stdlib/prelude-lists).
# The `Scan` context

[`Scan`](../stdlib/prelude-scan) is [`Format`](../stdlib/prelude-format) the other way. Its one member,
`tryScan(text, spec)`, gives the value `text` is by `spec`, or `#badScan` with a [`BadScan`](../stdlib/prelude-scan) that
says where the text stops matching and what could be there.

```nanyx
println(int.tryScan("0xff", "#x"))
println(float.tryScan("25%", ".0%"))
println(int.tryScan("7", "05d"))
-- #some(255)
-- #some(0.25)
-- #badScan((at = 0, expected = a value of `int` written by `05d`, text = 7))
```

The prelude has an instance for `int`, `float`, the [sized numbers](sized-numbers), `string`, `char` and `bool`. A type
of your own gets one by [attaching](attached-definitions) a `tryScan`, and a hole with a spec can then read it.

Many types that can be written can't be read: a record with a derived `toString`, say. So `Scan` is a context of its
own, not a second member of `Format`.
