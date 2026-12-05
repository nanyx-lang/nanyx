---
title: "Hot reloading"
description: "Picking up a change to a program while it runs, without losing its state: a served program, the browser host and a console program"
order: 9
---

Hot reloading is changing a program's code while it runs, and having the running program pick the change up without
restarting or losing its state. Every step of the [Plan](#plan) is built: a served program's reload, where `nanyx run --watch`
swaps a server's build under its listener ([Reloading a server](../advanced/hosts#reloading-a-server)), the replay that
carries on live, a browser app that keeps its model ([Reloading an app](../advanced/hosts#reloading-an-app)), and a
console program's restart with its inputs replayed. What is left of each is in the plan, and the questions still open
after it. This page is the design, agreed with the maintainer on 2026-11-30.

# Decisions

- **Code is never swapped under a running instance.** An instance's linear memory holds layouts the compiler chose
  (union tags, closures' environments, reference counts, the shadow stack), inlining copies a function's code into its
  callers, and a waiting task holds a continuation into the old code. Nothing in the source says that two builds lay
  their values out alike. Erlang can swap code because its state is immutable terms of one stable format and its calls
  go through a module's name; Nanyx has neither. So a reload starts a new instance of the new build, and what survives
  is what the host can carry across: what is in a store it owns, or a value it reads through its type's description.
- **So hot reloading is a host's.** What a reload keeps follows from the host's entry shape, from how much of the
  program's state lives outside its instance. A served program keeps everything, a browser app keeps its model, and a
  console program keeps what replaying its inputs rebuilds.
- **It is for `nanyx run` and live mode alone.** A deployed runtime already makes an instance for each request, and
  putting a new build in front of it is a deployment's business. The shape hashes and the message log below are kept
  by the development runtime and are never part of a deployed build's format.
- **A build that doesn't compile is never loaded.** The last build that compiled keeps running, and the editor shows
  the new one's errors.

# A served program

The [HTTP host](../advanced/hosts#the-http-host) is nearly there. `WasmServer.serve` compiles the program to one
module and answers each request with a fresh instance of it, and the one thing the requests share is the `KeyValue`
store, which `nanyx run` keeps in `.nanyx/keyvalue` and so outlives the server, let alone a reload
([Keeping state between requests](../advanced/hosts#keeping-state-between-requests)). With `nanyx run --watch`, or live
mode on a served program:

- **The server swaps its module, not its listener.** It compiles the new build beside the old, and once it compiles
  gives new requests to it. The listener never stops, so no connection is dropped.
- **A request finishes on the build it started on.** Each request already holds the module it was answered with; an old
  module is freed when its last request ends, rather than when the server stops, as now. For a moment requests of both
  builds run at once and share the store, which is fine for development.
- **The set-up shared between requests runs again.** When the host gains `init`
  ([Serving HTTP](./hosts#serving-http)), a reload runs it again, since it is code too.
- **What the store holds is the program's to read.** A value kept by the old build that the new one reads differently
  is a migration, the same one a deployed program meets, not a reload's. The typed layer planned over `KeyValue` reports
  one that no longer fits its type by the [shape hash](#types-that-change) a carried model uses.
- **Pinned traces check the new build.** After a reload, the runtime replays the
  [traces](../deep-dives/recording#traces) pinned in the project through the new build, and the editor shows each that
  now diverges, at the call where it diverges. The extension already replays a picked trace on every save; this does it
  for the pinned ones, on every reload.

A connection that stays open, such as a streamed body or a WebSocket, would keep the build it started on until it ends.
Neither exists yet.

# The browser host

The [browser host](./hosts#a-browser-host)'s model lives in its instance's memory, so the host has to carry it across.
The entry's shape is what makes that possible: the model is one value, and every effect comes back to `update` as a
message. The host keeps a log of the messages it gives `update`, and a reload does the first of these that works:

1. **The model's type is unchanged: the model is carried across.** The old instance writes it through its type's
   description and the new one reads it back, and `view` draws it. This is what a front-end developer expects: change
   the view, and the form half filled in is still half filled in. It is kept even when `update` changed.
2. **The model's type changed: the messages are replayed.** The new instance starts from its `init` and is given the
   logged messages, in order. What `update` asks the host to do while it replays, a fetch or a timer, is answered from
   the recording and not done again, as a [replay](../deep-dives/recording) answers a call, and `Clock` and `Random` are
   answered from it too, so the replay reaches the state the new code would have reached. Where the new code makes a
   call the recording doesn't have, the replay doesn't stop with NYX0321: it carries on live from there, with the state
   it reached.
3. **The messages can't be replayed: the app starts from `init`.** That is when the message type changed so that a
   logged message no longer reads as one.

An editor command, **Replay from start**, does the second even when the model's type is unchanged: after fixing a bug
in `update`, the model carried across is still the one the bug made.

This is built ([#3785](https://github.com/nanyx-lang/nanyx/issues/3785), [Reloading an app](../advanced/hosts#reloading-an-app),
and how in [Hosts](../deep-dives/hosts)). The log is the [timeline](./time-travel-debugging), each step's effects kept
as the worker answers a replay from them. A replay starts no `later` task, since the message a task came back as is in
the log too, so a task under way when the page reloaded is lost. The messages after the one whose `update` went live are
left out, and a timeline that dropped messages past its limit starts from `init`.

# A console program

A console program's state is in its instance's memory, part of it in the middle of a call or in a task that is waiting,
so nothing can be carried across. A reload starts the new build from its start with its inputs answered from a recording
of the old run: what it read from standard input, files, `Http` and the clock. It carries on live where the new code
makes a call the recording doesn't have, or where the recording ends. That is `nanyx run --replay --live`, which carries
on live instead of stopping with NYX0321; what it costs grows with how long the program had run.

This is built ([#3786](https://github.com/nanyx-lang/nanyx/issues/3786)): under `nanyx run --watch`, and so live mode, a
program that runs once is recorded in memory as it runs, and the next run, of the changed program, replays that recording
and records its own in turn. What the program writes is made and not checked, since the change may be to what it
writes. A line after the run says what it cost, `[watch] Replayed 12 recorded calls of the last run, then went live at
'path_open'`, with why and the stack there. `--no-replay` starts each run afresh, for a program whose run is long. A
program a recording can't hold, such as one that calls an import a recording has no entry for, runs afresh too.

A program that wants its state kept across a reload can take a shape that keeps state apart from code. A terminal UI
written as `init`, `update` and `view` over the planned `Terminal` context
([Libraries for a host](./hosts#libraries-for-a-host)) would reload as the browser host does.

# Types that change

The compiler writes a **shape hash** of each type a host carries across into a custom section of a development build:
a hash of the type's structural description. For the browser host that is the model's type and the message type, which
are the program's own, so their structure is known. The typed layer over `KeyValue` uses the same hashes and the same
rules, so one notion of a value still fitting its type serves a carried model and a stored record.

- **The same hash:** the value is carried as it is.
- **A different hash:** the value is read anyway, by these rules. A record field added with a
  [default](./record-defaults) is filled with it, and a union case added changes nothing. A field removed or renamed, a
  field whose type changed so the value no longer reads as it, and a case removed that the value holds, each fail at a
  path, such as `Model.todos[].done`, and the path is what the editor shows.

This is built for the browser host: `nanyx run`'s builds hold the hashes of the model and the message types in the
custom section `nanyx.shapes`, and the host writes and reads a value through its type's description, a field's
description giving its default ([Inspecting a type](../tour/functions#inspecting-a-type)). The typed layer over
`KeyValue` isn't.

# What the editor shows

`nanyx run` prints what each browser app's reload did, `[reload] Kept the model`, which the Live mode view shows as the
run's output; the line of its own below is still to come. The [Live mode
view](../standard-tools/vs-code-extension#live-mode) gets a line for the last reload:

```text
Serving localhost:8080 · build 7, reloaded 12:03:04
Build 8 has errors: still serving build 7
Kept the model
The model changed at Model.todos[].done: replayed 42 messages
Replayed 17 of 42 messages: Fetch /api/items differs, live from there
Restarted from init: message 3 no longer reads as a Message
```

The pinned traces that diverge after a reload are listed under the line, each linked to where it diverged.

# Plan

1. **A served program:** done ([#3783](https://github.com/nanyx-lang/nanyx/issues/3783)). `nanyx run --watch`, which
   live mode's task runs, swaps the module under the listener, a request finishes on the build it started on, a build
   that doesn't compile is never loaded, and the pinned traces are replayed after each reload, each that now diverges
   said where `nanyx run` prints ([Reloading a server](../advanced/hosts#reloading-a-server)). Left of it: the editor
   showing the divergences at their calls, and running a host's `init` again once it has one.
2. **A replay that carries on live** where it diverges, instead of stopping with NYX0321: built
   ([#3784](https://github.com/nanyx-lang/nanyx/issues/3784)), as `nanyx run --replay --live` and, for the runtime's own
   use, a `RecordingWatch` with `WentLive` ([Recording and replay](../deep-dives/recording#wrappers-and-the-trampoline)).
3. **The browser host:** done ([#3785](https://github.com/nanyx-lang/nanyx/issues/3785),
   [Reloading an app](../advanced/hosts#reloading-an-app)): shape hashes in a development build, the model carried
   across and read by the rules above, the [timeline](./time-travel-debugging)'s messages replayed from `init` where it
   can't be, their effects answered from the timeline and going on live where they diverge, **Replay from start** in the
   editor's Timeline view, and what each reload did printed where `nanyx run` runs. Left of it: the Live mode view's own
   line for it, and carrying a model that holds a library type, below.
4. **A console program:** done ([#3786](https://github.com/nanyx-lang/nanyx/issues/3786)): `nanyx run --watch` starts the
   new build with its inputs answered from the last run's recording, going on live where it diverges, and says what it
   cost; `--no-replay` turns it off. Left of it: the Live mode view's line for the replay, which shows only the run's
   output and its own marks for now.

# Open questions

- **A library's type inside a model.** A type whose structure is hidden outside its home module, such as `Map`, is read
  and written through its own encoding, not its description's structure; which is the context it provides
  ([#2721](https://github.com/nanyx-lang/nanyx/issues/2721)), and what its shape hash covers, is open. Until it is
  settled, a model holding a map, a set, a sized number or a nominal type of the app's is replayed rather than carried,
  and a message holding one starts the app from `init`.
- **How long a message log is kept.** A long session's replay takes as long as the session's messages take to run
  again. Whether to keep a snapshot of the model now and then, and replay from the newest one that still reads, is open.
