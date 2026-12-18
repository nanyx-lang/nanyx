---
title: "Text, and literals of any type"
description: "What is still open for Text, string as UTF-8 bytes, and string literals for any type that asks"
order: 44
---

> **Status: Text is built; the rest is a proposal.** [`Text`](../stdlib/text), with its lazy index of graphemes, and
> [`Grapheme`](../stdlib/string-graphemes) are built, and [Text and graphemes](../deep-dives/text) in Deep dives
> describes them. Walking a text with `for`, a string as bytes, and literals of any type are not. The stages are at the
> end, with the questions still open.
>
> Code in plain blocks is proposed syntax, which the compiler does not read.

A [`string`](../stdlib/string) is UTF-8 bytes, and most of its functions count bytes: `length`, `substring`, `indexOf`.
A few count something else: `chars`, `reverse` and `codePoints` work by [`char`](../language-guide/types-in-depth#characters), one Unicode
scalar value, and `padStart` and `padEnd` pad to a width in chars. What a reader takes for one character is neither: it
is a [`Grapheme`](../stdlib/string-graphemes), which may be several chars, as "👍🏽" and "🇬🇧" are. So one type answers
"how long is this?" in three units, and the unit a person means, graphemes, is the one it doesn't use.

This page splits the two jobs. `string` is the bytes, and every function on it counts bytes. `Text` is what a reader
sees: its elements are graphemes, and its length, lookups and slices count them.

`string` stays the common currency: literals are strings, and libraries that are not about display take and give
strings. Bytes that are not text are `Array(UInt8)`.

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
- **What counts characters moves off it.** `reverse` is about what a reader sees, and is `Text`'s: reversing a string's
  bytes would give something that isn't UTF-8. Where `padStart` and `padEnd` go is an open question.

# `Text`: graphemes

A text is an immutable sequence of graphemes in `nanyx/text`: the bytes of the string it was made from, kept as they
are, and an index of where each grapheme starts, built the first time something asks for its length, a grapheme by
number or a slice ([The index](../deep-dives/text#the-index)). What is built:

- **`Text.fromString` and `Text.toString`.** Making a text segments nothing; `toString` gives the bytes back without a
  copy. `Text.indexedNow` builds the index at once, for a text that will be looked up straight away.
- **`Text.length`, `Text.at(t, i)` and `Text.slice`** count graphemes, and take about the same work wherever the
  grapheme is, once the index is built. A slice and an `append` reuse the index rather than segment again
  ([Slices and appends](../deep-dives/text#slices-and-appends)).
- **Two texts are equal when their bytes are**, as two graphemes are. "é" written as one code point and as an `e` and a
  combining accent are different texts. Normalising is a function you call, not a cost inside every `==`.
- **A program that doesn't use `Text` doesn't pay for it.** The segmenter and its tables, about 17.6 KB, are in a
  program only when it finds graphemes, and a plain literal is still a string.

What is proposed:

- **It is `Iterable`, and its elements are `Grapheme`s.** Its cursor is a `Text.Position`, a byte offset underneath
  that no one else can make, so a `for` over a text segments as it goes and never builds the index, as
  `Text.graphemes` does today. A slice between two positions is a slice of the string.
- **`Text.toString` is its [`ToString`](../language-guide/contexts#tostringa)**, so a text goes in a hole as it is, and
  `t \chars` gives its chars, as a string's do.
- **Reversing counts graphemes.** `Text.reverse` replaces `string.reverse`.

Display width is not `Text`'s job: how many columns or pixels a grapheme takes depends on the terminal or the font, so
the renderer measures it. Editing is not either: a text is immutable, and a `TextBuilder` edits.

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
- `string.reverse` moves to `Text`, and `string.padStart` and `string.padEnd` go or change (see the open questions):
  their callers in `examples/` and the library change, and the official packages (`nanyx.json`, `nanyx.regex`,
  `nanyx.redis`) use none of them.
- `nanyx/text` re-exports `nanyx/string`, its old name, beside `Text`, so packages that import it for the functions on
  strings still build. That goes once they have moved.
- A literal where a `char` is expected keeps working, by the new path.

# Stages

1. `Text`, with `fromString`, `toString`, `length`, `at`, `slice` and `append`, and its lazy index: built.
2. `Text`'s `Iterable` over `Grapheme`, with `Text.Position`, and its `ToString`.
3. `string`'s `Iterable` over bytes, and cuts that never split a character.
4. `fromLiteral`: the expected type, the type's name before the quotes, and the error for `f "x"`. `char` moves onto
   it.
5. `reverse` on `Text`; `string.reverse` goes, and `padStart` and `padEnd` as the open question settles.
6. `fromTemplate`.
7. A `TextBuilder`.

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
- **What becomes of `padStart` and `padEnd`?** Padding lines text up on screen, which is the renderer's job, since a
  CJK grapheme takes two columns in a terminal and lining columns up exactly needs Unicode's East Asian Width, another
  table. On a `string` they pad to a width in chars today. They could stay there for plain ASCII tables, move to `Text`
  and count graphemes, or go to the renderer.
- **Does `string` keep a bare `length` in bytes**, as Rust's does, or lose it for views that each name their unit,
  such as `s \bytes` and `s \chars`?
- **`TextBuilder`.** Inserting in the middle of a large text wants a rope: a balanced tree of chunks like `Text`'s
  index, each node holding the grapheme and byte counts below it, so an edit or a lookup by number takes O(log n). An
  edit re-segments only around the edit, as `Text.append` does at its seam. Still to decide: its API, how it gives back
  a `Text`, and whether a text's chunks are shared with it.
- **Should a text record its Unicode version?** The segmenter follows Unicode 18.0.0's rules, and they change between
  versions, as GB9c did in 15.1 and 18.0, so a text can have another number of graphemes under the next compiler.
  While an index is only built and read within one program, it can't meet another version's.
- **The cost of reading a lazy index.** Reading a lazy value that has been worked out costs about 97 fuel more than
  reading a record's field, so `Text` reads its index once in each operation.
  [#3904](https://github.com/nanyx-lang/nanyx/issues/3904), one block per lazy value and thunks the compiler sees
  through, may bring that down.
- **Sets of texts.** A set of texts doesn't compile yet: the backend derives an order from a `Text`'s fields, though it
  has its own `compare`, and the lazy index holds a function, which has none
  ([#4020](https://github.com/nanyx-lang/nanyx/issues/4020)). A list of texts sorts, and texts compare with `==`.
