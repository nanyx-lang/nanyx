---
title: "A warm compiler process"
description: "What the compile server, which keeps the compiler warm between nanyx commands, doesn't do yet"
order: 45
---

`nanyx check`, `build` and `test` run in a compile server that stays up between commands
([#3331](https://github.com/nanyx-lang/nanyx/issues/3331)): how to use it is in
[The compile server](../standard-tools/command-line#the-compile-server), and how it works in
[The compile server](../deep-dives/command-line#the-compile-server) in Deep dives. In examples/tidy on a 4-core VM,
`nanyx test` takes 2.3 s in the server and 9.3 s in a process of its own, with a build of the repository that isn't
ReadyToRun; a release, which is, takes about 5.3 s in its own process.

## Still to do

- **The rest of `nanyx run`.** A plain run is built in the server and run by the client
  ([The compile server](../deep-dives/command-line#the-compile-server)). A served program is still built twice, once
  in the server, which then declines it, and once in the client: the server could hand over what serving needs. A run
  with `--debug`, `--record`, `--profile`, `--dbg-to` or `--memory` reads the typed module beside the program and never
  asks the server. And a `run`'s messages are held until the build ends, so a long build shows no progress. `format`
  and `lint` could follow; they are quick already.
- **Caching more of the backend.** Lowering, inlining and emitting are kept per function between compiles. What is still
  done afresh in a warm build of examples/tidy is mostly building what lowering reads (lambda lifting, the type
  checker's tables), and reference counting, which infers ownership over the whole module at once. A build with no
  edit since the last does none of it (`LastBuild.fs`).
- **Checking less of what changed.** A warm `nanyx test` checks only the files that changed and those that import them,
  but each of those whole: after an edit to `tidy.nyx` in examples/tidy, it, `main.nyx` and `tests.nyx` are checked
  again, about 0.3 s. Checking a file that imports a changed one only where the change reaches it, and giving the
  nodes it didn't change the ids they had, would let their lowering be cached too. In examples/thaw, an edit to
  `units.nyx` checks its three importers again, 0.5 s of a 1.8 s build, though nothing they read of it changed. What
  stands in the way of leaving them alone:
  - A module's check holds more than its own: copies of the definitions of the modules it imports, renamed for the
    backend (`CheckedModule.Inlined`), which change with any of their bodies. So an importer can keep what was
    inferred of its own items, but what it links in from its imports has to be made again: `Compiler.checkModule`
    would be split into merging the imports, inferring the module's own items, and putting the two together, with
    the last redone from a kept second and a fresh first.
  - Ids are counters of the process (`NodeId.next`, `SymbolId.next`), so a module checked again has new ones
    throughout, and what an importer kept refers to the old: the symbols its references name, and the nodes of
    anything it copied, such as a parameter's default. The parser, the desugaring passes and inference all give ids
    out, so a definition whose text didn't change would have to be given the ids it had by each of them.
  - Whether an importer can be kept is a question of whether what merging its imports gives inference is the same
    but for places in the source, which move with every edit above them.
- **The first command in a new server is cold.** The server could check the prelude and the standard library's
  modules once it has started, before its first request comes.
- **Stopping a compile.** When its client goes away, a command is told to stop through the shell's `Stop` token, which
  ends a test run, but a compile doesn't take it: it runs to its end, and one still going after 30 seconds ends the
  server. A compile that took the token between phases or files could stop sooner, and the server would never need to
  exit for it.
- **A second command waits.** Two terminals' commands are run one after the other, silently. The second could say it is
  waiting, or a second server could take it.

## Open questions

- Should the language server, when VS Code runs one for the workspace, be the server, so that an editor and a terminal
  share one set of caches? It runs the same compiler, but its lifetime belongs to the editor, and its caches hold
  unsaved edits.
- Should a command that runs in the server say so, as `--timings` could?
