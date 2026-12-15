---
title: "String patterns"
description: "How a string pattern with holes and scan are parsed, rewritten, and read through Scan"
order: 12.5
---

[String patterns](../language-guide/string-patterns) describes the language, and [Format
patterns](../work-in-progress/format-patterns) in Work in progress what is still open. This page says how the compiler
builds them: the parser reads a string with holes in a pattern as a pattern of its own, a pass before type checking
declares a [custom pattern](../language-guide/custom-patterns) for each one, and prelude functions split the string and read
each hole's text. `scan` reads its template the same way, and is rewritten as code that splits and reads it too.

# Parsing

The lexer reads a string with holes the same way in a pattern as in an expression: `StringStart`, then for each hole
its tokens, a `FormatSpec` if a `:` outside the hole's brackets starts one, and `StringMiddle` or `StringEnd`. In a
pattern, `literalOrRangePattern` in `DescentPatterns.fs` reads a `StringStart` with `stringTemplatePattern`, where an
expression's string is read by `doubleQuoted`.

A hole in a pattern holds a name, `_`, or `(name: type)`, read by `templateBinder`; anything else doesn't read. A `:`
inside the brackets is the lexer's ordinary colon, not a spec, since the hole's brackets are open there. The pattern is
a `StringTemplatePattern` of `TemplatePart`s: `TemplateText`, decoded through `StringEscapes.decode` as an expression's
text is, and `TemplateHole`, with the pattern that binds what the hole reads, the type written for it, and its spec with
the spec's span. `Pattern.within` and `Pattern.boundNames` see the holes' binders, so the editor's features find the
names a string pattern binds.

The formatter writes a string pattern back as it was written: its text through `WrittenStringText`, which keeps the
escapes the source has, each hole's binder and type, and its spec byte for byte (`PatternPrinter.template`).

# A custom pattern for each

`StringPatterns.rewrite` runs in `Library.fs` after the workflows are desugared, and before `BuiltinTypeNames.replace`
names the types the module writes, so that a type written in a hole is named as any other. It rewrites every string
pattern in a match's or an `except`'s arms, at the top of an arm or nested anywhere inside one, and an `is` test is a
match by then (see `IsSyntax`).

Each distinct string pattern a module writes becomes a top-level def that the module doesn't export, the function of a
partial custom pattern with one tag, named as `PatternSyntax.defName` names any pattern's. The tag is
`StringPatternSyntax.tag`, `Template__0` for the first, which no program writes. Two string patterns that differ only
in the names their holes bind share a pattern. For `"{name}: {age:d}"`, the def is the function of

```nanyx fragment
pattern string -> #Template__0(string, int) | _ = { __text ->
  match __scanSplit(__text, ["", ": ", ""], [-1, -1])
    | #some([__hole0, __hole1]) ->
      match __scanHole(__text, __hole1, "d")
        | #some(__value1) -> #Template__0(__hole0.text, __value1)
        | #badScan(__bad) -> _
    | #badScan(__bad) -> _
    | _ -> crash("A template split into a count of holes it doesn't have")
}
```

and the string pattern is its tag, with the holes' binders as the payload: `#Template__0(name, age)`. From there,
`CustomPatterns` runs it as it runs any partial pattern. It binds the pattern's result for the match, runs a nested one
behind a guard, and asks for a `_` arm in the words it uses for any partial pattern (see `MatchExhaustiveness`). The
type checker never sees a string pattern; `InferMatch` types one that is left only where the rewrite reported an error,
binding its names all the same.

What each hole reads decides its type in the pattern's signature, and how its text is read (`StringPatterns.holeOf`):

| Hole | Type | Read by |
| --- | --- | --- |
| `{name}` | `string` | nothing: the text is the value |
| `{(id: TodoId)}` | `TodoId` | `__scanFromString`, through `FromString` |
| `{n:05d}` | the spec's, from `FormatSpecs.holeType` | `__scanHole`, through `Scan` |
| `{(n: Int8):d}` | `Int8` | `__scanHole`, through `Scan` |

The calls are spanned at the hole, or its spec, so a type with no `FromString` or `Scan` is reported there, and
`InterpolationHoles.requirer` says that it is a string pattern's hole that requires the context, not the made-up
function.

# Splitting the string

`__scanSplit(text, texts, widths)` in `prelude-scan.nyx` gives each hole as a `ScanHole`, its text and the byte it
starts at, or a `BadScan` that says where `text` stops matching the template. `texts` is the text
before the first hole and then the text after each, and `widths` what each hole reads when another hole is straight
after it: the width its spec writes, from `FormatSpecs.width`, or -1. The string must start with the first text. Each
hole but the last runs to the first place after it where the text after it is, found with
`__nanyx_string_index_between`, or reads its width in characters. The last runs to the text that ends the string, which
must be there. Nothing is tried twice, so a split takes time in proportion to the string.

Two holes with nothing between them where the first has no width are `NYX0328`, reported by the rewrite at the first.

A hole that is read is read by `__scanHole(text, hole, spec)` or `__scanFromString(text, hole, expected)`, which give
its value, or a `BadScan` at the hole's byte of the whole text: where `Scan`'s `tryScan` says the hole's text stops
reading, or, for `FromString`, at the hole's start with `expected` naming the type written.

# `scan`

The parser reads `scan(text, "...")` and `text \scan("...")` only where the template is a string with holes and nothing
follows it, so `list.scan`'s `xs \scan(0) { + }` is an ordinary call. It reads the template as a string pattern, with
`stringTemplatePattern`, and writes the call as a match of the text against it whose one arm's body is `__scan`
(`ScanSyntax`), so that the template's holes are a pattern's and every pass that walks patterns sees them.

`StringPatterns.rewrite` replaces that match with code that binds the text, splits it, and reads each hole as a string
pattern's code does (`StringPatterns.reader`), but gives `#some` of a record of the named holes' values where the
pattern gives its tag, and `#badScan` of the `BadScan` where the pattern gives `_`. The result is bound with its type
written, `#some((name: string, age: int)) | #badScan(BadScan)`, which is what types each hole's read, as a string
pattern's signature does.

The formatter writes the match back as the call or the pipe step it was written as (`ScanSyntax.Call` in `Formatter.fs`
and `OperatorPrinter.pipeChain`).
# Specs

A spec in a string pattern's hole is checked once the module is typed, as an expression's is: `FormatSpecChecks` finds
each `__scanHole` call by `StringPatternSyntax.HoleCall`, takes the value type from the `#some` of the type the call
gives, and checks the spec against it with `FormatSpecs.check`, reporting `NYX0307` at the spec.

# Reading by a spec

Each type's `tryScan` in `prelude-scan.nyx` reads the text loosely, then writes what it read by the spec with its
`tryFormat` and keeps it only if that gives the text back (`scanWritten`). So a spec reads exactly what it writes, by one
rule, with no second reader of each spec to keep in step with the writer. Where the two differ, `BadScan.at` is the first
byte at which they do.

A spec for `f`, `e` or `%` that names no precision writes as many digits as the value needs (`fmtShortestPlaces`), so
it doesn't say how many the text has. `scanAnyPlaces` writes the value again with the text's own count of digits after
the point put in the spec, `.3f` for `"5.000"`, and keeps it if that gives the text back, so such a spec reads any
number of them.

Reading loosely, a number's padding, sign, base prefix and grouping are taken off (`scanNumber`), and the digits read in
the spec's base, or as a float with `float.fromString`, a percentage a hundredth of what it writes. Padding with a digit
can't be told from the number's own digits: `"42000"` written by `0<5` is 42, and by `0>5` 42000. So `scanPadded` reads
the number with that padding taken off, and, if that doesn't write the text back, with it left on. Text has the padding
its spec's alignment puts on taken off (`scanText`). A sized number is read as an `int` and kept only within its type's
range; a `UInt64` is read up to the largest `int`.

# Routing on segments

A web handler matches `Request.segments` in `nanyx.http` with a list of string patterns, `["todos", "{id:d}"]`, not
the raw path with one, `"/todos/{id:d}"`. Matched against the raw path, the last hole would run to the end of the string,
so `"/todos/{id}"` would match `/todos/1/comments` with `id` as `"1/comments"`; holes would read percent-encoded text,
`%20`; and a `/` written `%2F` in a segment can only be told from one between segments before the path is decoded. So
`Request.segments` splits the path at its `/`s first and decodes each segment after, and each string pattern reads one
segment, which no hole can cross. `...rest` takes what is left, as Flask's `<path:rest>` and ASP.NET's `{*rest}` do.

The todo API matches the path first and the method inside each path's arm, so a path whose hole doesn't read, as
`/todos/abc`, is a 404, and a known path with a method it doesn't take is that arm's 405. Matching both at once,
`_, ["todos", _]`, would answer `/todos/abc` with a 405, since `_` matches what `"{id:d}"` doesn't.
