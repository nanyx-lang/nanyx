---
title: "Debugger"
description: "Stopping a program at breakpoints, stepping it, and seeing its stack and variables, through the Debug Adapter Protocol"
order: 6
---

`nanyx run --debug` runs a program under the debugger. It builds the program with
[debug probes](../deep-dives/debug-probes), so that it can stop at any statement, and speaks the
[Debug Adapter Protocol](https://microsoft.github.io/debug-adapter-protocol/) on its standard input and output. An
editor that speaks it is the other end: it sets breakpoints, steps the program and shows its stack and variables. The
[VS Code extension](./vs-code-extension#debugging) runs it for its `nanyx` debug type, so pressing F5 in a `.nyx` editor
debugs the file. The command takes what `nanyx run` takes, a script or a package, and the program's arguments after it:

```text
nanyx run --debug tool.nyx -- --verbose
```

What the program writes to its standard output and standard error goes to the editor, which shows it as the program
runs, in VS Code's Debug Console. Its standard input is empty, so `readLine` sees the end of input at once. It can't be
given with `--profile`, `--check-memory`, `--memory` or `--dbg-to`. It can be given with `--record` or `--replay`, to
debug a run as it is recorded, or a recorded run again ([A recorded run](#a-recorded-run)). A program that is served,
such as an HTTP host's, is served under the debugger ([A served program](#a-served-program)).

# A served program

A program whose host answers requests, such as one under the [HTTP host](../advanced/hosts#the-http-host), is served by
`nanyx run --debug` as `nanyx run` serves it, built with debug probes, and the session lasts until you stop it, which
stops serving. The server's address is written to standard error, the program's terminal under `--dap-port`.

Each request is a thread of the session, named by its method and path, `GET /todos/3`, from when it comes until it is
answered, so the Call Stack view lists the requests in flight. A breakpoint stops whichever request reaches it, and
stepping stays in the request it started in. Requests are answered one at a time, in the order they came: while one is
stopped, the others wait their turn, as threads with no frames yet. A request that crashes stops where it crashed, as a
run does, and going on answers it with a 500; the server carries on. Evaluating and hovering work as in a run of the
package. No request is kept as a trace while debugging.

# In a terminal

With `--dap-port`, the debugger speaks the protocol on that port of 127.0.0.1 instead, for one editor to connect to,
and the program has the process's own standard streams. Run in a terminal, it reads what you type there and writes
there, as `nanyx run` does. Port 0 has the system choose a free one. The debugger writes the port it listens on to
standard error, and with `--dap-port-file`, to that file too, whole, for the editor that started it:

```text
nanyx run --debug --dap-port 0 --dap-port-file /tmp/nanyx.port tool.nyx
```

It listens on 127.0.0.1 alone, so nothing off the machine can reach it, and for one connection. This is how the
[VS Code extension](./vs-code-extension#debugging) runs a program by default: in a terminal of its own, which the
session connects to.

# Breakpoints and stepping

- **A breakpoint** is on a line. It stops the program at a statement that starts on that line, before the statement
  runs. One on a line with no statement, such as a blank line or a `def` of a function, moves to the next line that has
  one, and the editor shows it there. One past the last statement of its file has none, and the editor shows it greyed.
- **Continue** runs to the next breakpoint.
- **Step over** runs to the next statement of the function the program stopped in. It runs through the functions it
  calls, and when the function returns, it stops in the function that called it.
- **Step into** runs to the next statement, in a function the current one calls too.
- **Step out** runs to the next statement of the function that called the current one.
- **Pause** stops a running program at the next statement it reaches, or at the next function it enters.
- **Stop on entry**, the launch configuration's `stopOnEntry`, stops the program at its first statement.

A function inlined into another is stepped into and out of as if it were called, since its probes were inlined with it.
A function that ends in a call to another ends before it, so that the call is a tail call. Stepping out of the callee
goes back past it, to the function that called both.

# The stack and variables

The stack is the functions the program is in, innermost first, each with its file and line. A function is named as the
program writes it, as a [crash's stack](../deep-dives/crash-stacks) names it. A file of the standard library's is shown
by its name, without a file to open, and the functions the compiler makes, such as the host's start, are left out.

A frame's variables are its locals: its parameters, and the locals it has bound so far that are still alive. Each is
written as [`dbg`](../stdlib/console#dbg) writes it. A record expands into its fields, a tuple into its parts, a list, a
set or an array into its elements, a map into its entries by key, a tag into its payload's parts, and a type of your own
into its shape's. A function's value says it is one, `<function int -> int>`, and a value no printer writes says its
type, `<value of MArray(int)>`. A frame of the standard library's or a package's shows no locals: their code makes
values a part at a time, an array before its elements, which would be shown half made. Stepping into one, and stopping
in it, works as in your own code.

The frame the program stopped in shows its locals whole, as they are. A frame further out shows them as they were at
its last statement, the call it is in, under **Locals at line N**, though the program never stopped there. To keep that
cheap, a frame's locals are written at every statement with a budget of 256 characters each, so a large value further
out ends in `…`, and the scope says its values are cut short: stop in that frame to see them whole
([#3253](https://github.com/nanyx-lang/nanyx/issues/3253)).

# Evaluating at a breakpoint

Where the program stopped, an expression typed in the editor's console, or added as a watch (in VS Code, the Debug
Console and the **Watch** view), is evaluated with the frame's locals in scope, and what the code there sees: the
script's definitions, or, in a package, its module's definitions, private ones among them, and what it imports. Its
value is written as [`dbg`](../stdlib/console#dbg) writes it, expanding as a local does:

```nanyx fragment
total / count       -- 2.5
words |> list.map(string.length)
```

The expression is compiled against the script or the package as it was when the program started, whatever has been
edited since, and run apart from the program, so
evaluating it changes nothing the program sees. It can only call what is pure: one that needs a context, such as
`println` or reading a file, is refused ([NYX0325](./errors#nyx0325-expression-at-a-breakpoint-that-has-effects)), and
so is one that doesn't type-check, with the compiler's error. One that crashes says so, with the crash's message.

Each local the expression names is rebuilt from how the frame wrote it, and checked: written again, it must read the
same, or the expression is refused, naming the local ([NYX0324](./errors#nyx0324-value-an-expression-at-a-breakpoint-cant-use)).
So a local the expression can't use is never used approximately. Those it can't use yet are:

- a function, and a value no printer writes, `<value of …>`;
- a mutable array, `MArray`, of which an expression would only get a copy;

- a local of a frame further out whose value was cut short, `…`: stop in that frame to use it whole;
- a value of a protected or private type, in a frame outside the module that declares it, which can't build one;
- a local the frame has no value for at that line, though the source binds it, since the program's code doesn't keep
  it there: one it doesn't use again, or a function the compiler applied where it was bound.

Hovering over a local while the program is stopped shows its value, and over `p.x`, the part `x` of `p`, with parts
named as the Variables view names them; the value expands as it does there. Hovering never compiles anything, so it
answers at once, and shows nothing over anything else: type an expression in the Debug Console to evaluate it.

Evaluating works in a frame of the script being debugged, or of the package's own files; a frame of the standard
library's, or of a dependency's, can't evaluate an expression. In a replay, evaluating an expression doesn't change the run: the Calls scope, and where
stepping back goes, are as they were.

# Crashes

A crash, an `assert` that fails, or an error the compiler deferred to run time stops the program where it crashed,
before it ends, with the crash's message. The stack shows the frame that crashed, and the frames that called it. A
function whose last call never returns, such as a call of `crash`, keeps its frame for it, which a tail call wouldn't.
The frame that called a function that never returns, such as `crash`, shows its locals as they were at that call, as
**Locals at line N**, though the program never stopped there: all those in scope, but for a list, record or other value
on the heap that the code had already handed on, or taken apart, on the way to the call, which it may have reused. A
crash of another kind, such as an index out of range, shows the frame's locals as of its last statement, as for a frame
further out. Continuing ends the program, as `nanyx run` ends it: the crash's stack goes to the
Debug Console, or to the terminal the program runs in, and the program's exit code is 1.

# A recorded run

`nanyx run --debug --replay <file>` debugs a run [recorded](./recording) before, by `nanyx run --record`, with or
without `--debug`: it reads the files, the environment, the time, the random numbers and the HTTP responses the
recorded run read, so it stops at the same places with the same values, as often as you run it. `nanyx run --debug
--record <file>` records the run it debugs.

The frame the program stopped in has a second scope, **Calls**, with each call the run made to read or write outside,
newest first, as many as the editor asks for at a time. Each is named by the function of the standard library or a
package the program called that made it, with what it read, or its arguments, and what it gave back, as
`file.read → path_open('data.txt') = 0`. It expands into its arguments, the bytes it read, its results and the bytes it
wrote. A value longer than 256 characters is cut short, ending in `…`, and expands into the whole.

A recording made under the debugger marks each call with the statements the program had run when it made it, and a
replay under the debugger checks it: a replay that reaches a call at another statement stops there, as a crash does,
with the message, and continuing ends it ([NYX0321](./errors#nyx0321-replay-that-diverged)).

A browser app is replayed differently: `nanyx run --replay <file>` opens a timeline saved from its page, replays its
messages from `init` and pauses at the last step, to step through in the Timeline view rather than the debugger
([Saving a timeline](../advanced/hosts#saving-a-timeline)).

# Stepping backwards

A replay can go backwards, as the editor offers once it has one (in VS Code, **Step Back** and **Reverse** in the debug
toolbar):

- **Step back** goes to the statement before, in the function it stopped in or the one that called it, as a step over
  would have stopped at it going forwards.
- **Continue backwards** goes to the last breakpoint before, or, with none, to the program's first statement.

The debugger goes back by running the replay again from its start, to that statement, which a replay does exactly: the
same values, the same stack, and the same calls in the Calls scope, as of then. It writes nothing the program wrote
already, so the program's output doesn't repeat. Going back from far into a long run takes as long as the run took to
get there. A run that isn't a replay can't step back: record it first. A browser app's update, debugged from its
timeline, steps back too (below).

# A browser app's update

A browser app runs in a page, not under the debugger, but each step of its [timeline](../advanced/hosts#the-timeline) can
be debugged on its own: `nanyx run --debug --step <file> <package>` runs that step's one `update`, given the model before
it and its message, with breakpoints, stepping and stepping backwards. In VS Code, **Debug this update** in the Timeline
view starts it for the selected step ([A browser app's timeline](./vs-code-extension#a-browser-apps-timeline)).

The file is the step as the page gives it, which the view writes: the model before the step and its message, each written
through its type's description as a reload carries them ([Reloading an app](../advanced/hosts#reloading-an-app)), and
what the step's `Random`, `Clock` and `Http` were answered with. The app is built with debug probes, and its host reads
the model and the message as the app's types and calls `update` once with them; each effect is answered from what the
step recorded, in order, so the update does exactly what it did in the page. A call the step doesn't have, as one the
code makes since it was changed, stops it as a replay that diverged ([NYX0321](./errors#nyx0321-replay-that-diverged)).
A model or message that no longer reads as the app's type, or one a reload can't carry yet, such as a map, is said, and
no update runs.

It's one call, not the run from the start, so stepping back, which runs it again to the statement before, is quick.

How the runtime keeps the stack, answers the probes and stops is described in
[Debug probes](../deep-dives/debug-probes#the-debugger).
