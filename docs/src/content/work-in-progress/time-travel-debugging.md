---
title: "Proposal: Time-travel debugging"
description: "A timeline of a browser app's messages and models, which the editor scrubs backwards and forwards"
order: 9
---

This page proposes time-travel debugging for browser apps: pausing an app, or opening a saved session, and moving
backwards and forwards through what happened, each step's page shown at once.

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
  effects answered from the timeline, with stepping backwards: one call, not a run from the start.
- **Saving.** A timeline is a file, of the program's hash, its messages and its effects' answers. Opening it replays the
  messages from `init`, paused at the end, to scrub. Attached to a bug report, it shows what the reporter did.

# In the editor

A **Timeline** view beside the Run view: a slider with a mark for each message, the list of messages, and the selected
step's model as a tree. **Pause**, **Resume** and **Resume from here**. While the app runs, the view follows it, newest
step last. The page itself is where a step is shown.

# Plan

1. **The browser host keeps a timeline,** and the page can ask for a step's message, model and view, and pause and
   resume: done ([#3776](https://github.com/nanyx-lang/nanyx/issues/3776)), as the page's `nanyxTimeline`
   ([The timeline](../advanced/hosts#the-timeline)). It keeps up to 1000 steps, and each step's effects' answers as the
   lines `dbg` writes, not yet in a form a replay reads back.
2. **The Timeline view** in VS Code ([#3777](https://github.com/nanyx-lang/nanyx/issues/3777)).
3. **Debug this update** under the debugger ([#3778](https://github.com/nanyx-lang/nanyx/issues/3778)).
4. **Saving a timeline and opening it again** ([#3779](https://github.com/nanyx-lang/nanyx/issues/3779)).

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
