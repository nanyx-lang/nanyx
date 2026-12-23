---
title: "Time-travel debugging"
description: "A timeline of a browser app's messages and models, which the editor scrubs backwards and forwards"
order: 9
---

Time-travel debugging for browser apps is built: the browser host keeps a timeline of messages and models
([The timeline](../standard-tools/hosts#the-timeline), [#3776](https://github.com/nanyx-lang/nanyx/issues/3776)), VS Code's
Timeline view scrubs, pauses and resumes from a step
([A browser app's timeline](../standard-tools/vs-code-extension#a-browser-apps-timeline),
[#3777](https://github.com/nanyx-lang/nanyx/issues/3777)), **Debug this update** runs one step under the debugger
([A browser app's update](../standard-tools/debugger#a-browser-apps-update),
[#3778](https://github.com/nanyx-lang/nanyx/issues/3778)), and a timeline is saved and opened again
([Saving a timeline](../standard-tools/hosts#saving-a-timeline), [#3779](https://github.com/nanyx-lang/nanyx/issues/3779)).
How the editor reaches the page is on [Hosts](../deep-dives/hosts) in Deep dives. This page keeps why the relay is
built as it is, and what is still open.

# How the editor reaches the timeline

The timeline is in the page, which is in a browser the editor can't reach, so `nanyx run`'s server relays the editor's
commands to the page. The server was chosen over the alternatives because both ends already reach it, the page for its
reload number and the editor at the address live mode's task prints:

- **The page itself**, with the editor driving the browser, through its DevTools protocol, would tie the view to one
  browser started a particular way, and to a page the editor opened.
- **The runner relaying it**, the page opening a connection of its own to the editor, needs the page to know where the
  editor listens, which nothing tells it, and a second server beside `nanyx run`'s.

# What is left

- **A step whose model a reload can't carry.** **Debug this update** gives the debugger the model before the step as a
  reload carries it, so a step whose model holds a map, a set or a nominal type can't be debugged until a reload can
  carry one ([#2721](https://github.com/nanyx-lang/nanyx/issues/2721)).

# Open questions

- **How long a timeline is.** The host keeps up to a limit and drops the oldest. Whether a long session keeps every
  model, or a model now and then with the messages between, as [hot reloading](./hot-reloading)'s log asks too.
- **Other programs.** A console or HTTP program's recorded calls could be its timeline, scrubbed by running again to a
  call, as [stepping back](../standard-tools/debugger#stepping-backwards) does. WebAssembly's memory is one array of
  bytes, so a snapshot of it between calls, when no call is under way, would make that quick; whether that's worth it is
  open. A program written as a model, an `update` and a `view` over a terminal would travel as a browser app does.
- **The server model.** An app run on the server with its page as its UI ([Web apps](./web-apps#one-program-on-the-server))
  has the same shape, so its host can keep the same timeline, a model per open page.
