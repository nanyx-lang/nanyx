---
title: "Hot reloading"
description: "Picking up a change to a program while it runs, without losing its state: a served program, the browser host and a console program"
order: 9
---

Hot reloading is built for all three hosts it was planned for: a served program's build swapped under its listener
([Reloading a server](../standard-tools/hosts#reloading-a-server), [#3783](https://github.com/nanyx-lang/nanyx/issues/3783)),
a replay that goes on live where it diverges ([Going on live](../standard-tools/recording#going-on-live),
[#3784](https://github.com/nanyx-lang/nanyx/issues/3784)), a browser app that keeps its model
([Reloading an app](../standard-tools/hosts#reloading-an-app), [#3785](https://github.com/nanyx-lang/nanyx/issues/3785)), and
a console program restarted with its inputs replayed ([`nanyx run --watch`](../standard-tools/command-line#nanyx-run),
[#3786](https://github.com/nanyx-lang/nanyx/issues/3786)). This page keeps the decisions behind it, agreed with the
maintainer on 2026-11-30, and what is still open.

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
  putting a new build in front of it is a deployment's business. The shape hashes and the message log are kept by the
  development runtime and are never part of a deployed build's format.
- **A build that doesn't compile is never loaded.** The last build that compiled keeps running, and the editor shows
  the new one's errors.

# What is left

- **A served program.** The editor showing each pinned trace that diverges after a reload at the call where it
  diverges; only `nanyx run` says so for now. When the HTTP host gains `init` ([Serving HTTP](./hosts#serving-http)),
  a reload runs it again, since it is code too. A connection that stays open, such as a streamed body or a WebSocket,
  would keep the build it started on until it ends; neither exists yet.
- **The typed layer over `KeyValue`.** A value the old build stored that the new one reads differently is a migration,
  the same one a deployed program meets, not a reload's. The typed layer planned over `KeyValue` would report one that
  no longer fits its type by the same shape hashes and rules a carried model uses.
- **The Live mode view's line.** `nanyx run` prints what each reload and each replay did, which the
  [Live mode view](../standard-tools/vs-code-extension#live-mode) shows as the run's output. The view should get a line
  of its own for the last reload, with the pinned traces that diverged listed under it, each linked to where it
  diverged:

  ```text
  Serving localhost:8080 · build 7, reloaded 12:03:04
  Build 8 has errors: still serving build 7
  Kept the model
  The model changed at Model.todos[].done: replayed 42 messages
  Replayed 17 of 42 messages: Fetch /api/items differs, live from there
  Restarted from the start: message 3 no longer reads as a Message
  ```

- **A console program that keeps its state.** A program can take a shape that keeps state apart from code: a terminal
  UI written as a model, an `update` and a `view` over the planned `Terminal` context
  ([Libraries for a host](./hosts#libraries-for-a-host)) would reload as the browser host does.

# Open questions

- **A library's type inside a model.** A type whose structure is hidden outside its home module, such as `Map`, is read
  and written through its own encoding, not its description's structure; which is the context it provides
  ([#2721](https://github.com/nanyx-lang/nanyx/issues/2721)), and what its shape hash covers, is open. Until it is
  settled, a model holding a map, a set, a sized number or a nominal type of the app's is replayed rather than carried,
  and a message holding one starts the app from its `@model`.
- **How long a message log is kept.** A long session's replay takes as long as the session's messages take to run
  again. Whether to keep a snapshot of the model now and then, and replay from the newest one that still reads, is open.
