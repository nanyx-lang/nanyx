---
title: "Basics"
description: "Core syntax and expressions"
order: 4
---

This page covers core syntax and expression rules to help you read and write simple Nanyx code.

# Expressions

Everything is an expression that produces a value.

```nanyx
def message = "Hello world"
```

# Definitions

Use `def` to bind a name to a value. The value can be any expression, including another definition or a function:

```nanyx
def name = "Nanyx"
def version = 4
def getMessage = { name -> "Hello, {name}!" }
```

# Blocks and indentation

Blocks use indentation. A more-indented line belongs to the previous line. If a line ends with `->`, the next indented block is part of the expression.

```nanyx
def message =
  def preamble = "Hello"
  def audience = "World"

  "{preamble} {audience}"
```

You can also continue an expression on the next line when the previous line is incomplete:

```nanyx
def message = "Hello, and welcome to Nanyx. This sentence is long enough that the formatter " ++
  "won't fit it on one line."
```

A block returns the value of its last expression:

```nanyx
def answer =
  def x = 20
  def y = 22
  x + y
```

For more on expression forms, see [Functions](../tour/functions) and [Pattern matching](../tour/pattern-matching).

# Numbers

Nanyx includes familiar numeric literals:

```nanyx
def count = 42
def ratio = 3.14159
def million = 1_000_000
```

An underscore groups digits, in an int or a float (`3.141_592`), and has no other meaning. It goes between two digits:
`1__000` and `1_` are errors.

You can use standard arithmetic and comparison operators:

```nanyx
def total = 10 + 5 * 2
def bigger = total > 12
```

For operator behavior, see [Operators](../tour/operators). For range syntax, see [Ranges](../tour/ranges).

# Strings

There are two kinds of string literal, each of which can also be [triple-quoted](#triple-quoted-strings). Double-quoted strings support interpolation with `{...}`:

```nanyx
def name = "Alex"
def greeting = "Hello, {name}!"
```

A hole can hold any value whose type has a [`ToString`](../advanced/contexts#tostringa): numbers, booleans, strings and tags have one already, so do tuples, records and lists of values that have one, and a type of your own gets one by attaching a `toString`:

```nanyx
type Point = (x: int, y: int)
def Point.toString = { p -> "({p.x}, {p.y})" }

def total = 3
def where = "{total} items at {Point(x = 1, y = 2)}" -- "3 items at (1, 2)"
```

A function has no `ToString`, so putting one in a hole is an error, as is a list or a record that holds one.

A hole can say how to write its value: a `:` after the value starts a format spec, after Python's, which the value's [`Format`](../stdlib/prelude-format) reads. `{price:.2f}` writes a price to two decimals, `{count:,}` groups a number's digits by thousands, and `{name:>8}` pads text to a width:

```nanyx
def price = 2.5
def count = 1234567
def name = "left"
println("Total: {price:.2f}, {count:,} sold, [{name:<8}]") -- "Total: 2.50, 1,234,567 sold, [left    ]"
```

A spec the value's type doesn't take, `{price:.2d}`, is an error as the program compiles ([NYX0307](../standard-tools/errors#nyx0307)). A `:` inside brackets in the hole, as in a lambda's annotation, is part of the value, and a hole with no spec writes its value with its `ToString`. To write a value some other way, call a function in the hole.

A string with holes is also a pattern, which reads values back out of a string: `match line | "{name}: {age:d}" -> ...` binds `name` and `age`. See [String patterns](../advanced/string-patterns).

Double-quoted strings have backslash escapes:

| Escape | Stands for |
| --- | --- |
| `\n` | a line break |
| `\t` | a tab |
| `\r` | a carriage return |
| `\\` | a backslash |
| `\"` | a double quote |
| `\{` and `\}` | a brace, which does not start a hole |
| `\u{...}` | the character with that code point, in hex: `\u{e9}` is `é` |

```nanyx
def name = "Alex"
def lines = "first\nsecond"
def quoted = "say \"hi\""
def template = "Hello, {name}! Braces look like \{this}."
```

Any other character after a backslash is an error. A double-quoted string can also run across lines, and a line break in it is part of the string.

Single-quoted strings are _raw_: nothing inside them is interpolated or escaped, so braces, backslashes and quotes are taken literally. Use them for JSON, regular expressions, templates, and anything else that contains braces or backslashes of its own:

```nanyx
def json = '{"name": "Alice", "age": 30}'
def emailPattern = '[^@]+@\w+\.\w+'
```

## Triple-quoted strings

Three or more quotes open a _triple-quoted_ string, and the same number close it. It has no escapes, so quotes and
backslashes in it are text, as in C#'s raw string literals. `"""` is the double-quoted kind, with holes and format
specs, and `'''` is the raw kind, with none:

```nanyx
def name = "Alex"
def greeting = """Hello, "{name}"!"""
def path = '''C:\Users\{name}'''
```

A triple-quoted string can run across lines. Its opening quotes then end their line and its closing quotes start a line
of their own, and neither of those line breaks is part of the string. The indentation before the closing quotes is
trimmed from every line, so the string is indented with the code around it, and its text keeps only the indentation
its lines have beyond that:

```nanyx
def name = "Alex"

def letter = """
  Dear "{name}",
    Thanks for writing.
  """
```

`letter` is `Dear "Alex",\n  Thanks for writing.`. A line indented less than the closing quotes is an error
([NYX0057](../standard-tools/errors#nyx0057)), but for a blank one, which is empty. More quotes let the text hold a run
of fewer: `""""` opens a string that can hold `"""`.

In a `"""` string, `{` always opens a hole, since there are no escapes. Text with braces of its own, such as JSON, goes
in a `'''` string:

```nanyx
def json = '''
  {
    "name": "Alice",
    "tags": ["a", "b"]
  }
  '''
```

For library string operations (`length`, `split`, `trim`, etc.), see [string](../stdlib/string).

# Equality and comparison

Use `==` and `!=` for equality and inequality:

```nanyx
def same = 10 == 10
def different = "a" != "b"
```

Use `<`, `<=`, `>`, `>=` for ordering comparisons:

```nanyx
def isAdult = 21 >= 18
```

Boolean values are combined with the keywords `and`, `or` and `not`:

```nanyx fragment
def canVote = isAdult and isRegistered
def needsHelp = not isAdult or isNew
```

These operators are part of the language's operator system; see [Operators](../tour/operators) for details.

# Mutability

Mutability is available in Nanyx, but is considered a somewhat advanced feature. Read about [the Memory context](../advanced/memory) for more.

For immutable record updates, see [Copy and update (non-destructive mutation)](../tour/records#copy-and-update-non-destructive-mutation).

# Commas and newlines

You can use commas or newlines to separate items in lists and records:

```nanyx fragment
def items = [1, 2, 3]

def items = [1, 2, 3]

def myRecord = (a = 1, b = 2, c = 3)

def myRecord = (a = 1, b = 2, c = 3)
```

# Comments

Single-line comments use `--`. Multi-line comments start and end with a line containing only three or more `---`.

```nanyx
-- This is a single-line comment

---
This is a multi-line comment.
---

----------------------------------
This is also a multi-line comment.
----------------------------------
```

Multi-line comments must be closed with the same number of dashes that they were opened with. A line of dashes with
text after it, `--- like this`, is a single-line comment.

## Doc comments

A doc comment starts with `--|`. It documents what comes on the line after it, and goes on for every line indented
further than the line the `--|` is on, so its other lines need no `--`:

```nanyx fragment
--| The `length` bytes of `s` starting at byte `start`. Out-of-range values are clamped, so the result
  is never longer than what `s` actually holds.
export def string.substring: (string, start: int, length: int) -> string = { s, start, length -> ... }
```

The text is Markdown. A blank line stays in the comment while the text after it is still indented, so a doc comment
can have paragraphs and code examples. A name in backticks and square brackets, like `` [`string.substring`] ``, links to that
definition: the editor shows the link when you hover over the name the comment documents.

```nanyx
--| Adds one to `n`.

  For example:

      inc(1) == 2

  See also [`dec`].
def inc = { n -> n + 1 }
```

A code block in a doc comment fenced ```` ```nanyx test ```` is a test, which `nanyx test` runs, so the example stays
true ([Tests in doc comments](../tour/attributes#tests-in-doc-comments)); one fenced ```` ```nanyx fragment ```` is shown
and not run. A block fenced ```` ```nanyx ```` alone is neither, and the
[official linter](../standard-tools/official-linter#example-in-a-doc-comment-neither-a-test-nor-a-fragment) says so.

A doc comment can document a `def` (at the top level or inside a function), a `type` or `context`, a member of a
context, a field of a record type, a tag of a union type, and a [dimension or a unit](../advanced/units-of-measure):

```nanyx
--| A shape on the screen.
--| A circle, by its radius.
--| A square, by the length of its side.
type Shape = #circle(float) | #square(float)

type Point = (
  --| Pixels from the left.
  x: int
  --| Pixels from the top.
  y: int
)
```

A doc comment at the top of a file, before `module` or the first `import`, documents the module, and the editor shows
it wherever the module is named: in its `module` line, in an `import` of it and in an alias that qualifies a name.

```nanyx
--| Fizzbuzzbaz is a variant of fizzbuzz where the rules are supplied at
  runtime.
module fizzbuzzbaz
```

Anywhere else, a
doc comment that isn't followed by something it can document gets a warning from the
[official linter](../standard-tools/official-linter#doc-comment-that-documents-nothing). A `---` block comment is
always an ordinary comment, so commenting code out never turns it into documentation.

## Tags, ranges and records

Nanyx also supports tags, ranges, and records as core value forms. See [Tags](../tour/tags), [Ranges](../tour/ranges), and [Records and tuples](../tour/records).

# Table literals

Table literals are a shorthand for lists of records with the same shape. In `[` and `]`, the first row names the fields, and each row after it is one record:

```nanyx
def namesAndAges = [
  | name     | age |
  | "Alex"   | 22  |
  | "Taylor" | 30  |
  | "Sam"    | 28  |
  | "Morgan" | 45  |
]
```

This is the list `[(name = "Alex", age = 22), (name = "Taylor", age = 30), ...]`, a `list(name: string, age: int)`. Each row has a cell for each field, written one row per line; a cell can be any expression. A list whose first item starts with `|` is a table, so the header may also follow the `[` on its line, `[| name | age |`, with the `]` after the last row's `|`; the formatter writes it as above. Where a def's type asks for another collection, such as an `Array`, the table builds that instead, as any [collection literal](../tour/collections#syntax) does. The formatter lines up each column's `|`.

A blank cell leaves its field out of that row's record, so the field takes its [default](../tour/records), or none if it is optional, as it does in a record literal that leaves it out:

```nanyx
type Contact = (name: string, phone?: string, country: string = "UK")

def contacts: list(Contact) = [
  | name     | phone      | country |
  | "Alex"   | "555-0100" |         |
  | "Taylor" |            | "FR"    |
]
```

A blank cell for a field that has no default and isn't optional is a missing field, an error at its row.

# Conditionals

`if` is an expression with a `then` branch and an `else` branch:

```nanyx fragment
def label = if count == 0 then "empty" else "has items"

if cond then
  someCode()
else
  someOtherCode()
```

When there are more than two cases, use the multi-branch form. This is sugar for a `match` where each arm is a boolean condition, tested in order, with `else` as the final catch-all:

```nanyx fragment
if
  | cond1 ->
    someCode()
  | cond2 ->
    someOtherCode()
  | else ->
    yetMoreCode()
```

As with a single-branch `if`, the `else` arm may be left out when the branches are unit; if no condition holds, the `if` is `()`. An arm's condition may also be a pattern test with `is` (`| get(3) is #some(v) -> ...`), which binds the pattern's names in that arm.

`if` can also test a value against a pattern with `is`, as in `if get(3) is #some(v) then println("got {v}")`; see [Pattern matching](../tour/pattern-matching#if-matching). The test is a `bool` expression that can go anywhere, not only in an `if` ([Tests anywhere](../tour/pattern-matching#tests-anywhere)).

# Unimplemented code

Use `???` as a placeholder to keep code compiling while you iterate:

```nanyx
def myFunction = { () -> ??? } -- error NYX0111: Not implemented
```

`???` fits wherever a value is expected, whatever its type: it has the type [`undefined`](../tour/types), as a call to `crash` has, since it never gives a value. `myFunction` is a `() -> undefined`, and nothing that uses `???` is another error. The compiler reports it as an error (`Not implemented`), but like a type error it does not stop a debug build ([Deferred errors](../tour/error-handling#deferred-errors)): `nanyx run` runs the program, and if it reaches the `???`, the program stops there and says so. A release build (`--release`) refuses it, so unfinished code is not shipped by accident.

The error says what goes in the hole's place, when the code around it says: the type of the parameter it is passed for, the type its def writes, the type of the other branch of an `if`, or of the other elements of a list. It names up to five names in scope that would fit, nearest first, and calls of your functions that give that type, with a `???` for each argument:

```nanyx
def describe: int -> string = { n -> "{n} items" }

def report: string, int -> string = { name, count -> ??? }
-- error NYX0111: `???` stands for code not written yet: a `string` goes here, such as `name` or `describe(???)`
```

In the editor, hovering over the `???` shows the same, and each name is a quick fix that writes it in.
