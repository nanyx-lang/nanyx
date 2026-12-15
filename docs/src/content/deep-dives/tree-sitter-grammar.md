---
title: "Tree-sitter grammar"
description: "The Tree-sitter grammar that colours Nanyx in Zed, how it reads layout, and how it is tested"
order: 18.5
---

The grammar in `tree-sitter-nanyx` reads Nanyx for editors that colour, outline and indent code with
[Tree-sitter](https://tree-sitter.github.io), such as Zed ([Zed](../standard-tools/zed)). The compiler's
[parser](./parser) is what defines the language: the grammar reads what it reads, more loosely, since an editor wants a
tree for code that is still being written. It reads a pattern as an expression, so `#some(x)` in an arm is the same
tree as in a call, and it doesn't check what the compiler checks once it has read a file, such as which operators may
go side by side.

- `grammar.js` is the grammar, and `src/scanner.c` the external scanner, for what a context-free grammar can't lex:
  the layout, comments, and the text of strings.
- `src/parser.c`, `src/grammar.json` and `src/node-types.json` are generated from them, by `npm run generate`, and
  committed, since Zed builds the grammar from the repository as it is at a commit.
- The queries that say what to colour, outline and indent are in the Zed extension, in
  `editors/zed/languages/nanyx`, and `tree-sitter.json` points the Tree-sitter CLI's `highlight` command at them.

# Layout

The scanner follows the compiler's layout pass, `Layout.fs` ([The layout rules](./parser#the-layout-rules)), and makes
the same block structure explicit, as tokens of no width that the grammar reads as it reads brackets: `_indent` where a
block opens, `_newline` before each item of a block after its first, and `_dedent` where a block closes. It keeps a
stack of blocks, each at a column, with a marker for each bracket or brace open inside them, which the grammar asks for
by a token of no width after the bracket opens (`_open_bracket` or `_open_brace`) and before it closes (`_close`).

```mermaid
flowchart TD
  line["A line's first token, at a column"] --> opener{"After an opener,<br/>indented further?"}
  opener -- yes --> indent(["_indent: a block<br/>(or arms, for a |)"])
  opener -- no --> less{"Indented less<br/>than the block?"}
  less -- yes --> dedent(["_dedent, then<br/>the same line again"])
  less -- no --> same{"At the block's<br/>column?"}
  same -- yes --> newline(["_newline: the next item"])
  same -- no --> nothing(["Nothing: the item<br/>goes on"])
```

The scanner can't tell an opener from the text, so it asks the grammar: the grammar takes an `_indent` only where an
opener has just been read, so a line indented further than the block opens a block only there, and goes on with the item
anywhere else, as a pipeline's next step does. In the same way it gives a `_newline` or a `_dedent` only where the
grammar can take one. The rest is as the layout pass does it: a line starting with `|` opens a block of arms, and is
the next arm at its column; a line at an arms block's column that isn't an arm closes the block; a line starting `then`
or `else` goes on with its `if`; a closing bracket closes the blocks opened inside it; and in brackets, an item written
one per line ends at its line's end, at the column of the first item, which the scanner looks ahead for when the
bracket opens.

Where the scanner differs from the layout pass: the top level is always at the first column, where the pass puts it at
the first token's, and a block opened inside a brace may be at any column, since the brace's `}` closes it.

# Tests

`npm test`, in `tree-sitter-nanyx`, runs the grammar's own tests, the trees in `test/corpus`, then `script/corpus.mjs`,
which reads every `.nyx` and `.nyxp` file in the repository and every ` ```nanyx ` block in the docs, as the compiler's
parser corpus does, and fails when one reads with an error. The files that are allowed to, a mistake on purpose such as
the error reference's examples, or a draft of syntax the compiler doesn't have yet, are listed in
`test/known-failures.txt`, each with how many of its pieces may fail and why.

The **Tree-sitter grammar and Zed extension** workflow runs the tests, checks that the generated parser is up to date,
and builds the Zed extension, on `main` when the grammar, the extension or the compiler's parser changes. It runs on a
branch with `gh workflow run "Tree-sitter grammar and Zed extension" --ref <branch>`.

# Changing the grammar

When a change to the language changes its syntax, change the grammar in the same way: edit `grammar.js` or
`src/scanner.c`, run `npm run generate`, and add a test to `test/corpus`. The Zed extension reads the grammar at the
commit that `rev` in `editors/zed/extension.toml` names, so a change reaches Zed only once a later commit moves `rev` to
the commit with it; the workflow warns when `rev` names a grammar other than the one it tests.
