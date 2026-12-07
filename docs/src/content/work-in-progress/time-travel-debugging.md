---
title: "Time-travel debugging"
description: "A timeline of a browser app's messages and models, which the editor scrubs backwards and forwards"
order: 9
---

This page is the design of time-travel debugging for browser apps: pausing an app, or opening a saved session, and
moving backwards and forwards through what happened, each step's page shown at once. Every step of its [plan](#plan) is
built; what is left are its [open questions](#open-questions).

# What there is

A [replay](../standard-tools/debugger#a-recorded-run) already goes backwards, a statement at a time: `nanyx run --record`
writes what the program read from outside it, `--replay` runs it again under the debugger, and **Step Back** and
**Reverse** work there ([Stepping backwards](../standard-tools/debugger#stepping-backwards)). It goes back by running
again from the start, with no snapshots ([Recording](../deep-dives/recording#stepping-backwards)), so going back costs as
long as the run took to get there, and it is for console and HTTP programs: the browser host refuses `--record`, since
its program runs in the page's worker.

# Messages, not statements

A browser app's state is one value, its model, and only `update` changes it, one message at a time. So the step to
travel by is a message, as Elm's debugger travels, and a step back needs nothing run again: the model before is a value
the host can keep. Models are immutable and share the parts they have in common, so keeping each one costs what changed.

- **The timeline.** Under `nanyx run`, the browser host keeps each message it gives `update`, in order (a `later` task's
  result is the message it comes back as), what its effects were answered with, and the model after each `update`. A
  deployed build keeps none of it. This is the message log [Hot reloading](./hot-reloading#the-browser-host) needs too.
  Built ([The timeline](../advanced/hosts#the-timeline)).
- **Scrubbing.** With the app paused, choosing step *n* draws the view of model *n*, and the page shows it: backwards
  and forwards are equally quick.
- **Resuming from a step.** The app carries on from model *n*, and the steps after it are dropped: what if I'd clicked
  something else here.
- **Inspecting a step.** Its message, and its model as a tree, with what differs from the step before marked.
- **Down to statements.** **Debug this update** runs that one `update(model n-1, message n)` under the debugger, its
  effects answered from the timeline, with stepping backwards: one call, not a run from the start. Built
  ([A browser app's update](../standard-tools/debugger#a-browser-apps-update)): the page gives the model before the
  step and its message as a reload carries them, through their types, not as `dbg` writes them, so nothing reads
  `dbg`'s text back and a float needn't print exactly.
- **Saving.** A timeline is a file, of the shape hashes of the build's types, its messages and its effects' answers.
  Opening it replays the messages from `init`, paused at the end, to scrub. Attached to a bug report, it shows what the
  reporter did. Built ([Saving a timeline](../advanced/hosts#saving-a-timeline)).

# In the editor

A **Timeline** view beside the Run view: a slider with a mark for each message, the list of messages, and the selected
step's model as a tree. **Pause**, **Resume** and **Resume from here**. While the app runs, the view follows it, newest
step last. The page itself is where a step is shown. Built
([A browser app's timeline](../standard-tools/vs-code-extension#a-browser-apps-timeline)).

**How the editor reaches the timeline.** The timeline is in the page, which is in a browser the editor can't reach, so
`nanyx run`'s server relays: the editor posts a command to `/__nanyx/timeline` and waits for the answer, and the page,
in development, asks the server for the next command, runs it through `nanyxTimeline`, and posts its answer back
([Serving a page](../deep-dives/hosts)). The server was chosen over the alternatives because both ends already reach it,
the page for its reload number and the editor at the address live mode's task prints:

- **The page itself**, with the editor driving the browser, through its DevTools protocol, would tie the view to one
  browser started a particular way, and to a page the editor opened.
- **The runner relaying it**, the page opening a connection of its own to the editor, needs the page to know where the
  editor listens, which nothing tells it, and a second server beside `nanyx run`'s.

A deployed page doesn't relay: it keeps no timeline, and nothing answers its asks.

# Plan

1. **The browser host keeps a timeline,** and the page can ask for a step's message, model and view, and pause and
   resume: done ([#3776](https://github.com/nanyx-lang/nanyx/issues/3776)), as the page's `nanyxTimeline`
   ([The timeline](../advanced/hosts#the-timeline)). It keeps up to 1000 steps, and each step's effects' answers as the
   lines `dbg` writes and, since [#3785](https://github.com/nanyx-lang/nanyx/issues/3785), in the form the worker
   answers a replay from, which a reload that makes the model again from the messages uses
   ([Reloading an app](../advanced/hosts#reloading-an-app)).
2. **The Timeline view** in VS Code: done ([#3777](https://github.com/nanyx-lang/nanyx/issues/3777)), reaching the page
   through `nanyx run`'s relay.
3. **Debug this update** under the debugger: done ([#3778](https://github.com/nanyx-lang/nanyx/issues/3778)), as
   `nanyx run --debug --step`, with the runtime giving the host `nanyx:browser` in place of a page. A step whose model
   holds what a reload can't carry yet, a map, a set or a nominal type ([#2721](https://github.com/nanyx-lang/nanyx/issues/2721)),
   can't be debugged until it can.
4. **Saving a timeline and opening it again**: done ([#3779](https://github.com/nanyx-lang/nanyx/issues/3779)). The page
   and the Timeline view save it, its messages written through their types' descriptions with the build's shape hashes,
   and `nanyx run --replay <file>` opens it, refusing another build's types (NYX0320) unless `--live`.

Steps 2 to 4 each need step 1 and not each other.

# Open questions

- **How long a timeline is.** Step 1 keeps up to a limit and drops the oldest. Whether a long session keeps every model,
  or a model now and then with the messages between, as hot reloading's log asks too.
- **Other programs.** A console or HTTP program's recorded calls could be its timeline, scrubbed by running again to a
  call, as stepping back does. WebAssembly's memory is one array of bytes, so a snapshot of it between calls, when no
  call is under way, would make that quick; whether that's worth it is open. A program written as `init`, `update` and
  `view` over a terminal would travel as a browser app does.
- **The server model.** An app run on the server with its page as its UI ([Web apps](./web-apps#one-program-on-the-server))
  has the same shape, so its host can keep the same timeline, a model per open page.
