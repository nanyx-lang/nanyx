---
title: "Recording and replay"
description: "How nanyx run --record writes a run's calls of WASI to a file, and --replay answers a run from it"
order: 24.5
---

`nanyx run --record` and `--replay` ([Recording and replay](../standard-tools/recording)) record a run at the
WebAssembly import boundary: every value the program reads from outside comes through an import it calls, so a run is
determined by what its imports gave it. Recording there, rather than in the hosts' context members, means one
implementation serves every host, and nothing a member does behind its import escapes the recording. The runtime's code
is in `Nanyx.Compiler.Runtime/Recording`, and the command line's in `RecordCommand.cs`.

# Wrappers and the trampoline

A recorded or replayed run defines each import the program has of `wasi_snapshot_preview1`, and of the runtime's own
HTTP client, wait, key-value store, cache and TCP connections, `nanyx:http`, `nanyx:async` (see [Async](./async)),
`nanyx:keyvalue`, `nanyx:memorycache` and `nanyx:tcp`, and
of a served program's `nanyx:serve`, as a wrapper of its own, instead of the
real ones (`RecordedImports.define`). Wasmtime's WASI can't be called from .NET, since it reads and
writes the memory of the WebAssembly instance that calls it, so a recording wrapper calls it through a trampoline: a
small module that imports the program's memory and exports it as its own `memory`, and imports each call the program
makes and exports a function that calls it. WASI, called from the trampoline, writes into the program's memory, and so
do the runtime's own imports, which are defined for it in the trampoline's linker.

The trampoline needs the program's memory, so the program is built with its start function exported
(`WasmOptions.ExportStart`): it is instantiated, the trampoline is instantiated over its memory
(`RecordedImports.connect`), and then its start function is called.

Each WASI call the standard library makes has an entry in a table (`wasiCalls`) that says where it reads the program's
memory, and where it writes it: `path_open` reads its path, `fd_write` the buffers of its iovecs, `fd_read` writes into
its iovecs as many bytes as it read and the count. `args_get` and `environ_get` write as much as the `_sizes_get` before
them said. A call that fails writes nothing. The HTTP client's calls have entries too (`httpCalls`): `start` and
`send` read the request, `poll`, once a request is answered, and `send` write the kind of answer and give its length,
and `receive` writes the answer, as long as that length. So have the store's (`keyValueCalls`): `get` and `keys` give
the length of what they kept, which `receive` writes, so a request's trace holds what it read from the store, and
`set` and `delete` read their key and value and aren't made on a replay. The cache's are the same (`memoryCacheCalls`). So have the TCP connections' (`tcpCalls`):
`connect` reads the host, `borrow` the key and the host, `giveBack` what it keeps, `write` the bytes it sends and `secure` the server's name and the authorities it trusts,
which a replay checks, and `poll` and `receive` are the HTTP client's, so a request's trace holds what each connection
read, decrypted, and replays with no server and no certificate. `answering` and
`receiving` make the calls the two share. A program that imports a call of these modules the table
doesn't have isn't recorded (`RecordedImports.unsupported`, NYX0323).

A request's answer is recorded where the program found it: each `poll` that found it not answered yet, the scheduler's
`wait` and the `poll` that found it answered are calls of their own. So a replay is answered at the same `poll`, and
its tasks take their turns as the recorded run's did, though it waits for nothing: `wait` isn't made on a replay.

- **Recording**, a wrapper reads the bytes the call reads, makes the call through the trampoline, then reads the bytes it
  wrote, and appends the call to the recording.
- **Replaying**, a wrapper checks the call against the next one in the recording: its name, its arguments and the bytes
  it read. The arguments that are addresses in the program's memory aren't compared, since another build of the same
  program, one with debug probes, puts its values elsewhere: each call's entry lists them, and the bytes they point to
  are among those compared. It then writes the recorded bytes into memory and returns the recorded results, without calling WASI. It
  writes them where this run's call puts them, a part at a time, each worked out as the parts before it left memory:
  `fd_read`'s count first, then as much of its buffers as the count says. The pointers `args_get` and `environ_get`
  write into their buffer move with it. A call
  that differs raises `ReplayDiverged`, which stops the program with its stack, as a trap does, and is reported as
  NYX0321. So is a call past the end of the recording, and a program that ends before the recording does. A write to
  standard output or standard error, and `proc_exit`, are made too, so the replay writes what the run wrote, and ends as
  it ended.
- **Going live**, a replay whose watcher gives `WentLive` ([#3784](https://github.com/nanyx-lang/nanyx/issues/3784)),
  as `nanyx run --replay --live` does through `WasmRunner.runReplayingLive`, doesn't stop where it diverges.
  `Session.Diverge` tells the watcher where instead: the reason a divergence would have given, the call, how many
  recorded calls it had answered, and a trap from the trampoline's `nanyx.diverge`, caught, whose frames are the
  program's stack there. From then on the session is live, and each wrapper makes its call through the trampoline as a
  recording's does, writing nothing down. A call whose recorded writes don't fit goes live at that call, which is made
  and writes over them. A program that ends before the recording does ends as it ends. The command line skips the
  program's hash for such a replay, since replaying changed code is what it is for, and keeps the compiler's version.
- **Watched**, under `nanyx run --watch` (#3786), each run of a program that runs once is recorded in memory
  (`WasmRunner.runWatched`, kept by the CLI's `WatchedReplays`), and the next run replays it, going live, with its
  writes unchecked, as the program has changed. A replay whose watcher gives `RecordsTo` records its own run as it
  goes: each call it answers, as the recording has it, and each it makes once live, so the run after it replays this
  one. `Answered` is told, once the replay ends, how many recorded calls it answered, which the watch reports with where
  it went live.

# The file

A recording is a header and then entries, appended as the program runs, flushed after each call, and never rewritten
(`RecordingFile`). The header is the bytes `NYXREC`, the format's version, the compiler's version and the program's
hash. Each entry starts with a byte that says its kind:

| Kind | Holds |
|---|---|
| Import name | A number, and the module and name of the import it stands for in the calls that follow, written before the first call of it. |
| Call | The strand that made it, the import's number, the step, the arguments, the bytes it read, its results, and the bytes it wrote, each with its address. |
| Ended | The exit code the run ended with. |

Numbers are LEB128, signed ones zigzagged, and strings and byte arrays are written by their length first. A reader stops
at a kind it doesn't know, so a later version can add kinds, and at an entry the file ends in the middle of, as one
does when the program writing it was killed: the calls before it replay, and the replay stops where they end.

- **The strand** is the line of execution that made the call, always 0 for now. A program whose tasks or processes run
  at once will need the recording to hold how they interleave ([#1890](https://github.com/nanyx-lang/nanyx/issues/1890),
  [#1891](https://github.com/nanyx-lang/nanyx/issues/1891)); each call already says which strand made it, so that can be
  added without changing the format.
- **The step** is the count of statement probes the program had passed when it made the call, in a build with debug
  probes (`WasmRunner.runListeningRecorded`), and 0 in one without. A replay under the debugger checks it against its
  own count where both have one, and the debugger will replay to a step to step backwards
  ([#2043](https://github.com/nanyx-lang/nanyx/issues/2043)).

# Under the debugger

`nanyx run --debug --record` and `--replay` run the program with debug probes and its start exported, and the debugger
watches the run through a `RecordingWatch`: the step, each call made or answered, and a divergence, which it hears
before the program stops, as it hears a crash, so it stops there with the frames still on the stack. It keeps each call,
with the member that made it: the outermost frame of the shadow stack in a file of the standard library or a package,
the function the program's own code called (`RecordedCalls.memberOf`). The Calls scope pages them by `start` and
`count`, newest first, under a reference of its own, and writes each within the budget locals are written in.

# Stepping backwards

A replay steps backwards ([#2043](https://github.com/nanyx-lang/nanyx/issues/2043)) by running again from its start, as
`stepBack` and `reverseContinue` ask, with `supportsStepBack` said for a replay alone. The debugger counts each run's
statements and keeps where each was and whether it shows its frame (the host's start, a function the compiler made,
isn't shown). From where it stopped, `DebugSession.stepBack` finds the last statement before at the same depth or
shallower, and `DebugSession.reverseContinue` the last on a breakpoint, or the first it shows. The run it steps back
from ends at its next probe, as a terminated one does, and the next runs, ignoring breakpoints, until it has passed that
many statements, and stops there. Each run starts with a new store, shadow stack and Calls scope.

A run again writes what the program writes (`RecordingWatch.Echoes`) only from the furthest statement any run had
reached when it started: a run stopped before the statement it is at runs, so what came before it was written. No
snapshots are kept: going back costs as long as the run took to get there.

# The program's hash

The hash a recording is of covers the compiler's version, the build options that change what the program does
(inlining, and `--yield-at-every-wait`, which makes each wait stop and changes the calls the program makes), and the
text of each file of the program's own code, named as its table of places names it (`ProgramHash`). The standard
library comes with the compiler, so its version stands for it. Debug probes are left out, since they make no call a
recording holds, so a recording made without them replays in a build with them. A replay refuses a recording whose
compiler or hash isn't this one's (NYX0320): a recording is only promised to replay on the compiler that wrote it. One
that goes live checks the compiler alone.

# Traces

A trace ([#3199](https://github.com/nanyx-lang/nanyx/issues/3199)) is a recording of one call of a function, kept to be
shown and replayed in the editor through the code as it is then, so it has no program hash
(`Nanyx.Compiler.Runtime/Recording/TraceFile.fs`). Its file is the bytes `NYXTRC`, the format's version, and a header:
the function, its module's path and its def's name, what made the call, a test by its name or a request by its method
and path, when, in milliseconds since 1970, and the compiler's version, its strings written by their UTF-8 length
first, as .NET's `BinaryWriter` writes them. A recording of the call follows, as `RecordingFile` writes one, with an
empty program hash.

A project keeps its traces in `.nanyx/traces` under its root (`TraceStore`), which `save` makes with a `.gitignore` of
`*`. Each function has a directory, `<module>/<def>`, each name escaped as a file's name can be on any system, a
character it can't have written `%` and its code. A trace's file is named by when it was made, so its function's are in
order by name, and a pinned one's name ends `.pinned.nyxtrace`. Saving a trace prunes its function's to the newest 20
not pinned, and so does unpinning one. `nanyx traces` lists, pins and unpins them (`TracesCommand.cs`).

`nanyx test` keeps each test's run as a trace (`WasmTester.run`, given the name the test build exports its start
function by). Each test runs in an instance of its own, so its wrappers record exactly its calls, as a recorded run's
do (`RecordedImports.define`), and are connected to the real calls once it is instantiated, before its start function
runs. The calls end with how the test ended, and the CLI saves them under the test's def, with its name as what made
the call. A build with an import a recording can't hold runs its tests untraced. `--no-traces`, or a `CI` variable of
`true`, builds the tests without their start exported, as before.

`nanyx traces replay` runs a traced test as `nanyx test` runs one test (`TestIn`, given the trace), its build showing
the values of the project's own files (`--show-values`), and the test's wrappers replaying the trace's calls
(`TestRecording.ReplayedFrom`). Its code may have been edited since, so its writes to standard output and error are left
out of what is checked (`RecordingWatch.WritesUnchecked`): the trace's are passed over, and the code's are made. The
values come back as the test's `dbg` hits do, and go under its report or to `--dbg-to`'s channel.

A served program's requests are traced by `nanyx run` (`WasmServer.answer`, given a `RequestTracing`). Each request is
answered by a fresh instance in a store of its own, so a request's calls are already apart from another's, whatever
runs at once, and each instance gets a recording session of its own. The request comes in, and the response goes out,
through `nanyx:serve`, which the call table holds too: `request` writes as many bytes as `requestLength` said, and
`respond` is made on a replay, as a write to standard output is. So a request's trace is a plain recording, its request
among its calls, and a replay is given the request as it is given any input. The real `nanyx:serve` is defined in the
trampoline's linker (`RecordedImports.connect`'s `defineOwn`). A trace is kept under the program's entry, the def its
host's `run` is given (`LiveMode.entryName`), by its method and path. The program is built again with its start exported
for this, once, when `nanyx run` finds it is served; `nanyx build` never exports it.

`nanyx traces replay` replays a request's trace (`WasmServer.replay`) by answering it with one instance of the program
as it is now, built with its start exported and showing its own files' values, through the same code that answers a
request when serving (`answerRequest`), its calls replayed from the trace with its writes unchecked. `respond` is made,
so the replay has the response the edited handler gives. What the handler reads from the key-value store is answered
from the trace, and its `set` and `delete` aren't made, so the replay is given a store in memory alone, which the
trampoline links to and nothing calls. The CLI reports it as `nanyx test` reports a test, named by the
request, so the editor's Traces view reads a request's replay as it reads a test's.

A replay that diverges, a run's or a trace's, stops with the program's stack. A host function that throws makes a trap
with no frames, so the wrapper calls a function of the trampoline that traps (`nanyx.diverge`), whose frames are the
program's under it, and the divergence carries that trap (`ReplayDiverged`); the trampoline's own frame is left out.
