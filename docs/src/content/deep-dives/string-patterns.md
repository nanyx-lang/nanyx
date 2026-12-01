---
title: "String patterns"
description: "How a string pattern with holes is parsed, rewritten as a custom pattern, and read through Scan"
order: 12.5
---

[String patterns](../advanced/string-patterns) describes the language, and [Format
patterns](../work-in-progress/format-patterns) in Work in progress what is still open. This page says how the compiler
builds them: the parser reads a string with holes in a pattern as a pattern of its own, a pass before type checking
declares a [custom pattern](../advanced/custom-patterns) for each one, and prelude functions split the string and read
each hole's text.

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
      match __scanHole(__hole1, "d")
        | #some(__value1) -> #Template__0(__hole0, __value1)
        | _ -> _
    | _ -> _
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
| `{(n: I8):d}` | `I8` | `__scanHole`, through `Scan` |

The calls are spanned at the hole, or its spec, so a type with no `FromString` or `Scan` is reported there, and
`InterpolationHoles.requirer` says that it is a string pattern's hole that requires the context, not the made-up
function.

# Splitting the string

`__scanSplit(text, texts, widths)` in `prelude-scan.nyx` gives the text of each hole, or `#none`. `texts` is the text
before the first hole and then the text after each, and `widths` what each hole reads when another hole is straight
after it: the width its spec writes, from `FormatSpecs.width`, or -1. The string must start with the first text. Each
hole but the last runs to the first place after it where the text after it is, found with
`__nanyx_string_index_between`, or reads its width in characters. The last runs to the text that ends the string, which
must be there. Nothing is tried twice, so a split takes time in proportion to the string.

Two holes with nothing between them where the first has no width are `NYX0328`, reported by the rewrite at the first.

# Specs

A spec in a string pattern's hole is checked once the module is typed, as an expression's is: `FormatSpecChecks` finds
each `__scanHole` call by `StringPatternSyntax.HoleCall`, takes the value type from the `#some` of the type the call
gives, and checks the spec against it with `FormatSpecs.check`, reporting `NYX0307` at the spec.

# Reading by a spec

Each type's `tryScan` in `prelude-scan.nyx` reads the text loosely, then writes what it read by the spec with its
`tryFormat` and keeps it only if that gives the text back (`scanWritten`). So a spec reads exactly what it writes, by one
rule, with no second reader of each spec to keep in step with the writer. Where the two differ, `BadScan.at` is the first
byte at which they do.

Reading loosely, a number's padding, sign, base prefix and grouping are taken off (`scanNumber`), and the digits read in
the spec's base, or as a float with `float.fromString`, a percentage a hundredth of what it writes. Padding with a digit
can't be told from the number's own digits: `"42000"` written by `0<5` is 42, and by `0>5` 42000. So `scanPadded` reads
the number with that padding taken off, and, if that doesn't write the text back, with it left on. Text has the padding
its spec's alignment puts on taken off (`scanText`). A sized number is read as an `int` and kept only within its type's
range; a `U64` is read up to the largest `int`.
