---
title: "Triple-quoted strings: holes opened by more braces"
description: 'An open question: how a """ string could hold braces of its own beside its holes'
order: 40
---

> **Status: open question.** Triple-quoted strings are built: `"""` and `'''`, on one line or across lines, with the
> indentation before their closing quotes trimmed ([Triple-quoted strings](../tour/numbers-and-strings#triple-quoted-strings)).
> In a `"""` string a single `{` always opens a hole. This page is what is still undecided.

# The question

A `"""` string has no escapes, so it can't hold a brace of its own: every `{` opens a hole. Text with braces, such as
JSON, goes in a `'''` string, which has no holes. Text that needs both, a JSON document with a value interpolated in
it, can't be written as one string today: it is built from pieces, or with a `'''` string and a function that fills it.

C# solves this with the number of `$`s before a raw string literal: in `$$"""..."""`, `{{` opens a hole, and a run of
fewer braces is text. A `"""` string could take holes opened by `{{` the same way, so that this would be one string:

```text
def json = $$"""
  {
    "name": "{{name}}",
    "tags": ["a", "b"]
  }
  """
```

What isn't decided:

- **How a string says how many braces open its holes.** C#'s `$` prefix is one option; `$` is a token in Nanyx, but
  nothing reads it straight before a string. Another is a marker after the opening quotes, or a separate kind of
  string.
- **What a run of braces next to a hole is.** In C#, a run of more braces than open a hole is text and then a hole,
  `{{{x}}}` in a `$$` string is `{`, the hole and `}`, and a run of twice as many or more is an error.
- **Whether `"` strings get it too**, or keep their `\{` escape.

The deciding comes before the building: the lexer, the parser's string pieces (`StringPieces`), the formatter's
`StringPrinter`, the editor's grammar and Convert to interpolated string, which refuses a chain whose text holds a `{`
when it makes a `"""` string, would each follow the rule chosen.
