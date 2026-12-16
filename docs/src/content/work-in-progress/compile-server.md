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

- **`nanyx run`.** A program's standard input has to be forwarded from the client, as a stream of frames the other
  way, and its Ctrl+C handling (`RunProgram.cs` uses `Console.CancelKeyPress`) moved to the shell's `Stop`. `format`
  and `lint` could follow; they are quick already.
- **Caching more of the backend.** Lowering, inlining and emitting are kept per function between compiles. What is still
  done afresh in a warm build of examples/tidy is mostly building what lowering reads (lambda lifting, the type
  checker's tables), and reference counting, which infers ownership over the whole module at once. A build with no
  edit since the last does none of it (`LastBuild.fs`).
- **Checking less of what changed.** A warm `nanyx test` checks only the files that changed and those that import them,
  but each of those whole: after an edit to `tidy.nyx` in examples/tidy, it, `main.nyx` and `tests.nyx` are checked
  again, about 0.3 s. Checking a file that imports a changed one only where the change reaches it, and giving the
  nodes it didn't change the ids they had, would let their lowering be cached too.
- **The first command in a new server is cold.** The server could check the prelude and the standard library's
  modules once it has started, before its first request comes.
- **Stopping a command without stopping the server.** Ctrl+C in the client ends the server, since a command can't be
  stopped from outside; a command that took the shell's `Stop` token throughout could be stopped and the server kept.
- **A second command waits.** Two terminals' commands are run one after the other, silently. The second could say it is
  waiting, or a second server could take it.

## Open questions

- Should the language server, when VS Code runs one for the workspace, be the server, so that an editor and a terminal
  share one set of caches? It runs the same compiler, but its lifetime belongs to the editor, and its caches hold
  unsaved edits.
- Should a command that runs in the server say so, as `--timings` could?
