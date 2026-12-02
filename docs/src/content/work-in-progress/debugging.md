---
title: "Debugging"
description: "A debugger built on probes, dbg in the editor, recording and replaying a run, and what is still open"
order: 8
---

[`dbg`](../stdlib/console#dbg), [crash stacks](../deep-dives/crash-stacks), [debug probes](../deep-dives/debug-probes),
the [debugger](../standard-tools/debugger), `nanyx run --debug`,
and [profiling](../deep-dives/command-line#profiling) with `nanyx run --profile` are built, and described on those pages;
where `dbg` prints is the host's choice ([Where `dbg` prints](../advanced/hosts#where-dbg-prints)). This page is the
plan for the rest, agreed with the maintainer on 2026-11-17 and filed in stages ([Plan](#plan)).

# Decisions

- **The debugger is built on probes, not DWARF.** A build with probes calls a host import at each statement boundary
  and at each function's entry and return, and the runtime keeps a shadow stack from them and asks a frame for its
  locals ([Debug probes](../deep-dives/debug-probes)). Only the debugger listens to them, so only `nanyx run --debug`
  builds with them; `nanyx run` and `nanyx test` build without them
  ([#2225](https://github.com/nanyx-lang/nanyx/issues/2225)). The runtime stops at breakpoints and speaks the Debug
  Adapter Protocol. Everything is code the project owns: it works on Windows, any host can answer the import, and
  values show the way Nanyx writes them. DWARF line tables may come later, for native profilers and crash dumps, but
  describing Nanyx's values to LLDB isn't planned.
- **Time-travel debugging is a goal, designed in from the start.** Every effect goes through a context a host
  provides, so a run is fully determined by what those context members returned. Recording them, and replaying a run
  by answering each call from the recording, gives deterministic repros; with probes marking steps, the debugger can
  step backwards by replaying to the step before. Immutable values shared by reference counts make snapshots cheap.
- **The test runner keeps `dbg` output with the test that printed it**
  ([#2103](https://github.com/nanyx-lang/nanyx/issues/2103)): a failing test's report shows it under the failure, a
  passing test's is dropped unless `nanyx test --show-output` asks for it, and `--format json` carries each test's hits
  ([`nanyx test`](../standard-tools/command-line#nanyx-test)).
- **`dbg` values show in the editor, not the terminal,** for runs the editor starts: the runtime writes each `dbg` hit
  to a channel (`nanyx run --dbg-to`), and the extension shows the value at the end of its line, with a count and a
  list of every hit for one hit several times. A `nanyx run` in a terminal prints to stderr.
- **Live mode is gated on the entry's contexts.** The editor re-runs on save, notebook-style, on its own when the entry
  needs nothing beyond `Console`, `Async` and `FileSystem`, whose files a live run keeps in memory over the real ones
  (`nanyx run --files-in-memory`), with no input: Nanyx knows from the type that re-running can't reach past the editor.
  A program that needs more is re-run on save only once the user turns it on for its script or package, from the Live
  mode view in the Nanyx sidebar, and then with those contexts for real; its files are still in memory. A save stops a
  run still going, and runs have a time limit.
- **A run is recorded at the WebAssembly import boundary,** not in the hosts' context members: one implementation serves
  every host, and nothing a member does behind its import escapes the recording. A replay checks each import's name,
  arguments and the bytes it reads against the recording, and stops where the program asks for something else, naming
  the call ([Recording and replay](../deep-dives/recording)).
- **Recordings are the user's files,** made by `nanyx run --record <file>` and replayed by `--replay <file>`
  ([Recording and replay](../standard-tools/recording)). `--record` says that a recording holds everything the program
  read, in full, which may be secret, and a recording has no size limit.
- **The format is appended to and versioned.** Its header has the compiler's version and a hash of the program's sources
  and build options, without debug probes, and a replay refuses a recording another compiler made, or of another
  program. A recording is only promised to replay on the compiler that made it. Each call says which strand made it,
  so that how tasks and processes interleave can be added without changing the format.
- **Traces** ([#3199](https://github.com/nanyx-lang/nanyx/issues/3199)), decided on 2026-11-28: a trace is a call of a
  function, its values and what its contexts gave it, recorded in #2042's format, and replayed through the code as it
  is after an edit.
  - **What is traced:** each request an HTTP handler receives, and each test's run, kept automatically. Marking any
    function to trace can come later. `nanyx test --no-traces` keeps none, and neither does a run where the `CI`
    environment variable is `true`.
  - **What the editor shows:** every binding in the traced function, its value at the end of its line, as live mode's
    "every value" setting shows them. A replayed test shows its failure alongside its values: it stops at its first
    failed `assert`, as a test does, with the values up to there.
  - **A context call the trace doesn't have:** after an edit, the replay stops at that call, and the editor marks it as
    not in the trace, with the values up to there. Nothing real is ever called, so replaying on every save is safe.
  - **Requests** (#3314, agreed on 2026-11-29): each request is answered by a fresh instance of the program, so its
    calls are recorded apart from another's by a session of its own, with no interleaving to keep; a task within a
    request runs on one strand, as #2042 records it, and the `Strand` field is where tasks run at once would go
    (#1890, #1891). The request is in the recording as the calls of `nanyx:serve` that give it, so a request's trace is
    a plain recording. Traces are kept under the program's `@entry`, the handler the host routes every request to, so
    its newest 20 requests are kept in all, beside those pinned; keying by route waits for the host to say which
    matched. `nanyx run` says once, when it starts serving, that it keeps requests in full; `--no-traces`, `CI=true`,
    `--debug`, `--record` and `--replay` keep none, and `nanyx build` never traces. A request's trace is replayed by
    answering its request with one instance of the program as it is now, what the handler read, its `KeyValue` store's
    values among it, answered from the trace (built: [`nanyx traces`](../standard-tools/command-line#nanyx-traces)).
  - **Storage:** in the project, in a git-ignored `.nanyx/traces`, keeping the last 20 per function, with a command to
    pin a trace so it's kept. A function is its module's path and def name: a renamed function's traces stay under its
    old name.
- **The console host first.** Debugging a request in the HTTP host comes next; the browser host later. A test is
  debugged from the editor, `nanyx test --debug` ([Testing](../standard-tools/vs-code-extension#testing)).
- **Debugging a served program** (planned 2026-12-02). `nanyx run --debug` on a program whose host serves, such as
  `nanyx.http.host`, serves it as `nanyx run` does, built with probes, and the session lasts until it is stopped:
  - **Each request is a thread** of the session, named by its method and path, `GET /todos/3`, from when it arrives
    until it is answered. The Call Stack view lists the requests in flight, and a breakpoint stops whichever request
    reaches it.
  - **One request at a time, first.** While a request is stopped, the others wait their turn, in the order they came,
    so stopping one never leaves another half run beside it. Requests answered at once, each stopping on its own, come
    after.
  - **A crash stops its request** where it crashed, as a run's does; going on answers it with a 500, as `nanyx run`
    does, and the server carries on.
  - **No traces are kept** while debugging, as now. A request kept as a trace is debugged by replaying it under the
    debugger, with stepping backwards, from the Traces view's **Debug** button or `nanyx traces replay --debug`.
  - **Stopping the session stops serving**, and the server's address is in the program's terminal, as a run's is.

# Open questions

- **How tasks interleave in a recording,** once async has tasks and processes that run at once
  ([#1890](https://github.com/nanyx-lang/nanyx/issues/1890), [#1891](https://github.com/nanyx-lang/nanyx/issues/1891)).
  Recording a served program's requests is built ([Recording and replay](../standard-tools/recording)).
- **Snapshots for stepping backwards.** A step back runs the replay again from its start, which costs as long as the run
  took to get there. Snapshots of the program's memory at intervals would let it start from the nearest one instead;
  no issue yet.
- **Every local of a long function.** A statement's probe writes the parameters and the 64 locals bound last (see
  [Debug probes](../deep-dives/debug-probes)), so a frame with more in scope shows only those. To show them all and stay
  linear, a probe could write each local once, where it is bound, with the runtime's frame keeping its text until its
  block ends, and a mutable object written again when it changes; that changes `nanyx:debug`, the runtime and the
  adapter, and has a debug session write every local whether it stops there or not.
- **Evaluating at a breakpoint, what is left.** An expression is evaluated in a frame of a script or of the package's
  own files, pure, from its locals'
  printed text, and hovering shows a local or a part of one
  ([Evaluating at a breakpoint](../standard-tools/debugger#evaluating-at-a-breakpoint)). Still open:
  - **A dependency's frames**, and the standard library's, which would need the snippet compiled into that package.
  - **Locals it refuses**: a function and an `MArray`.
  - **Effects**, such as calling a function that reads a file. In a replay that would need the call answered from
    outside the recording.
- **Going on past a failed `assert` in a replay,** showing the values after it and every failure, not only the first.
  The test build would have `assert` write its message and go on, and the runner fail the test if one did; a possible
  later idea, with no issue yet.
- **Leak checks:** a debug run reporting reference-counted values still alive at exit, on top of the memory report.
- **Named holes,** `???name`, as in Agda and Idris: a hole with a name, so that the errors and the editor can tell two
  holes apart. Typed holes are built
  ([Unimplemented code](../getting-started/basics#unimplemented-code)); this is what is left of
  [#3200](https://github.com/nanyx-lang/nanyx/issues/3200).
- **Watch expressions,** as in Unison: a line marked to be evaluated on save, its result shown beside it and cached by
  the code it depends on. It would be the editor's way to evaluate an expression, before the debugger has one.
- **Views of a value of one's own,** as in Glamorous Toolkit: a context through which a type says how the debugger and
  live mode show it, as a table, a tree or a chart, as `ToString` says how it is written.
- **Fix and continue,** as in Smalltalk: edit a function while stopped in it and go on. With a recording, it could be
  replaying the run up to the same step through the new code, instead of changing the running program.

# Plan

| Step | Issue | After |
|---|---|---|
| The debug adapter: breakpoints, stepping and variables, in VS Code, with the program in a terminal: built ([Debugger](../standard-tools/debugger), [VS Code](../standard-tools/vs-code-extension#debugging)) | [#2041](https://github.com/nanyx-lang/nanyx/issues/2041) | |
| Every frame's locals as of its call, by printers with a budget: built ([The stack and variables](../standard-tools/debugger#the-stack-and-variables)) | [#3253](https://github.com/nanyx-lang/nanyx/issues/3253) | #2041 |
| The crashing frame's locals, from a probe before each call that never returns: built ([Crashes](../standard-tools/debugger#crashes)) | [#3257](https://github.com/nanyx-lang/nanyx/issues/3257) | #2041 |
| Recording a run's calls of WASI and replaying it, `nanyx run --record` and `--replay`: built ([Recording and replay](../standard-tools/recording)) | [#2042](https://github.com/nanyx-lang/nanyx/issues/2042) | |
| Recording HTTP requests and the scheduler's wait: built ([Recording and replay](../standard-tools/recording)) | [#2042](https://github.com/nanyx-lang/nanyx/issues/2042) | the above |
| The debugger on a recorded or replayed run, `nanyx run --debug --record` and `--replay`, with steps marked in the recording and a Calls scope: built ([A recorded run](../standard-tools/debugger#a-recorded-run)) | [#2042](https://github.com/nanyx-lang/nanyx/issues/2042) | the above |
| Stepping backwards in a replay, by running it again from its start: built ([Stepping backwards](../standard-tools/debugger#stepping-backwards)) | [#2043](https://github.com/nanyx-lang/nanyx/issues/2043) | #2041, #2042 |
| `dbg` output kept with each test by the test runner: built ([`nanyx test`](../standard-tools/command-line#nanyx-test)) | [#2103](https://github.com/nanyx-lang/nanyx/issues/2103) | `nanyx test` |
| `dbg` values inline in the editor: built ([dbg values](../standard-tools/vs-code-extension#dbg-values)) | [#2054](https://github.com/nanyx-lang/nanyx/issues/2054) | |
| Live mode: re-run on save when the entry needs only `Console`, `Async` and `FileSystem`: built ([Live mode](../standard-tools/vs-code-extension#live-mode)) | [#2055](https://github.com/nanyx-lang/nanyx/issues/2055) | #2054 |
| Live mode: a switch between `dbg` values only and every value: built ([Live mode](../standard-tools/vs-code-extension#live-mode)) | [#3201](https://github.com/nanyx-lang/nanyx/issues/3201), [#3198](https://github.com/nanyx-lang/nanyx/issues/3198) | #2055 |
| Traces 1: trace files and the store, `nanyx traces`: built ([`nanyx traces`](../standard-tools/command-line#nanyx-traces)) | [#3310](https://github.com/nanyx-lang/nanyx/issues/3310) | #2042 |
| Traces 2: each test's run kept as a trace: built ([`nanyx test`](../standard-tools/command-line#nanyx-test)) | [#3311](https://github.com/nanyx-lang/nanyx/issues/3311) | #3310 |
| Traces 3: replaying a trace through the code as it is now, showing every binding: built ([`nanyx traces`](../standard-tools/command-line#nanyx-traces)) | [#3312](https://github.com/nanyx-lang/nanyx/issues/3312) | #3310 |
| Traces 4: the editor's Traces view, replaying the picked trace on save: built ([Traces](../standard-tools/vs-code-extension#traces)) | [#3313](https://github.com/nanyx-lang/nanyx/issues/3313) | #3312 |
| Traces 5A: each request a served program answers kept as a trace, under its `@entry`: built ([`nanyx run`](../standard-tools/command-line#nanyx-run)) | [#3314](https://github.com/nanyx-lang/nanyx/issues/3314) | #3310 |
| Traces 5B: replaying a request's trace: built ([`nanyx traces`](../standard-tools/command-line#nanyx-traces)) | [#3314](https://github.com/nanyx-lang/nanyx/issues/3314) | 5A, #3312 |
| Debugging tests, `nanyx test --debug`, from the Testing view, a **Debug test** link and **Debug the current file**: built ([Testing](../standard-tools/vs-code-extension#testing)) | [#3293](https://github.com/nanyx-lang/nanyx/issues/3293) | #2041 |
| Evaluating a pure expression in a script's frame, from its locals' printed text: built ([Evaluating at a breakpoint](../standard-tools/debugger#evaluating-at-a-breakpoint)) | | #2041 |
| Evaluating in a frame of the package's own files, in the module it stopped in: built ([Evaluating at a breakpoint](../standard-tools/debugger#evaluating-at-a-breakpoint)) | | the above |
| Hovering over a local or its fields while stopped, without compiling: built ([Evaluating at a breakpoint](../standard-tools/debugger#evaluating-at-a-breakpoint)) | | the above |
| A served program debugged, each request a thread, one at a time | [#3588](https://github.com/nanyx-lang/nanyx/issues/3588) | #2041 |
| A served program's requests answered at once under the debugger, each stopping on its own | [#3589](https://github.com/nanyx-lang/nanyx/issues/3589) | #3588 |
| A request's or a test's trace replayed under the debugger, with stepping backwards, from the Traces view | [#3590](https://github.com/nanyx-lang/nanyx/issues/3590) | #3313, #2043 |
| Typed holes: a `???` says the type that goes there and what would fill it, in its error, on hover and as quick fixes: built ([Unimplemented code](../getting-started/basics#unimplemented-code)) | [#3200](https://github.com/nanyx-lang/nanyx/issues/3200) | |
