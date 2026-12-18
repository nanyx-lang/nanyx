---
title: "Debug probes"
description: "How a debug build tells the runtime where it is, keeps a shadow stack, and writes a frame's locals"
order: 16
---

A program built with debug probes calls the runtime at the start of each function, at each statement and at each
place a function ends, and the runtime keeps a shadow stack from them and can ask for the locals of the frame it is in.
They are the foundation of the [debugger](../standard-tools/debugger), `nanyx run --debug`. Only code that listens to
them asks for them (`WasmOptions.Probes`): the debugger does, and the tests do.
Nothing else listens, so no command builds with them: `nanyx run` and `nanyx test` compile without them, as a release
build does, and so do `nanyx build` and `nanyx wasm`, whose module another WebAssembly runtime, without the imports
below, may run. The probes made most of a program's code: `examples/shop.nyx`, compiled as `nanyx run` compiles it, is
2.69 MB of WebAssembly text with them and 0.93 MB without
([#2225](https://github.com/nanyx-lang/nanyx/issues/2225)).

# Probes in the core IR

A probe is a core IR expression, `Probe(kind, locals)` (`CoreIr.fs`), of unit type, at a place (see
[Crash stacks](./crash-stacks#places-in-the-core-ir)). The lowering puts one before each statement of a block, written
to write the locals in scope there: the function's parameters, and the 64 locals bound last (`CoreIrProbes.probeLimit`,
kept in order in the scope as each `def` binds one). Only a function with more than 64 locals in scope at once, which is
code a program generates, shows fewer than all of them; writing them all made a function of n locals n² in size, and one
of 8,000 ran the compiler out of memory ([#2488](https://github.com/nanyx-lang/nanyx/issues/2488)). It wraps each function the source writes, a lifted lambda among them, in
`CoreIrProbes.around`: an entry probe, which names the function and writes its parameters, and a return probe at each
place it ends. A function that ends in a call ends before the call, so that a tail call stays one, and the callee's
entry follows, but for a call that never returns, one of a function whose result is `undefined`, as `crash`'s is
(`CoreIrProbes.endsTheProgram`), which keeps the frame, so that the debugger shows the frame that crashed; one that ends
in another value ends once it has it, in a local. Such a call, wherever it is, has a probe of its own just before it,
a crashing probe (`CoreIrProbes.beforeCrash`, from `CoreIrLower`'s `CallDefinition`), which writes the locals in scope
there, as a statement's does. A
local is written only if a `dbg`
printer can write its type (`CoreIrLowerDbg.printable`), and not a cell's, whose local holds its box.

A probe uses none of its locals, so reference counting never keeps a value alive for one, and a debug build frees and
reuses memory as a release build does. The crashing probe is the exception: nothing after it reads anything, so every
local but the call's arguments would be dead there, and given up. It borrows the locals it writes
(`CoreIrCounting.operands`), which keeps them alive to it; the program ends there, so that costs nothing on the way
out. But it writes only those whose keeping changes nothing before it (`CoreIrCounting`'s `crashingProbesTrimmed`): not
a value on the heap the code took over on the way there, by an owning use, such as passing a list to `list.map`, or as
a value a `match` takes apart, either of which may reuse its memory in place. Keeping such a value would copy where the
code reused, on every run of a debug build, not only one that crashes: a loop that maps a list it owns before a check
that calls `crash` copied the list each time round, 51 times the allocations and 2.8 times the work for 50 maps of
1,000 elements. The inliner doesn't count probes in a function's size, so debug and release
builds inline alike, and a probe inlined with its function keeps the place it was written at, with the calls it was
inlined through.

A coverage point of [`nanyx test --coverage`](./test-coverage) is a probe too, of the kind `Covered`, with no locals,
which the emitter writes as a store to the module's coverage block, not a call of the runtime.

# The code

The emitter writes a probe as a check of whether the runtime is probing: the start function sets a global,
`$__nanyx_probing`, from the runtime's `nanyx:debug` `enabled` before anything else runs, and each function with probes
copies it into a local when it starts, which can stay in a register. When it is set, the probe calls `nanyx:debug` `probe` with its
number; if that gives 1 or 2, it writes each of its locals that is still alive there through its printer, and passes the
local's name and text to `nanyx:debug` `local`, and then calls `nanyx:debug` `written`, so that the runtime knows they
are all written and the statement hasn't run: where the debugger stops. 1 asks for each local within a budget, 2 for it
in full (`LocalsWanted`): before each local the probe sets the global `$__nanyx_show_budget` to 256 characters, or to
-1, no limit, and once they are written it sets it back to what it was. A local is still alive where the rest of the code reads it and doesn't
bind it again (`CoreIrEmitReads.ChainReads`, worked out once for each chain): one never read again may have been given up
already. A probe that a printer
takes its argument over from first gives it a reference of its own.

A crashing probe writes its locals whatever the rest of the code reads, since it reads them itself.

In a build with probes, the printers keep to that budget (`PrinterTools.Budgeted`): each first checks whether it is
spent (`__nanyx_show_spent`), and writes `…` if it is, so that it stops going into the value, not only writing it; one
of a value with no parts, a number, a string or a char, takes its text's length from it (`__nanyx_show_take`); and the
rest of a list ends in `, …` once it is spent. The global is -1 but while a probe writes, so `dbg` and `assert`, which
share the printers, write in full; a printer runs no code of the program's and passes no probe, so a `dbg` can never
run while a probe writes. A printer that ran the program's code, such as a type's own `toString`, would save the
budget before that call and restore it after, as a probe does. A build without probes has printers without the checks, and its code is the same as before
there was a budget. With them, a module that `dbg`s a list and a record is 21% larger, and does 0.18% more work.

Before the probe's code go the marker of its place and its own, `;;@probe 3 statement` or `;;@probe 1 entry count`.
`WasmBinary` writes each probe into the table of places, `nanyx.spans`, by its number: its kind, its function's name for
an entry, and its place, so the runtime knows each probe without the program telling it more than a number.

# The runtime

`Probing.define` answers the imports. Without a listener, `enabled` gives 0 and the program never calls the runtime;
with one (`WasmRunner.runListening`, an `IProbeListener`), each probe the program passes is given to it by its number in
the table, and it says whether it wants the locals. `ShadowStack` keeps the frames from the probes, innermost first,
each at the place of the last probe it passed: an entry pushes a frame, a statement or a crashing probe moves the top
one, and a return pops it. A function inlined into another has a frame of its own, since its probes were inlined with it. A crash's `nanyx:crash`
`report` tells the listener too (`IProbeListener.Crashed`, through `CrashImport.defineWith`), before the trap, while the
frames are still on the stack.

# The debugger

`nanyx run --debug` (`DebugCommand.cs`) compiles the program with probes and runs it under `DebugServer`, a Debug
Adapter Protocol server on its standard input and output (`Dap` frames the messages). The program runs on a thread of
its own, and what it writes goes to files (`ProgramIo.ToFiles`) that the server sends on as `output` events as they
grow. The server is its listener. It keeps the shadow stack and decides at each probe whether to stop, by
`DebugSession`, which knows the breakpoints and how the program goes on and has no other state:

- **A breakpoint** is a line of a file, as the table of places names it, moved to the first line at or after it with a
  statement probe (`SpanTable.statementLines`).
- **Steps** are measured by the shadow stack's depth. A step in stops at the next statement. A step over stops at the
  next statement at the same depth or shallower, and a step out at the next one shallower. A pause stops at the next
  statement, or the next function's entry, since a loop that calls itself may have no statement. The client's request
  only sets a flag, which the program's thread takes into the session at its next probe: the session is shared under a
  lock that a running loop takes at every probe, and a lock isn't fair, so a request that waited for it could wait as
  long as the loop runs.
- **The place it stopped at** isn't stopped at again until another probe has passed, so that resuming at a breakpoint
  goes on.

A served program is served under the server instead of run (`DebugTarget.Serve`, `WasmServer.serveDebugging`): a thread
takes the requests as they come, each told to the server, which sends a `thread` started event for it, numbered in the
order they came and named by its method and path, and the program's thread answers them one at a time, in that order,
each with a fresh instance whose probes the server answers. Since only one instance runs at once, the server keeps one
run's state, the shadow stack, the frames' locals and how the program goes on, and drops it as each request starts, so
that stepping stays in its request; the thread it stops is the request being answered, and a request waiting its turn
has no frames. Answered, a request's thread exits. Ending the session cancels the serving, and a probe of the request
being answered raises out of it.

To stop, the probe answers for the locals in full, the program writes the frame's locals, and its `written` blocks the
program's thread until the client resumes it. A probe in a file of the standard library or a package answers for none,
and stops, when it does, in the probe itself: that code makes values a part at a time, an array with
`__nanyx_array_new` before its elements, which a printer would read half made. While a probe's locals are written, the
probes of the code the printers run, a map's `toList`, are passed over: they would write their own locals, a map among
them, again without end, and their entries and returns come in pairs, so the shadow stack is as it was. At every other statement it asks for them within the budget, and keeps
them without stopping. The server keeps each frame's locals by its depth, dropping a depth's when a frame is entered or
left there, so a frame further out has its locals as of its last statement, the call it is in, each cut short at 256
characters. The budget is what makes asking at every statement affordable: a recursion over a list of 5,000, whose
locals at each call include the rest of the list, wrote 74.5 million characters in 1,934 ms asking for them in full at
each statement, and writes 2 million in 303 ms within the budget, against 421 ms asking for none
([#3253](https://github.com/nanyx-lang/nanyx/issues/3253)). A crashing probe always asks for them in full, without
stopping, and keeps what it writes as its frame's: it runs once, on the way into a crash, so a run that doesn't crash
never pays for it. The crash then shows the frame that called the function that never returns with those locals,
**Locals at line N**. A crash's `report` stops it with reason `exception`.
The Variables view gets each local's text read back into a tree (`ValueTree`), whose parts are references the client
expands, numbered afresh at each stop.

# Evaluating at a breakpoint

The server answers `evaluate` ([Evaluating at a breakpoint](../standard-tools/debugger#evaluating-at-a-breakpoint)) in
the frame the client names, with that frame's place and the text of its locals, through the target's `Evaluate`, which
`nanyx run --debug` gives a script and a package (`EvaluateCommand.cs`). The program isn't touched: the expression is
compiled into a copy of the file the frame is in and run as a program of its own, so whatever it does, the run, and a replay's calls and steps, are as
they were.

- **The snippet** (`Evaluation.snippetSource`) is the script with its top-level expressions blanked, so the copy runs
  none of them, and each top-level value the entry computes replaced by `???`, which a value is built from only when it
  is read. At its end the copy has a function, `nanyxEvaluatedAtBreakpoint`, that binds each local the expression
  mentions (`Evaluation.mentioned`), `dbg`s each, then `dbg`s the expression, and a call of it. A package's file is a
  named module, which runs nothing at its top level, so the function is called by an `@entry` of the copy's own, and
  the module's `@entry`, if it has one, is blanked; so is a file it imports (`Evaluation.withoutEntry`). The function is
  inside the module, so it sees its private definitions and imports, and builds a value of a type the module declares.
- **A local** is bound to the text the frame wrote for it, rebuilt as source (`Evaluation.rebuild`), with its type
  written out when it has no type variables (`Evaluation.typeText`), so that `[]` and `"x"`, which a char's value is
  written as, read as what they were. Braces in a string are escaped, and `NaN` and the infinities written as a
  division. A local whose text can't read back is refused before compiling, with the reason: one cut short, a function,
  a value no printer writes, and an `MArray`. A quantity stored as a float can be used, as its text reads back exactly.
  So is a local the source has in scope there (`Evaluation.localsAt`) that the frame wrote no value for, which would
  otherwise read as unknown.
- **Compiling** a script's copy goes through `Script.compileSourceIn`, with the packages the program found. A package's
  goes through `Package.compileSourceReading` as the file the frame is in, so its imports resolve as the build's did,
  with each of the package's files read as it was when the debugger started: the evaluator reads them all then
  (`CliCommands.PackageEvaluator`). The modules it imports are checked once, and kept while their text is the same, as a
  compile keeps any module it imports, so a later evaluation checks only the frame's module. The types of a frame's
  locals come from its file as the build checked it, compiled once per file. An error on a local's line
  is NYX0324, since the local's text didn't read back. An error that the expression needs a context, `NYX0205` or
  `NYX0211`, is NYX0325: an expression can only call what is pure. Any other error is given as the compiler gave it.
- **Running** it with `WasmRunner.runBinaryWithDbg` collects each `dbg` by its line. The expression's is the answer. Each
  local's is the round trip: the rebuilt value written again must be the text the frame wrote, or the expression is
  refused, NYX0324, naming the local, so a value is never used approximately. A crash gives its message.

The answer's text is read back into a tree, as a local's is, so a result expands in the client.

Hovering, an `evaluate` whose `context` is `hover` (the server says `supportsEvaluateForHovers`), is answered from the
frame's locals alone, and never reaches `Evaluate`: the editor asks at every move of the pointer, and compiling a snippet
takes a second. The expression is read as a path (`ValueTree.path`), a local's name and the names of the parts it is
in, `p.x` or `pair.0`, and found among the frame's locals read back as trees (`ValueTree.partAt`), which the server
keeps by the frame and the name until the program goes on. Anything else is refused, and the editor shows nothing.

# `dbg`

A module with probes gives what each `dbg` prints to the runtime too: `nanyx:debug` `dbg(file, line, column, text)`,
the file's name and the text as strings, says whether the runtime has dealt with it, and when it hasn't the program
writes `[file:line] text` to its stderr itself, as a module without the import does (`EmitContext.DbgToRuntime`). The
runtime's handler is the host's (`Probing.defineDbg`): `WasmRunner` leaves it to the program, so that it keeps its place
among what else the program writes to stderr, and `WasmServer` writes it to the server's log with the request it came
from ([Hosts](../standard-tools/hosts#where-dbg-prints)). A module compiled with `WasmOptions.DbgToEmbedder` imports
`nanyx:debug` `dbg` in the same way but none of the probes' imports, for an embedder that only wants `dbg`, such as a
page.

`nanyx run --show-values` builds a program that writes every value its own code binds or gives as if it were a `dbg`
(`WasmOptions.ShowValuesIn`, the files whose code it shows). Before it is lowered, `ShownValues.wrap` puts a call of
`__show`, a name no code can write, around each such value: a local `def`'s that isn't a function, at the `def`; a
top-level one's, at its value, since a top-level item comes back from the type checker without a span of its own; each
statement whose value isn't `()`, a block's last among them; and a lambda's body that isn't a block. It leaves out a
written `dbg`, whatever the compiler made up, a node with no file and a definition whose name starts `__`, such as a
derived instance's, written at the code that needed it, and the script's own entry point, `__script`, is the one such
definition it goes into. `__show` is lowered as `dbg` is, but calls `nanyx:debug` `value` in place of `dbg`, with the
same arguments, and its printer, `ShowingAny`, writes a value as `dbg`'s does only where `CoreIrLowerDbg.printable`
says it can, and otherwise by its type, `<value of MArray(int)>`, so that showing a value never makes a program fail
to compile. A sequence is always written by its type, `<sequence of int>`, and never pulled. The runtime's `value` is
`Probing.defineDbg`'s handler too, with the hit's `Kind` `ValueShown`, and the channel `--dbg-to` writes says so in each
line's `kind`. A program built without it is unchanged: it imports `value` only when it shows a value.

It reports each function of those files it enters too, so that an editor can fade those it didn't
([#3440](https://github.com/nanyx-lang/nanyx/issues/3440)): a function that ran may show no value, as one that only
prints does. `ShownValues.wrap` puts a call of `__entered` around each lambda's body, a top-level def's, a local one's
or one written inline, inside the names of its contexts, if it has any, with the lambda's span. It is lowered to a `Dbg`
whose `DbgSite.Kind` is `EnteredFunction`, before the body, which stays in tail position, and emitted as a call of
`nanyx:debug` `entered(file, line, column)`, where the function starts, with no text, and nothing the program writes
itself: a module that gives `dbg` to nothing has no call. Inlined or specialised, each copy of a function keeps its
call, with its place. The runtime's `entered` gives the handler each function's first entry, a `FunctionEntered` hit,
and none after (`Probing.defineDbg` keeps the places it has seen), so that a loop that enters one a million times
costs a host call each time but reports it once. Before the program runs, the CLI lists every function the build may
enter (`CodeGen.shownFunctions`, from `ShownValues.functionsIn`, the same walk as `wrap`), with each top-level def's
name as the file writes it, and each top-level def that is a function and that the build left out, as nothing calls it
(`ShownValues.withSource`, from the files parsed again): one never compiled never runs. Where each ends is read from the
file's text. `--dbg-to` writes them as lines of the kind `function`, and each entry as one of the kind `entered`; a
replay's `--format json` writes them as its `functions` object and its test's `entered` (see
[`nanyx traces replay`](../standard-tools/command-line#nanyx-traces)). A test's output and a server's log leave entries
out, as they have no text.

# What it costs

Without a listener, a probe is a read of a local and a branch. Against the same program built without probes, with the
module's size and the fastest of 21 runs:

| Program | Without | Without a listener | Listening | Reading locals at every statement |
|---|---|---|---|---|
| `fib(30)`, a call for each node | 2.3 KB, 9.9 ms | 7.0 KB, 13.4 ms (+35%) | ×62 | ×60 |
| A tail-recursive loop of 30 million | 2.4 KB, 61 ms | 7.2 KB, 75 ms (+22%) | | |
| `map`, `filter` and `fold` over 300,000 | 4.6 KB, 13.1 ms | 11.2 KB, 16.4 ms (+25%) | | |

Reading the global at each probe rather than a local cost about twice as much (+42% for the loop, +57% for the lists).

Reading every frame's locals at every statement costs little more than listening, with each written within the budget:
it is the call to the runtime at each probe that costs.

The design call, how a frame's locals stay reachable: they are written by the program when the runtime asks, at the
probe, rather than spilled to a shadow frame in linear memory at each probe. Spilling would cost stores at every probe
while a debugger listens, and would leave the runtime with references that reference counting may already have given
up, since a local is dropped after its last use, not at the end of its scope; keeping them alive would change when
memory is freed, and stop in-place reuse, in every debug run.
