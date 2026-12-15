---
title: "A warm compiler process"
description: "Keeping a compiler process running between nanyx commands, so that check, build and test skip starting up"
order: 45
---

Every `nanyx` command starts a fresh .NET process, and a fresh process is slow: the JIT tiers up again, types are
initialised again, and the caches start empty, the checked library's modules, the checked packages and the modules
`checkedSourceFiles` keeps ([#3331](https://github.com/nanyx-lang/nanyx/issues/3331)). `nanyx test --watch` already shows
what a process that stays up saves:

| `nanyx test` in examples/tidy, 4-core VM | Fresh process | Warm (`--watch`, a file touched) |
| --- | --- | --- |
| Total | 5.3 s | 1.8 s |
| WebAssembly backend | 2.3 s | 1.3 s |

In a fresh process, reading the manifest, the lock file and the dependencies takes 1.4 s and checking the package 1.4 s;
warm, both are mostly cached.

This page plans a compile server that gives every command the warm column, as Gradle's daemon, sbt's server and
`dotnet build-server` do for theirs.

## How it works

`nanyx` stays one binary. A command that can run warm doesn't run itself: it connects to a server, a `nanyx` process
started in the background, sends it the command, and copies what comes back to its own streams until the server says
the command has ended and with which exit code. The server runs the command in its own process, as the Wasm tests
already do, with a `Shell` (`Shell.cs`) made for the request.

- **The socket.** A Unix domain socket, which .NET opens on Windows 10 and later as well as on Linux and macOS
  (`UnixDomainSocketEndPoint`), in a directory only the user can read: `$XDG_RUNTIME_DIR/nanyx` or `~/.nanyx/server`,
  `%LOCALAPPDATA%\nanyx\server` on Windows. Its name holds the compiler's version and a hash of its binary's path, so
  two installed compilers, or a build of the repository and a release, never share a server.
- **Starting.** When the socket isn't there, or refuses, `nanyx` starts `nanyx server` detached, runs the command
  itself this once, as it does now, and the next command finds the server. Nothing waits for the server to start.
- **The request.** The arguments as given, the current directory, the environment variables the compiler reads
  (`NANYX_CACHE`, `NANYX_INDEX`, `NANYX_PACKAGES`, `GITHUB_TOKEN`, `NO_COLOR`), and the terminal: whether stdout and
  stderr are terminals, the window's size, and whether it takes colour and box drawing.
- **The reply.** Frames of stdout and stderr in the order written, so that a test's output and the CLI's lines stay
  in order, then the exit code. Ctrl+C in the client sends a frame that cancels the command's `Shell.Stop`.
- **One command at a time.** The server runs one command and queues the next, so that no two commands race on the
  package cache or a build's output directory. A second command that arrives while one runs waits, and says so on
  stderr after a second.

## Which commands

`check`, `build` and `test` first, without `--watch`, `--debug` or `--list`: they read no input and their only
terminal state is the progress line, which the request carries. `run` follows once a program's standard input can be
forwarded, as a stream of frames the other way, and `format` and `lint` after it. `nanyx lsp`, `--watch` and
`--debug` keep their own process: they already stay up, or talk to an editor.

## Staying correct

The caches already check what they keep against the files they read: `checkedSourceFiles` keeps a module with the files
its check read and checks it again when one changed, and the package store reads the lock file and the cache as they
are. What the server must add:

- **Its own binary.** A server whose binary has changed since it started, as `dotnet build` does to a repository's
  build, stops after the command it is running and the client starts a new one. The socket's name already keeps a
  different version apart.
- **The environment.** The variables above come from the request, not the server's process: the code that reads them
  reads them from the `Shell`.
- **A command that crashes.** An unhandled exception ends the command with the exit code a fresh process would give,
  and the server, whose caches may be half-written, exits after it.

## Lifetime and memory

The server exits when it has been idle for 3 hours, as Gradle's does, and after a command when its working set is
over 2 GB, since a compile's peak is kept by the server GC. `nanyx server stop` stops it, and `nanyx server status`
says whether one is running, its version, how long it has been up and its memory.

## When it isn't used

- `--no-server` on a command, or `NANYX_SERVER=0`, runs it in its own process, as now.
- When `CI` is set, as GitHub Actions and most CI services set it, no server is started: a CI job runs a command or
  two, and a process left behind outlives the job's step.
- The playground and the browser host run the compiler in the browser, with no process to keep.
- The Wasm tests run commands in their own process already.

## Building it

1. Move the terminal and environment reads behind `Shell`: `Terminal.IsTerminal`, the window size and colour,
   `CompileProgress` and `RunBox` read the shell's terminal, and the five environment variables come from the
   shell. No behaviour changes; the Wasm tests can then give a terminal.
2. `nanyx server` and the client for `check`, `build` and `test`, on by default, with `--no-server`, the `CI` rule and
   `server stop`/`status`. The command-line page documents it.
3. `run`, with standard input forwarded.

## Open questions

- Should the language server, when VS Code runs one for the workspace, be the server, so that an editor and a terminal
  share one set of caches? It runs the same compiler, but its lifetime belongs to the editor, and its caches hold
  unsaved edits.
- Should a command the server runs be told it is warm, so that `--timings` can say so?
