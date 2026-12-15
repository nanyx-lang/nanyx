---
title: "Text, and literals of any type"
description: "A Text type whose elements are graphemes, string as UTF-8 bytes, and string literals for any type that asks"
order: 44
---

> **Status: proposal.** Nothing here is built. The stages are at the end, with the questions still open.
>
> Code in plain blocks is proposed syntax, which the compiler does not read.

A [`string`](../stdlib/string) is UTF-8 bytes, and most of its functions count bytes: `length`, `substring`, `indexOf`.
A few count something else: `chars`, `reverse` and `codePoints` work by [`char`](../advanced/types-in-depth#characters), one Unicode
scalar value, and `padStart` and `padEnd` pad to a width in chars. What a reader takes for one character is neither: it
is a [`Grapheme`](../stdlib/string-graphemes), which may be several chars, as "👍🏽" and "🇬🇧" are. So one type answers
"how long is this?" in three units, and the unit a person means, graphemes, is the one it doesn't use.

This page splits the two jobs. `string` is the bytes, and every function on it counts bytes. A new type, `Text`, is
what a reader sees: its elements are graphemes, and its length, padding and reversing count them.

# `string`: UTF-8 bytes

A string stays what it is today: UTF-8, and always well-formed.

- **It is `Iterable`, and its elements are its bytes.** A `for` over a string gives UTF-8's unit, the byte: `elem` is
  `UInt8`, and the cursor is a byte offset, which agrees with `length`, `substring` and `indexOf`. A newcomer writing
  `for c in "héllo"` gets six numbers, and a `Text` is what walks what a reader sees. A string has no `Iterable` today,
  so this breaks no code. Its `chars` and `codePoints` stay, as views for code that needs scalar
  values, such as a lexer or a parser.
- **A cut never splits a character.** `substring`, `take` and `skip` cut at a byte, and today they can cut through the
  middle of a character and give bytes that aren't UTF-8. A cut inside a character moves to the start of that character,
  so the result is always well-formed.
- **What counts characters moves to `Text`.** `reverse`, `padStart` and `padEnd` are about what a reader sees, and are
  `Text`'s. Reversing a string's bytes would give something that isn't UTF-8.

# `Text`: graphemes

```
type Text = private (bytes: string, length: int)
```

- **It holds a string and its number of graphemes.** The number is counted once, when the text is made, so
  `Text.length` takes no time. Counting is a walk of the segmenter, which takes ASCII without decoding it (about 170 fuel
  a grapheme of English, 350 to 1,700 for other scripts; see
  [Unicode data](../deep-dives/standard-library-implementation#unicode-data)). Joining two texts re-reads only the
  graphemes either side of the join, since a join can make one grapheme of two, as two regional indicators do.
- **It is `Iterable`, and its elements are `Grapheme`s.** Its cursor is a `Text.Position`, a byte offset underneath
  that no one else can make, and a slice between two positions is a slice of the string, with no walk. There is no
  `text[i]`: reaching the `i`th grapheme is a walk, and an index that looks free but walks is the trap Swift's `String`
  is known for. `Text.take(t, n)` and `Text.skip(t, n)` walk, and say so.
- **Converting.** `Text.fromString(s)` counts `s`'s graphemes. `Text.toString(t)` gives the string back without a
  copy, and is its [`ToString`](../advanced/contexts#tostringa), so a text goes in a hole as it is. `t \chars` gives its
  chars, as a string's do.
- **Two texts are equal when their bytes are**, as two graphemes are. "é" written as one code point and as an `e` and a
  combining accent are different texts. Normalising is a function you call, not a cost inside every `==`.
- **Padding and reversing count graphemes.** `Text.padStart`, `Text.padEnd` and `Text.reverse` replace the string
  versions, and so does a format spec's width, `{name:>8}`, when the value is a text.
- **A program that doesn't use `Text` doesn't pay for it.** The segmenter and its tables, about 17.6 KB, are in a
  program only when it finds graphemes, and a plain literal is still a string.

# Literals of any type

`char` already takes its literals from strings: `"A"` is a `char` where a `char` is expected. `Text` would need the
same, and so would a regular expression, a path or a URL. Rather than a third special case, a type says how it is made
from a string literal, as a type with an attached `fromArray` already says how it is made from `[...]`
([Collections](../tour/collections#syntax)).

```
def Text.fromLiteral: string -> Text = { s -> Text.fromString(s) }

def greeting: Text = "Hello"   -- from the expected type
def shout = Text"HELLO"        -- from the type's name before the quotes
def pattern = Regex'[a-z]+'    -- a raw literal, read as a regular expression
```

- **Two ways to say which type, as for `[...]`.** The expected type picks it, as it does for a `char` today, and a
  type's name right before the quotes says it, as `Set[1, 2]` does. Any literal can take the name: `"..."`, `'...'`,
  and both triple-quoted forms. With neither, a literal is a `string`.
- **`char` moves onto it.** `char.fromLiteral` is how `"A"` becomes a `char`, so `char"A"` is a char wherever it is
  written, and the expected-type rule is one path for every type. A bug in it, such as a literal in a match arm not
  being a `char` ([#4114](https://github.com/nanyx-lang/nanyx/issues/4114)), is fixed once for all of them.
- **A literal can be wrong.** `Regex'[a-z'` is not a regular expression, and `char"ab"` is not one char. A
  `fromLiteral` that can fail gives back `#some(t)` or a tag that says why, as
  [`Grapheme.fromString`](../stdlib/string-graphemes#graphemefromstring) does, and a literal it refuses is an error at the
  literal, with that tag in the message.
- **A space is an error, with a question.** `f "x"` is neither a literal nor a call, and the compiler asks which was
  meant: `f"x"`, a literal of the type `f`, or `f("x")`, a call. When `f` is a type with a `fromLiteral` it suggests the
  first, and otherwise the second.

## Interpolation

A literal with holes, `"Hello, {name}"`, where a `Text` is expected, is made the way it is today, a string from its
pieces and each hole's `ToString` or format spec, and then passed to `Text.fromLiteral`. A text made that way is the
same as one made from its pieces, so `Text` needs nothing more.

Some types do need the holes apart from the text around them. An HTML literal escapes what goes in a hole, but not the
markup around it, and a SQL literal turns each hole into a parameter, so that a value can never be read as SQL. Such a
type attaches a `fromTemplate` as well, which is given the literal's pieces and its holes' values separately:

```
def page = Html"<p>Hello, {name}</p>"         -- name is escaped
def query = Sql"select * from users where id = {id}"   -- id is a parameter
```

So the rule is: a literal with holes goes to the type's `fromTemplate` when it has one, and otherwise is built as a
string and goes to its `fromLiteral`. Injection-safe HTML and SQL come from the same feature as `Text`, with no
knowledge of either in the compiler.

# How other languages do it

- **Rust:** `str` is UTF-8 bytes, with `.bytes()` and `.chars()`. Graphemes are in a crate, not the standard library.
  That is this page's `string`.
- **Swift:** `String` is a collection of graphemes, reached through opaque `String.Index` values, with `.utf8` and
  `.unicodeScalars` views. Its `count` walks the string, and its `==` compares canonically equivalent strings as equal,
  which normalises both. That is this page's `Text`, but with a counted length and byte equality.
- **Raku:** a `Str` is normalised into "NFG", and each grapheme of more than one code point gets a made-up code point, so
  its graphemes can be indexed in constant time. That changes the bytes a program was given, so it is not the design
  here.
- **JavaScript's tagged templates** give a function a literal's pieces and its holes apart, as `fromTemplate` does,
  but the tag is any function and the holes are untyped.

# What changes for existing code

- `string` gaining `Iterable` breaks nothing, since it has none today.
- `string.chars` and `string.codePoints` stay. `string.graphemes` becomes `Text.fromString(s)` walked as any
  collection is.
- `string.reverse`, `string.padStart` and `string.padEnd` move to `Text`: their callers in `examples/` and the library
  change, and the official packages (`nanyx.json`, `nanyx.regex`, `nanyx.redis`) use none of them.
- A literal where a `char` is expected keeps working, by the new path.

# Stages

1. `Text`, with `fromString`, `toString`, `length`, its `Iterable` over `Grapheme` and `Text.Position`.
2. `string`'s `Iterable` over bytes, and cuts that never split a character.
3. `fromLiteral`: the expected type, the type's name before the quotes, and the error for `f "x"`. `char` moves onto
   it.
4. `reverse`, `padStart`, `padEnd` and format widths on `Text`; the string versions go.
5. `fromTemplate`.

# Open questions

- **How does `fromTemplate` type its holes?** A hole in an HTML literal may hold a string, which is escaped, or HTML,
  which isn't, and a hole in SQL any value that can be a parameter. One shape is an associated context, as `Iterable`
  has `effect`: the type names the context each hole's value must have, and `fromTemplate` is given each value already
  turned into one type by it.
- **When is a refused literal reported?** At compile time needs the compiler to run `fromLiteral`, which is Nanyx
  code, on a constant. Until it can, a refused literal could fail when the module is first loaded, which is a weaker
  promise. [Compile-time evaluation](./compile-time-evaluation) proposes how the compiler runs it.
- **Do `println` and the rest of `Console` take a `Text`?** Through `ToString` they can take either, at the cost of a
  context on every call.
- **Is a grapheme the right unit for padding?** A CJK grapheme takes two columns in a terminal. Lining up columns
  exactly needs Unicode's East Asian Width, which is another table.
