---
title: "Numbers and strings"
description: "Number and string literals, interpolation and format specs, and comparing values"
order: 2
---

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

For operator behavior, see [Operators](./operators). For range syntax, see [Ranges](./ranges).

# Strings

There are two kinds of string literal, each of which can also be [triple-quoted](#triple-quoted-strings). Double-quoted strings support interpolation with `{...}`:

```nanyx
def name = "Alex"
def greeting = "Hello, {name}!"
```

A hole can hold any value whose type has a [`ToString`](../language-guide/contexts#tostringa): numbers, booleans, strings and tags have one already, so do tuples, records and lists of values that have one, and a type of your own gets one by attaching a `toString`:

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

A string with holes is also a pattern, which reads values back out of a string: `match line | "{name}: {age:d}" -> ...` binds `name` and `age`. See [String patterns](../language-guide/string-patterns).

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

These operators are part of the language's operator system; see [Operators](./operators) for details.
