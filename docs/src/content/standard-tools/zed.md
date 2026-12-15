---
title: "Zed"
description: "Using Nanyx in the Zed editor: installing the extension, and what it does"
order: 3.5
---

The Nanyx extension for [Zed](https://zed.dev) colours `.nyx` files and package manifests, `.nyxp` files, with the
[Tree-sitter grammar](../deep-dives/tree-sitter-grammar), and runs the compiler as a language server (`nanyx lsp`), as
the [VS Code extension](./vs-code-extension) does. The extension is in the repository's `editors/zed` directory, and
isn't in Zed's extension registry yet, so it is installed from a checkout.

# Installing it

1. Install the compiler, so that `nanyx` is on your `PATH` ([Installation](../getting-started/installation)). The
   extension doesn't download it.
2. Install Rust with [rustup](https://www.rust-lang.org/tools/install), or on Windows with `scoop install rustup`, then
   `rustup default stable`. Zed builds the extension from its source, and needs rustup to add the WebAssembly target it
   builds for. On Windows, Rust's default toolchain links with Microsoft's `link.exe`, from Visual Studio's Build Tools
   with the C++ workload; without them, run `rustup default stable-gnu`, whose toolchain brings its own linker. Quit
   Zed and start it again after installing Rust, so that it sees the new `PATH`.
3. Clone the repository: `git clone https://github.com/nanyx-lang/nanyx`.
4. In Zed, open the command palette, run **zed: install dev extension**, and pick the clone's `editors/zed` directory.

Zed then fetches the grammar from the repository, at the commit `editors/zed/extension.toml` names, builds it, and
starts `nanyx lsp` when you open a `.nyx` file. If something goes wrong, **zed: open log** shows why.

# What it does

From the grammar:

- **Colours**: keywords, types, tags, strings with their holes and escapes, doc comments, attributes, and the names a
  def, a call or a pipeline's step names.
- **The outline** (**outline: toggle**): each module, def, type, context and unit, and the fields of a record type or a
  context.
- **Brackets**: matching, coloured pairs, and closing a bracket or a string as you open it.
- **Indentation**: a new line after an opener, such as `=`, `->`, `then` or a `{`, is indented, and `else` lines up with
  its `if`.
- **Text objects** in vim mode: a def (`af`), the lambda that is its value (`if`), a type (`ac`) and a comment (`gc`).
- **Run buttons**: a def marked `@entry` has a button in the gutter that runs its file, `nanyx run`, and a def marked
  `@test` one that runs that test, `nanyx test --filter`. The task picker (**task: spawn**) also has `nanyx run` for
  the file and `nanyx test` for its package.

From the language server: errors and warnings as you type, hover, completion, signature help, go to definition and
to the type's definition, find references, rename, code actions, formatting, the document's symbols, call hierarchy,
folding, and the types of definitions as inlay hints.

What the VS Code extension adds on top of the server, its debugger, test explorer, live mode, info view and library
view, isn't in Zed.

# Settings

Zed's settings for the server are under `lsp.nanyx`. `binary.path` runs a `nanyx` other than the one on `PATH`, such
as a build of your own, and `binary.arguments` replaces the arguments it is started with:

```json
{
  "lsp": {
    "nanyx": {
      "binary": {
        "path": "/home/ada/nanyx/compiler/Nanyx.Compiler.Cli/bin/Debug/net10.0/nanyx",
        "arguments": ["lsp", "--top-level-type-hints", "inlay", "--ascii"]
      }
    }
  }
}
```

The extension starts `nanyx lsp --top-level-type-hints inlay`, since Zed shows inlay hints and not the code lenses that
VS Code shows a top-level def's type in. Zed draws inlay hints only once they are on: set `"inlay_hints": { "enabled":
true }`, or toggle them with **editor: toggle inlay hints**. The options `nanyx lsp` takes are on
[The nanyx command](./command-line#editors).

The server also sends semantic tokens, which Zed reads with `"semantic_tokens": "combined"` in its settings, to colour
on top of the grammar's colours, from what the compiler knows of each name.
