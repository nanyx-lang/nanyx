---
title: "Playground"
description: "Write Nanyx, run it and share it in the browser, with nothing to install"
order: 5
---

The [playground](/playground) runs Nanyx in your browser: an editor, a Run button, the program's output, and a link
that shares what you wrote. The compiler runs in the page, so nothing is sent to a server, and once the page has
loaded it works offline.

# Writing and running

Write a program in the editor and press **Run**, or Ctrl+Enter (⌘+Enter on a Mac). The page compiles it and runs it,
and **Stop** takes Run's place while it runs, to end a program that doesn't finish. The page downloads the compiler,
about 5.5 MB, when it opens, and says "Loading the compiler…" until it is ready.

A program is a script, as `nanyx run` runs a single file, but under the playground's host, `nanyx.playground.host`, rather
than the console's ([Hosts](../advanced/hosts)). It has `Console`, `Random`, `Clock` and `Async`, so a program can
start [tasks](../advanced/async) and sleep, and nothing else, so a program that needs `FileSystem`, HTTP or `Env` is a
compile error naming the host. A program can use the standard
library, and the packages the compiler ships, but no package from the index. `Random` is seeded afresh for each run.

As you type, the editor underlines what the compiler finds wrong, an error in red and a warning in yellow; hover over
it to see the error's code and message. A program that turns on the [official linter](./official-linter),
`::linter nanyx.lint`, gets its warnings there too, and before its output when it runs. **WebAssembly**, in the toolbar, shows the WebAssembly text the program compiles
to in the output's place, following the code as you change it, until you press it again.

The page keeps what you write in the browser's storage, so reloading it loses nothing.

# Several files

A program can be a [package](../getting-started/files-and-projects) of several files: a manifest and its source files
under `src/`, as `nanyx new` makes one. Its files are listed beside the editor, the manifest first; click one to open
it. **Rename** and **Delete**, under the list, act on the file open. **+ File**, beside Share, adds a file, asking for
its path, such as `src/shapes.nyx`. On a program of one file it makes the program a package first, after asking: it adds
a manifest, `playground.nyxp`, and moves your code to `src/main.nyx`, with the statements at its top as the package's
`@entry`.

A package runs as `nanyx run` runs one, but under the playground's host, whatever host its manifest names. Its errors
name the file they are in, and clicking the name opens it; the editor underlines those in the file open, and a red dot
in the list marks each other file with an error.

# The output

The output pane shows what happened in order, as a terminal does:

- what the program prints, as it prints it, and what it writes to standard error in the error colour;
- each `dbg` on a line of its own, dimmed, after its place (`[main.nyx:3]`);
- how the program ended, as `nanyx run` shows it: a crash's message, or `exited with 2`, and nothing when it ran to its
  end; `stopped` when you stopped it;
- a program that doesn't compile shows its errors instead, each code linked to its section of
  [Compiler errors](./errors), and in a package, each starting with the file it is in.

When the program reads a line, an input line appears at the bottom of the pane. Enter gives the program the line, which
stays in the output, and Ctrl+D ends the input, so that the program's next `readLine` gives `#endOfInput`.

Each run's output stays, under a divider with its number and time, so you can compare one run with the last. **Clear**
empties the pane.

# Examples

The **Examples** menu holds every example in the [language tour](../tour/variables) that is a whole program, grouped by
its page, and after them the programs in the repository's `examples` directory, grouped as the
[Examples](../examples/all-examples) page groups them, the console version of the [Nim demo](../deep-dives/demos#the-nim-demo)'s game among
them, and its packages. Choosing one
replaces the editor's code, after asking if you have changed it. An example the playground can't run is marked
"read-only" in the menu, and opens as code to read, with why it can't run in Run's place: it runs under another host,
uses what only the [console host](../advanced/hosts) gives a program, such as files or its arguments, or depends on a
package from the index. A package opens with all its files.

Every example on the docs' pages that is a whole program, the tour's and the others', has **Open in the playground**
under it, which opens it here, as edited; one that prints something can also be run where it is, with **Run**: click
its code to edit it, and **Reset** puts it back. A page loads the compiler on the first Run on it. An example that only
defines things, with no code at its top level that runs, has only the link, as running it would print nothing; so has an
example that reads input, since a docs page can't give a program input. An example that needs another host than the
playground's has neither: one that names a host with `::host`, or uses what only the
[console host](../advanced/hosts) gives a program, such as its arguments (`args`), files or HTTP. Nor has one that
depends on a package from the index, such as `nanyx.json`, which the playground can't download. The
[error reference](./errors)'s examples have neither either: each shows an error.

The docs' examples use strings without importing `nanyx/string`, so the playground adds an import of it to them, as the
tests that run them do: `import nanyx/text`, the module's old name, which the release the playground runs knows.

# Sharing

**Share** copies a link to the program, every file of it. The code is in the link itself, compressed, after the `#`, so
it is stored nowhere else and never sent to the site. Opening a link shows the code but doesn't run it until you press Run, so
a link can't start a program you haven't seen.

# Browsers

The playground runs in a recent Chrome, Edge or Firefox, and in Safari 18.2 or later: compiled programs use WebAssembly
tail calls, which older browsers don't have, and the page says so in one of them. On a narrow window, such as a phone's,
the output is under the editor. The divider between them can be dragged, or moved with the arrow keys.

The page names the compiler release it runs, at the right of its toolbar, with a link to the release's notes.
