---
title: "The nanyx command"
description: "Every command and option of the nanyx CLI: running, checking, building, formatting and managing packages"
order: 0
---

`nanyx` is one program that compiles, runs and formats Nanyx code, manages packages, searches the standard library
and is the language server for editors. `nanyx --help` lists its commands, and `nanyx <command> --help` describes one.

```text
nanyx run [--check-memory | --memory | --profile <file> | --debug [--dap-port <port> [--dap-port-file <file>]] [--step <file>] | --record <file> | --replay <file> [--live]] [--timings] [--host <host>] [--dbg-to <file> [--show-values]] [--files-in-memory] [--watch [--no-replay]] [--no-server] [--fresh] [<file.nyx | package>] [--] [<arguments>]
nanyx check [--timings] [--host <host>] [--no-server] [--fresh] [<file.nyx | package>]
nanyx build [--out <path>] [--release] [--core] [--native] [--wat] [--locked] [--timings] [--host <host>] [--no-server] [--fresh] [<package>]
nanyx wasm <file.nyx> [--out <path>] [--release] [--wat]
nanyx format [--check | --write] [<files or directories>]
nanyx format [--check] --stdin
nanyx new <name> [--host <host>] [<directory>]
nanyx migrate [<file.nyx | directory>] [--name <name>]
nanyx pull [<package> | <file.nyx>]
nanyx install <package> [--path <directory> | --version <version>]
nanyx pack [--out <directory>] [<package>]
nanyx bump [<package>]
nanyx api-check <older.nyxpkg> <newer.nyxpkg>
nanyx publish [<package>]
nanyx unlist <package> <version>
nanyx manifest --json [<package>]
nanyx traces list [<module.def>] [--format json]
nanyx traces pin <trace> | unpin <trace>
nanyx traces replay <trace> [--dbg-to <file> | --format json]
nanyx search <query>
nanyx lsp [<options>]
nanyx server start | stop | status
nanyx hello [--timings]
nanyx --version
```

A _package_ here is a package's directory or its `.nyxp` manifest. Where a command takes one and you give none, it
uses the package the current directory is in: the manifest in that directory or the nearest directory above it. A
path that ends in `.nyx` is a script, run or checked on its own (see [Files and projects](../getting-started/files-and-projects)).

A [project](../tour/packages#projects)'s directory, one with a `.nyxproj` and no `.nyxp`, or its `.nyxproj` file, can
be given in place of a package. `nanyx check`, `nanyx build`, `nanyx test` and `nanyx pull` then work on each of its
packages in turn, each after those of them it depends on, and end by saying how many they did or which failed; an
option for one package's output, `nanyx build --out` or `--host`, or `nanyx test --format json`, `--list`, `--debug`,
`--dbg-to` or `--replay`, is refused there. `nanyx test --coverage` and `--impacted` work on each package, each keeping
its own coverage, so `--impacted` runs the tests a change reaches in each. `nanyx run` runs the package the project's
`run` names, and says so when it names none.

# Running and checking code

## `nanyx run`

`nanyx run` compiles a program and runs it. Given a `.nyx` file, it runs the file as a script; given a package, or
nothing, it checks every source file the manifest's `sources` select and runs the package's `@entry`. A file with tests
and no program runs its tests, as [`nanyx test`](#nanyx-test) of it does: a test file, one the manifest's `tests`
selects, and a script with no statements and no `@entry`. An option only a program takes, such as `--debug` or a
program's argument, is then refused. A script with a program runs the program, and leaves its tests to `nanyx test`.
A script with no statements, no `@entry` and no tests has nothing to run: `nanyx run` says so, naming the ways to give
it a program or tests, starting with `@entry` for a def named `main`, and exits 0, as `nanyx test` of a file with no tests
does.

```bash
nanyx run hello.nyx     # a script
nanyx run               # the package the current directory is in
nanyx run ../greeter    # the package in that directory
```

The program's output is the only thing written to standard output. The compiler's diagnostics go to standard error,
and `run` shows only errors and warnings: info and hint diagnostics are for code you are working on, so
[`nanyx check`](#nanyx-check) and the editor show them.

What follows the file or package is the program's own: `nanyx run tool.nyx a b` passes `a` and `b`, which the program
reads with `args()` from [`Env`](../stdlib/env). To pass arguments to the package in the current directory, name it:
`nanyx run . a b`. An argument that starts with `-` would be read as one of `run`'s options, so put `--` before the
program's arguments: `nanyx run tool.nyx -- -v --all` passes `-v` and `--all`. Everything after the first `--` goes
to the program as it is, a second `--` included. The program also sees the process's environment variables, through
`variable`, and when it calls `exit(code)`, `run` exits with that code.

Under the console host, the program reads and writes files through [`FileSystem`](../stdlib/filesystem), in the
current directory and the directories in it, and nowhere else unless `--allow-dir` gives it others: a path
outside them is `#permissionDenied`, whichever user runs it.

`run` is a debug build: a program with type or name errors still runs, and reports each error if it reaches it (see
[Deferred errors](../tour/error-handling#deferred-errors)). An error that can't be deferred, such as a syntax error,
stops it before the program starts.

A program that crashes, reaches a deferred error or stops at a runtime error, such as division by zero, writes why to
standard error with the stack under it: each function it was in, with the file and line it had reached, innermost
first (see [Crash stacks](../deep-dives/crash-stacks)). It exits with 1.

A package runs under the host its manifest's `host` names. A package without a `host` is a library, which can't be
run. A script runs under the console host, `nanyx.cli.host`, unless a `::host` directive names another. A source file of
a package, `nanyx run src/main.nyx`, as the editor's Run button runs it, runs as part of its package: under its host,
with its settings, keeping its traces in the package's `.nanyx/traces`.

A program whose host answers HTTP requests, as the HTTP host `nanyx.http.host` does, is served rather than run once: `run`
listens on `http://localhost:<port>/`, the port the host's `port` setting gives (3000 by default), says so on standard
error, and answers each request with a fresh instance of the program until Ctrl+C. A request whose handler stops the
program is answered with a 500, and the reason is written to standard error. See the
[HTTP server walkthrough](../walkthroughs/http-server).

A package whose program runs in a web page, as one under the browser host `nanyx.browser.host` does, is built as
[`nanyx build`](#nanyx-build) builds it and its `out/` served: `run` listens on `http://localhost:<port>/`, the port of
the host's `port` setting (3000 by default), says so on standard error, and serves the page with the headers that make
it cross-origin isolated until Ctrl+C. Each time a source file or the manifest changes, it builds the program again and
the page reloads itself; a build that fails says why on standard error, and the page keeps the last one. A change to a
file of the package's `static/` directory is copied beside the page with no build: a stylesheet restyles the page
where it is, and any other file reloads it ([Styling an app](./hosts#styling-an-app)). Options that
change how `nanyx` runs a program, such as `--debug`, `--check-memory` or `--record`, are refused for such a package
([The browser host](./hosts#the-browser-host)).

| Option | What it does |
|--------|--------------|
| `--host <host>` | Runs the package's `@entry` under another host, in place of its manifest's: a host package the compiler ships, `--host nanyx.cli.host`, or the directory of one, `--host ../acme.host`. A host the compiler doesn't ship, or a directory whose manifest doesn't declare a host, is an error. A script names its host with `::host`, so `--host` with a `.nyx` file is an error. |
| `--allow-dir <directory>` | Lets the program read and write `<directory>`, and what is in it, as well as the current directory. The program reaches it by its absolute path: `nanyx run --allow-dir ../data tool.nyx`, run in `/home/ada/tool`, lets `tool.nyx` read `path.of("/home/ada/data/input.txt")`. Give it once for each directory: `--allow-dir ../data --allow-dir ../out`. A directory that isn't there is an error. |
| `--check-memory` | Checks the program's memory as it runs: it stops with exit code 70 at a block freed twice or an object used after it was freed, and fails with exit code 1 if the program finishes with memory it never freed. |
| `--memory` | Checks the program's memory as `--check-memory` does, and once the program stops, however it stops, writes a report to standard error (see below). |
| `--files-in-memory` | Runs the program with its files in memory, over the real ones: it reads a real file until it writes, appends to or deletes it, and then what it left; a directory's listing has what it made and not what it deleted; and nothing it does reaches the disk (see [`filesystem.overlay`](../stdlib/filesystem)). The program is built from its host's root for this, the console host's `cli.host.memory` ([Writing a host](./hosts#writing-a-host)), and a program built without the flag is unchanged. A host with no such root is an error. The editor's live mode runs a program so. |
| `--profile <file>` | Samples the run with Wasmtime's guest profiler, every 10 ms, and writes the profile to `<file>` in the Firefox profiler's format, to open at [profiler.firefox.com](https://profiler.firefox.com). Its functions have the names the program gives them, and the file and line each is defined on. A sample is taken only where a function starts or a loop goes round, so a small function called very often looks slower than it is: time a change rather than trust its share. The run is of the code `run` always runs, which has no [debug probes](../deep-dives/debug-probes). It can't be given with `--check-memory` or `--memory`, nor for a program that is served. |
| `--dbg-to <file>` | Writes each [`dbg`](../stdlib/console#dbg) the program reaches to `<file>`, made anew, and none to standard error: one JSON object a line, written as it is reached, with its `kind`, `dbg`, its `file`, a full path, its `line` and `column`, from 1, its `value` as `dbg` writes it, and its `seq`, counted from 0. It is for an editor, which reads the file as it grows and shows each value where its `dbg` is written, as the [VS Code extension](./vs-code-extension#dbg-values) does. A served program writes its `dbg`s to its log, with the request, whether or not it is given. |
| `--debug` | Runs the program under the [debugger](./debugger): built with debug probes, it speaks the Debug Adapter Protocol on standard input and output, for an editor such as VS Code, which stops it at breakpoints, steps it and shows its stack and variables. What the program writes goes to the editor, and its input is empty. It can't be given with `--profile`, `--check-memory`, `--memory` or `--dbg-to`, and it can be given with `--record` or `--replay` ([A recorded run](./debugger#a-recorded-run)). A program that is served is served under the debugger, each request a thread, answered one at a time ([A served program](./debugger#a-served-program)). |
| `--dap-port <port>` | With `--debug`, speaks the protocol on that port of 127.0.0.1 instead of standard input and output, for one editor to connect to, and gives the program this process's standard streams, so that run in a terminal, it reads and writes there (see [In a terminal](./debugger#in-a-terminal)). 0 has the system choose the port, which is written to standard error. A port out of range, or the flag without `--debug`, is an error. |
| `--dap-port-file <file>` | With `--dap-port`, writes the port the debugger listens on to `<file>` too, whole, for the editor that started it, or, if the debugger doesn't start, as when the program doesn't build, `error: ` and the first error, for the editor to show. |
| `--step <file>` | With `--debug`, for a browser app's package, debugs one step of its timeline, in `<file>`, which the editor's Timeline view writes, rather than serving the app: its `update` runs once, on the model before the step and its message, with its effects answered from what the step recorded, and the session can step backwards in it ([A browser app's update](./debugger#a-browser-apps-update)). Without `--debug`, or for a script or a program that doesn't run in a page, it is an error. |
| `--record <file>` | Records the run to `<file>`: everything the program reads from outside, its arguments, environment variables, files, the time, random numbers and HTTP responses, so that `--replay` runs it again exactly ([Recording and replay](./recording)). The recording holds everything read, in full, which the command says when it starts. With `--debug`, the debugger records the run it debugs ([A recorded run](./debugger#a-recorded-run)). It can't be given with `--profile`, `--check-memory`, `--memory` or `--dbg-to`, nor for a program that is served. |
| `--replay <file>` | Runs the program again from the recording in `<file>`, made by `--record` of the same program on this compiler: each read is answered from it, whatever the files, the environment and the clock hold now, and the program stops where it asks for something the recording doesn't hold. It writes what the recorded run wrote to standard output and standard error, and nothing else reaches outside. With `--debug`, the debugger runs the replay, as often as you like. The same flags can't be given with it as with `--record`. For a browser app, `<file>` is a timeline saved from its page, which the page opens, replaying its messages and pausing at the last step ([Saving a timeline](./hosts#saving-a-timeline)). |
| `--live` | With `--replay`, goes on live where the program asks for something the recording doesn't hold, or the recording ends, rather than stopping: from that call on, each read is made for real, with the state the replay reached, and where it went live is written to standard error, with the program's stack there. The program may have changed since the recording was made ([Going on live](./recording#going-on-live)). Without `--replay`, or with `--debug`, it is an error. |
| `--no-traces` | For a served program, keeps no trace of its requests (see below). |
| `--show-values` | With `--dbg-to`, writes to its file each value the program's own code binds or gives too, a line whose `kind` is `value`: each `def` that isn't a function, at the `def`, or at the value of one at the top level; each statement whose value isn't `()`, a block's last among them and a script's top-level ones; and the body of a lambda that isn't a block. A value of a type `dbg` couldn't write is written by its type, `<value of MArray(int)>`, and a sequence always is, `<sequence of int>`, so that writing it never runs it. Only the code of the script, or of the package's own files, is shown, not the library's. Before the program runs, it writes a line whose `kind` is `function` for each function of those files, a top-level def's, a local one's or a lambda, with where it starts and ends, `line`, `column`, `endLine` and `endColumn`, from 1, the end just after its last character, and the `name` of the def it is the value of, if it is one; as the program runs, a line whose `kind` is `entered`, with no `value`, the first time it enters each, where it starts. So a tool knows which functions ran, though one that ran may have shown no value. It is how the editor's [live mode](./vs-code-extension#live-mode) shows every value, and fades what didn't run, and without `--dbg-to` it is an error. |
| `--watch` | Runs the program, and again each time a source file or the manifest of the script's directory, the package or one of its local dependencies changes, once the writes have stopped for 40 ms, in the same process, until Ctrl+C. A run still going is stopped first, but a served program's: under the HTTP host, the new build is swapped in under the server's listener, which goes on listening, and the project's pinned traces are replayed through it ([Reloading a server](./hosts#reloading-a-server)). A line on standard error marks each run off: what started it (`[watch] Run 2: src/main.nyx changed`), and how it ended and how long it took. A build with errors says so and waits for the next change. A run's input is empty, as it is at its end at once, and each run of `--files-in-memory` starts again from the real files. A program that runs once is recorded as it runs, in memory, and the next run, of the changed program, is given what the last one read, its input, files, HTTP responses and the clock, going on live where the new code asks for something the recording doesn't have, or the recording ends ([Going on live](./recording#going-on-live)); what the program writes isn't checked. A line says what that cost: `[watch] Replayed 12 recorded calls of the last run`, and where it went live, with why and the stack there. A program a recording can't hold runs afresh. It can be given with `--dbg-to`, `--show-values` and `--files-in-memory`, as the editor's live mode gives them, but not with `--debug`, `--profile`, `--check-memory`, `--memory`, `--record`, `--replay` or `--live`. The process stays warm, so a run after the first is spared the second or so a new `nanyx` takes to start. |
| `--no-replay` | With `--watch`, starts each run afresh, reading its inputs as they are now, rather than giving it what the last run read: for a program whose run is long, which a replay would take as long to run again. Without `--watch` it is an error. |
| `--no-server` | Builds the program in its own process rather than the [compile server](#the-compile-server). |
| `--fresh` | Builds the program afresh rather than run the one kept from its last run ([Commands that build nothing](#commands-that-build-nothing)). |
| `--timings` | Writes how long each module took to check (see [Timings](#timings)). |

The report of `--memory` says how many blocks of memory the program allocated and freed, how many were still in use
when it stopped, how many objects it built in the memory of one it had finished with rather than allocating (see
[Reference counting](../deep-dives/reference-counting)), how many bytes it allocated in all, the most it had in use
at once, and the highest address its heap reached, with the memory's size in 64 KiB pages:

```text
Memory
  allocations        1,618
  frees              1,618
  live at exit       0
  reused in place    392
  bytes allocated    31,408
  peak live bytes    824
  peak heap          9,260 bytes (1 page)
```

A program that is served, as one under the [HTTP host](./hosts#the-http-host) is, keeps a trace of each
request it answers in the project's `.nanyx/traces` ([`nanyx traces`](#nanyx-traces)), under its package's root when
it is a package's, however it was run: the request, in full, and what
its handler read, to be shown and replayed in the editor. They are kept under the program's entry, the handler every
request goes to, so only its newest 20 requests are kept in all: pin one to keep it. `nanyx run` says so once when it
starts serving, since a request may hold secrets, such as a token in a header. `--no-traces` keeps none, and neither
does a run where the `CI` environment variable is `true`, nor one with `--debug`, `--record` or `--replay`. A program
`nanyx build` writes never keeps traces.

### Commands that build nothing

A plain `nanyx run`, of a script or a package's program, keeps the program it built, in the package cache's `.runs`,
with the text of every file the build read. The next run of it reads those files again, and if each reads the same,
runs the kept program and compiles nothing: it starts in a fraction of a second, with or without the
[compile server](#the-compile-server). Anything else builds it again, and keeps that: a change to a file the build
read, a source file or manifest added to or taken from the package or a local package it depends on, a change to its
`nanyx.lock`, a manifest that appears in a directory above it, another compiler, or other options.

`nanyx test`, `nanyx check` and `nanyx build` do the same. A test run keeps its test build, and the next runs the
tests from it: every test still runs, with a new seed, and `--filter`, `--test`, `--module` and `--seed` choose among
them as ever. A check keeps what it wrote, and the next writes it again. A build does too, and the next leaves its
output alone, if every file in the output's directory is as the build left it; a package's `static` files count among
what it read.

Only a build that said nothing is kept, since what was kept would not say it again: one with a warning or a linter's
finding is built each time. Nor is a program that is served or runs in a web page kept, or a run given an option
that watches the program, such as `--debug`, `--record`, `--profile`, `--dbg-to` or `--memory`, or `--watch`; nor a
test run with `--coverage`, `--impacted`, `--debug`, `--list` or `--stdlib`, a build under a host the compiler doesn't
ship or of a server with a client, or anything a project does for all its packages at once. `--timings` builds, so
that there is something to time, and `--fresh` builds whatever is kept.

## `nanyx check`

`nanyx check` checks a script, or every source file of a package, and writes nothing but the package's lockfile, which it brings up to date first, as `build` and `run` do. Unlike `run`, it fails on any
error, including one a debug build would defer, and it shows every diagnostic, info and hints included. A test file,
which the manifest's `tests` selects, is checked as `nanyx test` compiles it, and so is every file of a
[test package](../tour/packages#test-packages).

For a script, it also prints the type of each top-level definition the file declares, in the order they are written,
as hover in the editor writes them, with type variables `a`, `b`, …:

```text
Phase: Typed
No diagnostics.
Types:
greet : string -> string
twice : [ToString(a)] a -> string
```

For a package, it prints the diagnostics and then `Checked greeter (3 files).`. A file that belongs to a package is
checked as part of its package. If the package's manifest has errors, `check` reports them, at the manifest, and
nothing else.

`check` takes `--timings` and `--host`, as `run` does, `--no-server`, which runs it in its own process rather than
the [compile server](#the-compile-server), and `--fresh`, which checks afresh rather than write what the last check
wrote ([Commands that build nothing](#commands-that-build-nothing)).

## `nanyx build`

`nanyx build` checks every source file of a package, with the linters its manifest turns on, and writes the program
of its `@entry` as a WebAssembly module, to `out/<package name>.wasm` beside the manifest: the binary format, which
browsers, Wasmtime and other WebAssembly runtimes load. A package with no `@entry` is only checked, unless its
modules mark defs [`@component`](../tour/attributes#component) and its host has a component root: then it is a library
component, which exports them and has no `run`.

A program whose host has a component root, as the console host does, is written as a WASI 0.3 component, which
`wasmtime run` or any runtime that implements WASI 0.3 runs ([Hosts](./hosts#built-as-a-component)).
`--core` writes a core module instead, which only `nanyx` runs. A program with functions marked
[`@component`](../tour/attributes#component) exports them from its component, one with defs marked
[`@import`](../tour/attributes#import) imports those, and its WIT, which another language's bindings are generated
from, is written to `out/wit` beside it
([Components](../deep-dives/components#a-programs-own-exports)).

A program whose host ships a runner, the files that run a program built for it, such as a web page and its scripts, has
the runner's files written beside the module, with `program.json`, which names the module and gives the host's settings,
and then the files of the package's `static/` directory, such as a web page's stylesheets
([Writing a host](./hosts#writing-a-host)).

When the manifest asks for something `nanyx.lock` doesn't lock (a new dependency, or a requirement that no longer
accepts the version locked), `nanyx build` and `nanyx run` choose versions again and download them first, as
[`nanyx pull`](#nanyx-pull) does, saying on stderr what they lock.

| Option | What it does |
|--------|--------------|
| `--out <path>`, `-o <path>` | Writes the program to another file, making its directory if need be. |
| `--release` | Refuses any error, and leaves out every [`dbg`](../stdlib/console#dbg): `dbg(x)` compiles to `x`. It also leaves out [overflow checks](../meta/compiler-optimisations#overflow-checks) that can't fail. Without it, a build is a debug build: type and name errors are deferred, and the program is written all the same. |
| `--core` | Writes a core module, rather than the component that a host with a component root otherwise has written. |
| `--native` | Writes a native executable for this machine, to `out/<package name>` (`.exe` on Windows), with the component beside it. It needs no `nanyx` or Wasmtime to run, starts at once, and is as sandboxed as under `nanyx run`, with the current directory the only one it reaches. Only a command can be one yet, not a server or a library ([Native executables](../work-in-progress/native-executables)). `--out` names the executable. |
| `--wat` | Writes WebAssembly text, to `out/<package name>.wat`, rather than the binary format: the same program, for reading. For a component, it is the core module the component wraps. |
| `--locked` | Leaves `nanyx.lock` as it is: a manifest that asks for something it doesn't lock is an error, naming what. Use it in CI, so that a manifest change pushed without its lockfile fails rather than resolving something new. |
| `--timings`, `--host <host>` | As for `run`. |
| `--no-server` | Runs the build in its own process rather than the [compile server](#the-compile-server). |
| `--fresh` | Builds afresh rather than leave the last build's output as it is ([Commands that build nothing](#commands-that-build-nothing)). |

## `nanyx wasm`

`nanyx wasm file.nyx` compiles a script to a WebAssembly module, written beside it as `file.wasm`, or to `--out <path>`
(`-o`). With `--wat` it writes WebAssembly text, `file.wat`, instead. Like `build`, it is a debug build unless you pass
`--release`.

A debug build of the compiler itself, one run with `dotnet run` from `compiler/`, also takes `--ir`, which writes the
program's [core IR](../deep-dives/webassembly#one-module-per-program), `file.ir`, in place of the module: for working on
the compiler. The released `nanyx` doesn't have it.

## `nanyx test`

`nanyx test` runs the tests of a package, the defs marked [`@test`](../tour/testing) beside its code and in the
files its manifest's [`tests`](../tour/packages#test-files) selects, and the
[tests in its doc comments](../tour/testing#tests-in-doc-comments), or of a script, whose top-level statements it
doesn't run. Given one file of a package, a source file or a test file, one the manifest's `tests` selects, it runs
that file's tests, and only its, in its package's test build. It builds them once, under the test host, and runs each test in a fresh instance of the build, so a test
that crashes fails alone, and reports each as it ends:

```text
Running 3 tests in geometry

PASS geometry.`adds points`
FAIL geometry.`scales points`  src/geometry.nyx:18:1
  src/geometry.nyx:20:3: assert(scale(p, 2) == Point(x = 2, y = 4))
    expected: (x = 2, y = 4)
    actual:   (x = 2, y = 5)
    p = (x = 1, y = 2)
    scales points (src/geometry.nyx:20)
  Output:
    scaling (x = 1, y = 2)
PASS geometry.`reads the sample config` (io)

2 passed, 1 failed
Seed 4812: run them again with the same random numbers with --seed 4812
```

A test passes if it finishes, and fails if it crashes, as an `assert` that doesn't hold does, or runs for longer than
its time limit. A failure shows why, with the stack, and what the test printed, each [`dbg`](../stdlib/console#dbg) it
reached among it, in order. A test that passes doesn't show what it printed, unless `--show-output` asks for it.
A test's `Random` is seeded, so a test that draws random numbers draws the same ones when it is run with the same seed.
A test may require only `Async`, `Console` and `Random`, which the test host provides (`NYX0312`), but one marked
[`@test(#io)`](../tour/testing), which runs with the console host's real `Console`, `Env` and `FileSystem`,
in the package's directory or the script's, with the environment's variables; the report marks it `(io)`. One marked
[`@test(#crashes)`](../tour/testing) passes only if it crashes, and the report marks it `(crashes)`; if it
finishes, it fails with `It finished, and was expected to crash`, and if it crashes with a message that doesn't contain
the text `#crashes("text")` gives, it fails saying so, with the crash.

A test marked [`@test(#cases(rows))`](../tour/testing#tests-from-a-table) is a test for each of its rows, each run,
reported, listed and traced on its own, and named by its number, from 1, with its values after its name:

```text
PASS geometry.`doubles each` [1] (input = 1, expected = 2)
FAIL geometry.`doubles each` [2] (input = 2, expected = 5)  src/geometry.nyx:9:1
  src/geometry.nyx:10:3: assert(double(input) == expected)
    expected: 5
    actual:   4
    input = 2
    doubles each (src/geometry.nyx:10)
```

`--test` takes a row's name, `` geometry.`doubles each` [2] ``, to run that row, or the test's, to run every row.

`nanyx test` exits with 0 when every test passes, and 1 when one fails or the tests can't be built. It is a debug build,
as `run` is: a type or name error in any module is reported, and fails only the tests that reach it, with its message,
while the others pass or fail on their own ([Deferred errors](../tour/error-handling#deferred-errors)). An error that
can't be deferred, such as a syntax error, stops the build, and no test runs.

Each test's run is kept as a trace, in the project's `.nanyx/traces` ([`nanyx traces`](#nanyx-traces)): the calls it
made of what is outside it, the files, environment variables and clock an `@test(#io)` test read, recorded as
[`nanyx run --record`](./recording) records a run, to be shown and replayed in the editor. A test with no effects
keeps a trace that says which test it is and how it ended. Recording adds about 1% to a run of the tests.
`--no-traces` keeps none, and neither does a run where the `CI` environment variable is `true`, so a CI job leaves the
project's files as they were.

| Option | What it does |
|--------|--------------|
| `--filter <text>` | Runs only the tests whose full name, as `` geometry.`adds points` ``, contains the text. |
| `--test <name>` | Runs only the test of that full name, exactly, as the report writes it or without its backticks. Several names go one on each line, a form mainly for tools such as an editor: in a shell, ``--test $'geometry.adds\nshapes.squares'``. A name that names no test is an error, which exits with 2. |
| `--module <name>` | Runs only the tests of that module. A module with no tests is an error, which exits with 2. |
| `--no-traces` | Keeps no trace of the tests' runs. |
| `--coverage` | Records which places of the project's own files each test runs: its statements, the arms of its matches, the branches of its ifs and the bodies of its functions ([Coverage](#coverage)). Not with `--debug`. |
| `--impacted` | Runs only the tests a change since their last run reaches, as the project's `.nanyx/coverage` keeps it: those that ran a function whose definition changed, those that ran in a file where something else changed, and any new test ([Coverage](#coverage)). It records coverage, as `--coverage` does. With `--watch`, each run is told from the last. |
| `--show-output` | Shows what each test printed, each `dbg` it reached among it, under its line, a passing test's too. Without it, only a failing test's is shown. |
| `--files-in-memory` | Runs each `@test(#io)` test with its files in memory, over the real ones, as [`nanyx run --files-in-memory`](#nanyx-run) runs a program: it reads the real files, and nothing it writes, appends, makes or deletes reaches the disk. Its `Console` and `Env` are still the real ones. The tests are built from the test host's root for this, `test.host.memory`, and a test build without the flag is built as before. The editor's live mode runs tests so. |
| `--list` | Lists the tests that would run, each with where it is written, and runs none. A row of a test marked `#cases` is listed with its values. |
| `--seed <number>` | Seeds each test's `Random` with the number. Without it, the seed is chosen at random, and printed when a test fails. |
| `--timeout <seconds>` | How long a test may run before it is stopped, and fails: 10 seconds by default. |
| `--watch` | Runs the tests, and again each time a source file or manifest changes, as [`nanyx run --watch`](#nanyx-run) runs a program: in the same process until Ctrl+C, each run marked off on standard error, a run still going stopped first. Its linters run while the tests do, so what they report is written after the tests' results, and a rule set as an error fails the run without stopping its tests; with `--format json` they run first, as they do without `--watch`. It can be given with `--format json` and `--files-in-memory`, but not with `--debug` or `--list`. A run after the first runs only the tests the change reaches ([Watching tests](#watching-tests)). |
| `--all` | Runs every test, and not only those a change reaches: after each change with `--watch`, and for a run the [compile server](#the-compile-server) makes ([Watching tests](#watching-tests)). |
| `--release` | Refuses any error, and compiles the tests as a release build does. |
| `--no-server` | Runs the tests in their own process rather than the [compile server](#the-compile-server). |
| `--fresh` | Builds the tests afresh rather than run them from the build the last run kept ([Commands that build nothing](#commands-that-build-nothing)). |
| `--stdlib [<checkout>]` | Runs the standard library's tests, the examples in its doc comments fenced ```` ```nanyx test ```` ([Tests in doc comments](../tour/testing#tests-in-doc-comments)), rather than a package's. They are the compiler's own, named by their files in the library, as `nanyx/list.nyx`. Given a checkout of the library's source, `stdlib` in the repository, the examples are read from its files, and a failure is shown there; the code they call is the compiler's either way, so an edited example runs without a rebuild, and an edited function doesn't. It keeps no traces. |
| `--timings` | As for `run`. |
| `--format <text \| json>` | How to write the report: `text`, for a person, the default, or `json`, for a tool such as an editor ([JSON](#json)). |
| `--debug` | Runs the tests under the [debugger](./debugger), as `nanyx run --debug` runs a program: built with debug probes, each test in an instance of its own, stopped at breakpoints in the tests and in the code they call. It speaks the Debug Adapter Protocol on standard input and output, and writes the report to standard error. No test is stopped for running long, and none is traced. |
| `--dap-port <port>` | With `--debug`, speaks the protocol on this port of 127.0.0.1 instead, 0 for one the system chooses, and writes the report to standard output, as the editor's Testing view runs it. |
| `--dap-port-file <file>` | With `--dap-port`, writes the port to this file too, or, if the tests don't build, `error: ` and the first error. |

### Watching tests

`nanyx test --watch` runs every test once, and after each change only the tests the change reaches:

```text
Running 1 test in stowage, and not 21 other tests, which no change reaches

PASS pieces.`seven loads are four crates, the corner three`

1 passed
```

A change reaches a test when it changes the code of a function the test can call, or of one that function can call,
and so on: a function it names, makes a function value of, or reads as a top-level value, in the package or in one it
depends on. A comment, a line moved, or a change to a function no test can call reaches none, and the run says so and
ends. Three more kinds of test run after every change:

- a test that didn't pass the last time it ran, so that each run's report has every failure;
- a test marked `@test(#io)`, whose result can change with what is outside the program;
- a new test.

A test that is left out keeps the trace of its last run. `--all` runs every test each time. So does `--format json`,
which gives a tool every test's result, and `--coverage`; `--impacted` chooses the tests from what each one ran instead
([Coverage](#coverage)), which is narrower, and costs a build that records it.

A plain `nanyx test` does the same where the [compile server](#the-compile-server) runs it, since the server keeps
its builds as a watch does: its first run of a program runs every test, and a run after an edit runs the tests the
edit reaches, and says how many it left out. A run in its own process, as with `--no-server`, in CI or with its
output sent to a file, runs every test, and so does a run with nothing changed since the last
([Commands that build nothing](#commands-that-build-nothing)).

## Coverage

With `--coverage`, the report ends with how many of the project's coverage points the tests ran between them, in all
and in each file:

```text
22 passed

Coverage: 98% of 277 points run
  src/game.nyx     98% (221/224)
  src/pieces.nyx   98% (52/53)
```

A point is a place a test may run: a statement, an arm of a `match`, a branch of an `if`, or a function's body. A
function nothing calls has points too, which no test runs. The JSON report gives each test's points, for an editor to
mark each line by the tests that ran it ([JSON](#json)).

A run with `--coverage` keeps what each test ran in the project's `.nanyx/coverage`, beside its traces, unless the `CI`
environment variable is `true`. The coverage it reports counts every test's last run, the ones that didn't run again
among them, moved with their code. `--impacted` runs only the tests a change since their last run reaches:

```text
Running 1 test in stowage, and not 21 other tests, which no change reaches

PASS pieces.`seven loads are four crates, the corner three`

1 passed
```

A change reaches a test that ran a function whose definition changed. A change to anything else in a file, such as a
type, an instance, a top-level value or an import, reaches every test that ran in that file. A change to the manifest,
the lockfile, a dependency or the compiler reaches every test, and a new test always runs. How the points are
recorded, kept and carried, and what they cost, is in [Test coverage](../deep-dives/test-coverage).

### JSON

With `--format json`, `nanyx test` writes one JSON object on each line of standard output, each with a `type`:

- **`diagnostic`**, first, for each error and warning the build reports: its `code`, `severity` (`error`, `warning`,
  `info` or `hint`), `headline`, `message`, and, when it has a place, its `file`, from the package's root, `line` and
  `column`, each from 1; and `deferred`, whether the tests run in spite of it.
- **`start`**: the package's or script's `name`, how many `tests` run, the `seed`, and how many `deferredErrors` there
  are. With `--impacted`, the full names of the tests a change reaches, which run (`impacted`), and how many don't
  (`notImpacted`).
- **`test`**, for each test as it ends: its full `name`, as the text report shows it, its `module` and own name
  (`test`), the `file`, `line` and `column` it is written at, whether it is `io`, the crash it expects (`crashes`:
  `null`, `{}` for `@test(#crashes)`, or `{"text": ...}`), for a row of a test marked `@test(#cases(rows))` its
  number, from 1 (`row`), and its `values` as they are written, `(input = 1, expected = 2)`, its `outcome` (`passed`, `failed`, `timedOut` with
  `timeoutSeconds`, `didNotCrash`, or `crashedOtherwise` with the text it `expected`), what it printed (`output`),
  what it wrote to its standard error (`errors`), and each [`dbg`](../stdlib/console#dbg) it reached, in order (`dbg`),
  with its `file`, `line`, `column`, `value` and `kind`, `dbg` or, in a replay, `value`, which `output` has too. A test that failed or crashed otherwise has a `failure`: its `kind` (`crashed`, `trapped`, `arithmetic`, `stackOverflow`, `outOfMemory`,
  `exited`, `diverged` for a replayed trace, or `other`), its `message`, the `place` of the program's code a crash was in, with its `file`, `line` and
  `column`, its `stack`, innermost first, each frame's `function` with its `file` and `line`, and, for a failed
  `assert(a == b)`, what was `expected`, `b`, and what came back, its `actual` `a`, each as `dbg` prints it, for an
  editor to show as a diff.
- With `--coverage`, a **`points`** object after `start`: each file with coverage points (`files`), each with its `file`,
  named as a test's is, and its `points` in the order they are written, each `[line, column, endLine, endColumn]`,
  from 1, the end just after its last character. Each `test` then has `covered`, each file whose points it ran, with
  their numbers in that file's list, `{"src/game.nyx": [0, 1, 4]}`; and a test that failed has `failedAt`, the `file`,
  `line` and `column` where it failed: where it crashed, when that is in the project's files, or else the innermost
  frame of its stack there, or else, as for a test that ran out of time, the last point it ran.
- With `--coverage`, a **`coverage`** object before `summary`: each test the project keeps coverage of (`tests`), the
  ones that didn't run among them, with its full `name`, its `outcome` (`passed` or `failed`), the points it ran
  (`covered`, as a `test` object gives them) and, for one that failed, `failedAt` with its `message`, as its last run
  left them, moved with their code. A point whose function has changed since is left out.
- **`summary`**, last: whether the tests were `built`, how many `passed` and `failed`, and the `seed`. A build that
  fails writes its diagnostics and a summary with `built` false, and a package with no tests a summary alone.

With `--list`, it writes the diagnostics, then a `test` object for each test that would run, with the fields that say
which test it is and no outcome, and a `summary`.

A package whose manifest can't be read writes its error to standard error, as text, and nothing to standard output.
The exit code is as with text.

## `nanyx traces`

A project keeps traces of its functions' calls, each the call's values and what it read, to be shown and replayed in
the editor. [`nanyx test`](#nanyx-test) keeps each test's run, and `nanyx run` each request a served program answers,
under the program's entry. They are in `.nanyx/traces` under the project's root, its manifest's directory, or the
current directory for a script, which a `.gitignore` there keeps out of git. Each function, by its module and def, keeps its newest 20, and any it has
pinned. Each row of a test marked [`@test(#cases(rows))`](../tour/testing#tests-from-a-table) is a function of its
own here, `` `doubles each` [2] ``, so each row keeps as many, and a row's trace replays that row alone.

- **`nanyx traces list`** lists them by function, newest first, each with when it was made, what made it, a test or a
  request, whether it is pinned, and its file. With a function, as `shapes.measure`, or ``geometry.`adds points` ``
  for a def whose name has spaces, it lists that function's alone, and exits with 1 if it has none. With
  `--format json`, it writes a JSON object a line, for a tool such as the editor's Traces view: each trace's
  `function`, as written, its `module` and `name`, its `path`, when it was made (`madeAt`), whether it is `pinned`, and
  what made it (`start`: `{"kind": "test", "name": ...}` or `{"kind": "request", "method": ..., "path": ...}`).
- **`nanyx traces replay <trace>`** runs the traced test through the code as it is now, as `nanyx test` runs it, and
  reports it as `nanyx test` does, with each value the project's own code binds or gives under it, at its line. Each
  call of what is outside it, a file or an environment variable it reads, is answered from the trace, and none is made,
  so it reads what the traced run read, whatever is there now, and an edit's effect shows without its effects. What it
  writes to its standard output and error is written, since that reads nothing. A call the trace doesn't have, such as
  reading a file the traced run didn't, stops it there, as a test that fails, with
  [NYX0321](./errors#nyx0321-replay-that-diverged) and the stack. An `assert` that now fails fails it as it fails a test,
  with the values up to there. With `--dbg-to <file>`, the values go to that file, as
  [`nanyx run --dbg-to`](#nanyx-run) writes them, for an editor to show where they are. With `--format json`, it
  reports as [`nanyx test --format json`](#json) does, the values among the test's `dbg` with the `kind` `value`, and a
  replay that stopped at a call the trace doesn't have with the failure `kind` `diverged`. After `start` comes an object
  whose `type` is `functions`, which lists every function of the project's own files, a top-level def's, a local one's or a
  lambda, each with its `file`, where it starts and ends, `line`, `column`, `endLine` and `endColumn`, from 1, the end just
  after its last character, and the `name` of the def it is the value of, if it is one; the test's `entered` lists those
  it entered, each by its `file`, `line` and `column`, so that an editor can fade the others. With `--dbg-to`, the
  functions and those it entered are lines of that file, as `nanyx run --show-values` writes them. A replay keeps no trace of
  its own. A request's trace is replayed as the program `nanyx run` would serve: the request is answered by one instance
  of the program as it is now, the request and what the handler read answered from the trace, what it read from its
  `KeyValue` store among them, and nothing it keeps there is kept. It is reported as a test named by the request,
  `` main.`GET /a` ``, its output its values and then the response, its status, headers and body. It passes when the
  handler gives a response, whatever its status; a call the trace doesn't have fails it with `NYX0321` and the
  handler's stack, as it does a test's.
- **`nanyx traces pin <trace>`** keeps the trace whatever newer ones come, and **`unpin`** lets it go again: one older
  than the function's newest 20 is deleted then. A file that isn't one of the project's traces exits with 1.

## Exit codes

Every command exits with the same codes:

- **0** when it succeeds. A program that `run` runs exits with its own status instead.
- **1** when the code has errors, the package's manifest can't be found or read, or the program fails.
- **2** when the command is used wrongly: more than one path where it takes one, a file or manifest that does not
  exist, or an option's value it doesn't take. `format` also exits with 2 for a file it could not format.

# What the compiler shows while it works

While `run`, `build`, `check` or `wasm` compiles, a line on standard error names the file the compiler is on and how
long the compile has taken: `Compiling src/main.nyx… 4.7s`. While it checks a module that file imports, it names that
too: `Compiling src/main.nyx › nanyx/list… 1.2s`. When the compile finishes, the line becomes
`Compiled greeter (12 files) in 4.7s`, or `Compiled main.nyx in 1.2s` for a script, and the diagnostics follow. A time
under a second is given in milliseconds, `Compiled main.nyx in 38ms`, as a compile on a warm
[compile server](#the-compile-server) often is.

`nanyx test` of a package does more before its tests run, and gives each step a line of its own, with its time:

```text
Read tidy's manifest and dependencies in 922ms
Checked tidy (6 files) in 2.6s
Compiled tidy tests in 812ms
Generated WebAssembly for tidy tests in 3.7s
Running 8 tests in tidy
```

The first is bringing the lockfile up to date and reading the manifests of the package and its dependencies. A
manifest is checked against the type `nanyx/manifest` gives it the first time a compiler reads it as it is, and not
again until it changes, so the first run after an edit to one takes about half a second longer. The second is checking
the package's files, its test files and the tests in its doc comments, with the line naming the file and module it is
on while it runs, as a compile's does. The third is compiling the root that calls every test, and the last is lowering
the build to WebAssembly. A script's tests have the last two.

These lines are shown only when standard error is a terminal. A pipe, a log file and CI see nothing of it, and the
command's other output is the same either way.

## Timings

`--timings`, on `run`, `build` and `check`, also writes how long each module's check took, as a tree, after the
compile's last line:

```text
src/format.nyx (0.16s)
└── nanyx/prelude (cached)
src/greetings.nyx (0.05s)
├── nanyx/prelude (cached)
└── src/format.nyx (cached)
src/main.nyx (0.20s)
├── nanyx/prelude (cached)
├── nanyx/string (cached)
├── src/format.nyx (cached)
└── src/greetings.nyx (cached)
Emitted the program in 0.031s
```

Each line is one module's check, with how long it took, and the modules it imports are under it. Each module is
checked once per build, and the standard library is checked when the compiler is built, so a module needed again, or
one of the library's, is `(cached)`. A package's files are checked several at once, each once the files it imports
are, so a file's line has its own time, and the files it imports are `(cached)` under it: their checks are lines of
their own. The times then add up to more than the build took. Where a module is checked as part of another's check, as
a script's imports are, it is under it with its time, and the importer's line is `name (self of total)`: the total
includes its imports, and the self time is what is left, the module's own parsing and type checking. The last line is
how long the program took to write out as WebAssembly.

The tree is written whether or not standard error is a terminal. On a terminal, it is also drawn while the compile
runs, in place of the `Compiling …` line: each check under way shows how long it has taken so far, `(0.1s…)`, and
when it is taller than the terminal, the lines furthest from the check under way are folded into one, `… 12 more`. A
package's files that are checked several at once are drawn once their checks are done, as the build reaches each.

When the command ends, `--timings` also writes how long it spent in each phase of its work, so that where its time went
can be read without a profiler. `nanyx hello --timings` and `nanyx test --timings` write it too:

```text
Time by phase, 1.12s in all:
  starting the compiler         0.07s
  loading the standard library  0.48s
  parsing                       0.01s
  checking                      0.31s
  generating WebAssembly        0.18s
  running                       0.02s
  everything else               0.05s
```

| Phase | What it is |
|---|---|
| starting the compiler | From the process starting to the command starting. A command a [compile server](#the-compile-server) runs has none. |
| reading manifests and packages | Bringing the lockfile up to date, and reading the manifests of the package, its host, its dependencies and its linters. |
| loading the standard library | Reading the modules a program imports from the library checked when the compiler was built, and from the checks kept of packages in the package cache. |
| parsing | Reading the program's own files. |
| checking | Resolving imports and names and inferring types. |
| linting | Running the linters. |
| generating WebAssembly | Lowering the program and writing it out. |
| running | Compiling the WebAssembly for this machine and running the program, or its tests. |
| everything else | What no phase covers, such as writing diagnostics. |

Under a phase are the steps it is made of, each that took 5 ms or more, in the order the command first reached them,
and `the rest`, what of the phase no step covers. A second run of `nanyx test --watch --timings`, after an edit to one
function of a large package, begins:

```text
Time by phase, 1.46s in all:
  reading manifests and packages                 0.01s
  checking                                       0.38s
    a module's host and source                   0.02s
    merging a module's imports                   0.02s
    writing out the checked module               0.01s
    compiling a checked file                     0.09s
    the types of inlined definitions             0.09s
    checking files, several at once              0.06s
    finding a file's kept compile                0.05s
    the rest                                     0.01s
  generating WebAssembly                         0.71s
    laying out the module to lower               0.06s
    lowering each definition                     0.11s
    inlining                                     0.05s
```

A step is named for what the compiler is doing, and the names change as the compiler does: they are for finding where
a slow command's time goes, not for a script to read.

A phase's time is its own: loading a library module for a check is the library's time, not the check's. A phase that
took under 5 ms isn't listed. Where files are checked several at once, the phase's time is how long the command waited
for them, so the phases add up to the whole.
## The run's box

`nanyx run` writes the compiler's output and the program's to the same terminal. When the compiler has more to say
than its `Compiled …` line, `run` puts what it says in an open-sided box, and the program's output follows it:

```text
╭─ nanyx run emails ───────────────────
│ Compiled emails (3 files) in 1.9s
│ error NYX0102: Unknown function 'lookup'
│   --> src/main.nyx:12:5
│    |
│ 12 |     lookup(id)
│    |     ^^^^^^
│    = 'lookup' is not in scope
│ Running with 1 deferred error
╰─ output ─────────────────────────────
invalid user id
23
```

The box is drawn only on a terminal. A run with nothing to report but `Compiled … in` gets no box, and neither does a
pipe or a log, which sees the compiler's lines as they are.

# Formatting

`nanyx format` lays out Nanyx code in the standard style. With no path, it formats every `.nyx` file under the
current directory; a directory means every `.nyx` file under it.

| Option | What it does |
|--------|--------------|
| `--write` | Rewrites each file that is not formatted. This is the default. |
| `--check` | Writes nothing: lists each file that is not formatted, and exits with 1 if there are any. |
| `--stdin` | Formats standard input and writes the result to standard output, for an editor to format a buffer it has not saved. |

See [Formatter](./formatter) for the style, the settings and what happens to a file that can't be formatted.

# Packages

## `nanyx new`

`nanyx new acme.demo` makes a package in a new directory, named for the last part of the package's name, `demo`,
unless you give another: `nanyx new acme.demo tools/demo`. The directory must be new or empty. The package has a
manifest, `acme.demo.nyxp`, with the official linter on and the console host, neither naming a version, so each is the copy whichever compiler builds it ships, the
compiler's minor version as the oldest the package builds with, `nanyx = "0.90"`, and `src/main.nyx`, whose `@entry` prints "Hello, World!". A package's name is lower case, with words separated by dots.

`--host` names another host the compiler ships to make the package on. `nanyx new my_server --host nanyx.http.host`
makes a web server: its manifest names the [HTTP host](../walkthroughs/http-server), serving on port 3000,
`host = (package = "nanyx.http.host", settings = (port = 3000))`, and its `@entry` is a `Request -> Response` that
answers `/` and `/hello/<name>`. `nanyx new acme.counter --host nanyx.browser.host` makes an app for a web page: its
manifest names the [browser host](./hosts#the-browser-host), serving on port 3000, and its `@model`, `@update` and
`@view` are a counter with a button each way, which `nanyx run` serves. `--host nanyx.cli.host` is the console program it makes
without one. Any other host is
refused, since `nanyx new` doesn't know what its entry point takes: make the package on one of these, then name the host
in the manifest's `host` ([Choosing a host](./hosts#choosing-a-host)).

## `nanyx migrate`

`nanyx migrate` turns a script, or every `.nyx` file in a directory (the current one by default), into a package:

- It writes a manifest, `<name>.nyxp`, beside the files, named by `--name` or by the directory, at version `0.1.0`,
  whose `sources` select the files it migrated.
- Each `::` [directive](../getting-started/files-and-projects#directives) becomes the manifest entry it stands for,
  and is removed from its file, with the `#!` line: `::install acme.util ../util` becomes
  `(package = "acme.util", from = #path("../util"))` in `dependencies`, and each `::lint` goes into the `settings` of the
  linter above it.
- A script with top-level statements becomes `module main`, and its statements move into an `@entry` def, with the
  console host unless a `::host` names another. Any other file becomes a module named for the file, and the package's
  imports of a file by its path become imports of its module.

The files are written formatted. `migrate` refuses a directory that is already a package, more than one script with
top-level statements (migrate those one at a time), a directive written wrong, and two directives that set one thing
differently.

## `nanyx install`

`nanyx install` adds a dependency to the manifest of the package the current directory is in:

```bash
nanyx install acme.json                  # from the package index, at its newest version
nanyx install acme.json --version 1.2    # from the package index, at 1.2 or a later version compatible with it
nanyx install acme.util --path ../util   # the package in that directory
nanyx install nanyx.cli         # a package the compiler ships, at the compiler's version
```

A package from the index is written at the versions `--version` accepts, or else at the newest version the index has,
`from = #version("1.4.2")`, which accepts it and the later versions compatible with it. It is then locked in `nanyx.lock` and
downloaded, as `nanyx pull` does, and `install` says which version it locked. If no versions satisfy every dependency
with it, `install` explains why (`NYX0047`) and leaves the manifest as it was. A directory must hold a package of the
name you give, and a package already listed is an error.

## `nanyx pull`

`nanyx pull` makes a package's dependencies available to build. When the manifest asks for something `nanyx.lock`
doesn't lock (a new dependency, or a requirement the version locked no longer satisfies), it chooses versions from the
package index and writes the lockfile, saying what it locks: the newest version each package's dependencies accept,
keeping every version the lockfile already locks while it is still accepted, so nothing is upgraded as a side effect.
An unlisted version isn't chosen anew, but stays where it is locked already, with a warning (`NYX0051`), and a version
that needs a newer compiler isn't chosen. When no versions satisfy every dependency, it explains why, a step at a time (`NYX0047`).

Then it downloads into the package cache each package the lockfile locks that isn't there yet, checking each against
the SHA-256 the lockfile records, checks that each dependency of a package is there, as a build would, and lists them:
`acme.util 0.3.0 (../util)`, `acme.web 1.2.0 (downloaded)`.

Given a script, `nanyx pull script.nyx` downloads the exact version each of its `::install` lines pins, and the
packages those depend on, the newest each accepts, checking each against the SHA-256 the index records, and lists them:
`acme.web 1.2.0`. A script has no lockfile: the versions it writes are its pins. `nanyx run` does the same for a script
before it runs it.

It fetches each dependency on GitHub, a package or a file, at the commit it is pinned to, into the cache too, with those
the packages it fetches name in turn. For a script it lists them as its `::install` lines write them, with the commit
cut short: `retry github:acme/snippets/retry.nyx@1f8ae8b (downloaded)`, or `(in the cache)`. `nanyx run`, `build`,
`check` and `test` fetch what isn't in the cache yet before they build, of a package or a script, so you need run
`nanyx pull` only to fetch ahead, as before going offline. Set `GITHUB_TOKEN` to a token of yours to have GitHub count
its requests against your account.

The cache is `.nanyx/packages` in your home directory, or the directory `NANYX_PACKAGES` names. Packages are
downloaded from the [package index](https://packages.nanyx.dev/), or from the one `NANYX_INDEX` names: an
address, or a directory on disk.

## `nanyx pack`

`nanyx pack` packs a package as a `.nyxpkg`, the file a release of it carries, and prints its SHA-256:

```bash
nanyx pack                    # writes acme.util-0.3.0.nyxpkg beside the manifest
nanyx pack --out dist ../util
```

A `.nyxpkg` is a zip of the package's manifest, its `README.md` and its licence, `LICENSE`, `LICENSE.md` or
`LICENSE.txt`, if they are beside the manifest, its source files and its `api.json`, which records what each module it
exports with `export module` exports, with its type, and each nominal type's parameters' variances, which its
definition decides however it is written, so that the next version can be compared with it. The same files
pack to the same bytes on every machine: each file is written as UTF-8 with LF line endings and no byte-order mark,
whatever the checkout gives it, so a Windows checkout with CRLF line endings packs as a Linux one does, and a file that
isn't UTF-8 is an error (`NYX0049`). A package that doesn't compile can't be packed. A package with a dependency found by its path, or on GitHub, can't be packed, since that dependency isn't there
once the package is unpacked elsewhere.

## `nanyx bump`

`nanyx bump` sets a package's version to the one the changes to its public API need, compared with the newest version
of it published, and lists the changes:

```text
major: strings's def whisper was removed, or is no longer exported
acme.util 1.0.0 -> 2.0.0, after 1.0.0: written to util.nyxp
```

An export removed or changed needs a major bump, one added, or a type made more general, a minor bump, and no change
to the public API a patch. Below `1.0.0`, a breaking change needs a minor bump and any other a patch. A version you
wrote already that is big enough stays, and with no version published there is nothing to compare, so the version
stays as it is. See [Packages and projects](../tour/packages#versions).

## `nanyx api-check`

`nanyx api-check` compares two versions of a package, each a `.nyxpkg`, as the package index does before it records a
new release: the newer one's version must be a big enough bump from the older one's for the changes between the APIs
their `api.json` files record, by the rules `nanyx bump` follows.

```bash
nanyx api-check acme.util-1.0.0.nyxpkg acme.util-1.1.0.nyxpkg
```

It lists the changes as `nanyx bump` does, then says the bump is big enough. When it isn't, it lists on stderr the
changes that need a bigger one and exits with 1; so it does for a `.nyxpkg` with no `api.json`, and for two different
packages.

## `nanyx publish`

`nanyx publish` publishes the version a package's manifest gives, saying what it is doing at each step and stopping
at the first that fails:

1. it checks that the manifest says the oldest compiler the package builds with, `nanyx`, which the package index
   records, and what the package is for and the terms it may be used under, its `description` and `license`, naming
   each it lacks, and that the package builds and that its files are formatted;
2. it compares its API with the newest version published below it, as [`nanyx api-check`](#nanyx-api-check) does, and
   refuses a version published already or a bump too small for the changes, listing them;
3. it packs the package, as [`nanyx pack`](#nanyx-pack) does;
4. it checks that you can create releases on the GitHub repository the manifest's `repository` names and, for a
   package the index hasn't registered yet, that you can open a pull request on
   [nanyx-lang/packages](https://github.com/nanyx-lang/packages), so that nothing is made if either would fail;
5. it creates the release `v<version>` on the package's repository, with the `.nyxpkg` as its asset;
6. for a package the index hasn't registered yet, it opens the pull request that registers it.

A pull request to the index comes from a branch of nanyx-lang/packages if you can push to it, and otherwise from your
fork of it, which `publish` makes if you have none. A branch is named `register-<package>`, with `-2`, `-3` and so on
after it when that name is taken.

If a publish stops after it has created the release, for example because the pull request couldn't be opened, run it
again: a release that holds the same `.nyxpkg` (GitHub records its SHA-256), or none yet, is the one it made, so it
goes on to the pull request. A release with a different `.nyxpkg` is refused, since a published version can't change.

The index's sync records the release within the hour (for a new package, once a maintainer has merged its
registration). `publish` signs in to GitHub with `GITHUB_TOKEN`, if it is set, or else with the GitHub CLI's login
(`gh auth login`); the token must be able to create releases on the repository, and to push to or fork
nanyx-lang/packages and open pull requests on it. Once a package is registered, a version can be published from its
repository's GitHub Actions workflow with the workflow's own `GITHUB_TOKEN`, given `permissions: contents: write`.

## `nanyx unlist`

`nanyx unlist acme.web 1.2.0` opens the pull request on the package index that marks a version unlisted. Once it is
merged, no new resolution chooses the version, but a lockfile that locks it, or a script that pins it, keeps building.
A command that reads the index for such a version, `pull`, `install`, `build` or `run`, warns that it is unlisted and
goes on ([`NYX0051`](./errors#nyx0051)); one that reads it only from the package cache doesn't.
`unlist` signs in as `publish` does, opens its pull request from a branch `unlist-<package>-<version>` in the same place
`publish` would, and refuses a version the index doesn't have or has unlisted already.

## `nanyx manifest`

`nanyx manifest --json` checks a package's manifest and prints it as JSON, for scripts and tools outside the
compiler: a record is an object, a list an array, and a tag such as `#error` the string `"#error"`. A manifest with
problems prints them, as `check` does, and no JSON. `--json` is required, since JSON is the only form so far.

# The standard library

`nanyx search` searches the standard library by name, by type, or both, and prints what matches, best first, as the
editor's [library search](./vs-code-extension#searching-the-library) does:

```bash
nanyx search trim
nanyx search "bool -> string"
nanyx search "trim: string -> string"
```

A name finds the names that contain it. A type, written as a definition's annotation writes it, finds the functions
and values whose types can be made equal to it: its type variables stand for any type, and a function's inputs may
come in any order. Each match is printed with its signature, the import it needs, if any, and the contexts it still
needs at the types it matched, if any:

```text
$ nanyx search trim
def string.trim: string -> string  (import nanyx/string)
def string.trimEnd: string -> string  (import nanyx/string)
def string.trimStart: string -> string  (import nanyx/string)
```

It exits with 1 when nothing matches, and with 2 when the query is neither a name nor a type.

# The compile server

A new `nanyx` process takes a few seconds to start compiling: the runtime compiles the compiler's code as it first runs,
and the checked standard library and packages are read again. So `nanyx check`, `nanyx build`, `nanyx test` and
`nanyx run`, run in a terminal, hand their work to a compile server, a `nanyx` process that stays up between commands and keeps what it has
checked. In examples/tidy, `nanyx test` takes about a third of the time it takes in a process of its own.

The first command finds no server, starts one in the background and runs in its own process, as it always did; the
next is run by the server. The command runs there in your directory, with your environment variables and your
terminal's width and colours, and writes what it would have written, as it writes it, then exits with the code it would
have. Pressing Ctrl+C stops the command: a test run stops at once, and a build goes on to its end in the server, which
the next command waits for. A command still going 30 seconds after Ctrl+C stops the server too, and the next command
starts another. The server runs one
command at a time: a second waits for the first to end. A test marked `@test(#io)` that reads its standard input finds
it empty there.

`nanyx run` hands over only the build: the server builds the program and gives it back, and your own process runs it,
with your keyboard and your terminal. It writes the build's messages once the build is done, not as it goes. A program
that is served, one that runs in a web page, and a run given an option that watches the program, such as `--debug`,
`--record`, `--profile`, `--dbg-to` or `--memory`, are built and run in your process as before.

A command runs in its own process, not the server, when it is given `--no-server`, when the environment variable
`NANYX_SERVER` is `0`, when `CI` is set, as CI services set it, or when standard error isn't a terminal, as in a script
or an editor's task, unless `NANYX_SERVER` is `1`, as the VS Code extension sets it for the Testing view's runs; and `--watch`, `--debug` and `--list` keep their own process. A server serves one compiler: it
stops when it has been idle for 3 hours, after a command that leaves it using more than 2 GB that it can't give back, and when its binary is
replaced, as an upgrade replaces it, and a build of a different version has a server of its own. A server that crashes
writes why to `server.log`, beside its socket, in `%LOCALAPPDATA%\nanyx\server` on Windows, `$XDG_RUNTIME_DIR/nanyx`
or else `~/.nanyx/server` elsewhere, and the command it was running says where.

| Command | What it does |
|---------|--------------|
| `nanyx server status` | Says whether a server is running, its version, its process, how long it has been up and how much memory it uses. |
| `nanyx server stop` | Stops the server. |
| `nanyx server start` | Runs a server in this process, as a command starts one in the background. |

How the server works is in [The compile server](../deep-dives/command-line#the-compile-server) in Deep dives.

# Editors

`nanyx lsp` runs the language server over standard input and output. The [VS Code extension](./vs-code-extension)
starts it for you, passing these options from its settings; any other editor with an LSP client can start it as
`nanyx lsp` (see [Installation](../getting-started/installation#editor-support)).

| Option | What it does |
|--------|--------------|
| `--ascii` | Writes types in ASCII only: type variables `a`, `b`, … rather than `α`, `β`, …, and a record's other fields as `...` rather than `…`. |
| `--top-level-type-hints <lens \| inlay \| off>` | Where to show the inferred types of top-level definitions: in a lens above each (the default), as an inlay hint after its name, or not at all. |
| `--no-local-type-hints` | Shows no inlay hints for local definitions' types. |
| `--no-parameter-type-hints` | Shows no inlay hints for lambda parameters' types. |
| `--no-pattern-variable-type-hints` | Shows no inlay hints for pattern variables' types. |
| `--no-format-hints` | Doesn't mark the lines `nanyx format` would change. |
| `--timings` | Logs how long each module took to check, with each compile, as [Timings](#timings) shows it. |
| `--stdio` | Accepted and ignored: standard input and output are the only transport, but LSP clients often pass it. |

# Checking the installation

`nanyx --version` prints the compiler's version, such as `0.28.0`. `nanyx hello` compiles and runs a "Hello, World!"
program built into the CLI, to check that the compiler and the runtime work. With `--timings` it writes how long
each phase of that took (see [Timings](#timings)): what a command costs before it reaches any code of yours.

# For working on the compiler

These are for people working on the compiler and the standard library, and are not needed to write Nanyx:

- `nanyx parse file.nyx` prints the syntax tree of a file, without checking it.
- `--no-inline`, on `run` and `build`, compiles every call as a call. Inlining changes no behaviour, so a program
  that behaves differently with it points at a bug in the compiler.
- `--yield-at-every-wait`, on `run`, makes every call that can wait stop once and be resumed, which runs each way a
  function that waits has of stopping and carrying on (see [Async](../deep-dives/async#how-tasks-are-compiled)). A
  program that behaves differently with it points at a bug in the compiler.
- `nanyx compile-times file.nyx [--runs <n>]` compiles a script to WebAssembly again and again in one process, 11 times
  unless `--runs` says otherwise, and prints how long checking and emitting took each time, then the median of every
  run after the first, the one in which .NET compiles the compiler. That is how long a compile takes once the compiler
  is warm, as in an editor. The Timing workflow records it each night for hello world and `examples/shop.nyx`, beside
  how long a whole `nanyx wasm` process takes on them.
- `nanyx stdlib-docs <directory>` writes the reference on each page of the docs site's
  [Standard Library](../stdlib/standard-library) section from the library's doc comments, or, on a page that pins a
  published package in its front matter (`package: nanyx.json 0.1.0`), from that version's, and with `--check` lists
  the pages that are out of date and exits with 1.
