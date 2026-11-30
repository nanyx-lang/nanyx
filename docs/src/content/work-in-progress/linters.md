---
title: "Linters: compiler design"
description: "What is still open about linters written in Nanyx: fixes from the command line, and questions to decide"
order: 29
---

Every linter is a Nanyx package, the official one, `nanyx.lint`, among them, and the compiler keeps only the linter host:
how they run is on [Linters](../deep-dives/linters) and [Lint builds](../deep-dives/lint-builds) in Deep dives. Moving
the official linter out of the compiler's F# into its package is done
([#1343](https://github.com/nanyx-lang/nanyx/issues/1343)), and so is the playground's running linter packages on the
browser's WebAssembly engine ([Lint builds](../deep-dives/lint-builds#in-the-browser),
[#3183](https://github.com/nanyx-lang/nanyx/issues/3183)). This page is what is left: fixes from the command line, and
the [open questions](#open-questions), which are the maintainer's to decide.

# Fixes from the command line

A linter's fix is a list of text edits, which the editor offers as a quick fix. `nanyx check --fix`, applying them from
the command line, is decided and not built yet ([#3037](https://github.com/nanyx-lang/nanyx/issues/3037)).

# Open questions

- **Code with errors.** Linters look only at a module that type-checked, so in the editor a linter's diagnostics
  disappear while the file has a type error. A module with errors is typed all the same, with what did check
  ([Deferred errors](../tour/error-handling#deferred-errors)), so linters could run on it, where a type that didn't check is
  `#unknown`.
- **More than one module.** A linter sees one module at a time, so `unconstructibleType` reports a type another module
  of the package gives out. A whole-package entry point, for rules such as "exported but never used", could come later
  beside `lint`.
- **Settings.** A linter's `settings` hold only `rules` today. Whether a linter can take settings of its own, checked
  against a record type it exports, is [#2746](https://github.com/nanyx-lang/nanyx/issues/2746).
- **Desugared constructs.** Constructs the compiler desugars before checking, such as a `for` loop, reach a linter as the
  calls they are desugared to. Whether they get nodes of their own in `nanyx.analysis`'s syntax tree is open.
