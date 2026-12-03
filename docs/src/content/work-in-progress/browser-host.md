---
title: "Browser host"
description: "What the browser host, which runs an Elm-style app in a web page, still lacks, and the open questions"
order: 3
---

The browser host, `nanyx.browser.host`, is built: a program's entry is a record of `init`, `update` and `view`, drawn
with [`nanyx.html`](../stdlib/html), `nanyx build` writes the module and the page that runs it in a web worker, `nanyx
run` serves the page and reloads it after a change, and `nanyx new --host nanyx.browser.host` starts one.
How to use it is in [The browser host](../advanced/hosts#the-browser-host), and how it works in
[Hosts](../deep-dives/hosts#how-its-built) in the Deep dives section. This page keeps what it still lacks.

# Effects in `update`

Decided ([#3684](https://github.com/nanyx-lang/nanyx/issues/3684)): **`update` does effects through contexts, and
starts tasks for what it shouldn't wait for.** It is not Elm's way, where `update` returns commands for the host to
perform: contexts are how Nanyx does effects under every host, so a library written on `Http` for a server works in a
browser app unchanged, and `update`'s type still says what it may do, as `[Http, Clock] (Model, Msg) -> Model`. A test
runs it under fake contexts, as any Nanyx code is tested.

Calling `http.get` straight from `update` would hold up the app until it answered, so the host provides `Async`, and
`update` starts a task for a request or a timer. What the task gives back is a message, which comes to `update` as a
handler's does, in the order the tasks finish:

```nanyx fragment
| #load ->
  later({ #loaded(http.get(url)) })
  model with (loading = true)
```

`later` is a stand-in name for the host's function that starts such a task. The [Nim demo](./nim-demo)'s computer
player is `later({ sleep(500ms); #computerMoves })`.

What building it takes ([#3698](https://github.com/nanyx-lang/nanyx/issues/3698)):

- **The page does the I/O.** While the worker waits in `Atomics.wait` its own event loop doesn't run, so a `fetch` or a
  timer started in the worker would never finish. The worker asks the page to start a request, and the page writes the
  answer into the shared buffer and wakes the worker, as it does for an event.
- **One wait for everything.** The host's loop is a task like the ones `update` starts. When every task waits, the
  scheduler calls the host's wait (see `host.async`'s `waitOnHost`), which blocks until the page wakes the worker for an
  event or an answer, or until the shortest sleep is due.
- **A task's message comes back to the loop.** Tasks share only values, so the loop can't read a list the tasks add to.
  How the loop learns that a task `later` started has finished, and takes its message, is the part to design: a host
  intrinsic that waits for the first of several tasks, or the message kept by the host and handed back through its
  imports.
- **What the host provides** grows to `Async`, `Http` on the page's `fetch`, and a `Clock` whose `sleep` waits on the
  page's timers, with `later` beside them.

# Plan

1. **Effects in `update`**, as above ([#3698](https://github.com/nanyx-lang/nanyx/issues/3698)).
2. **The [Nim demo](./nim-demo)**, the host's first real user ([#3685](https://github.com/nanyx-lang/nanyx/issues/3685)).
3. **A `browser` template**, when `nanyx new` has [templates](./templates): what `--host nanyx.browser.host` makes
   today, a counter, is the start of one.

Keeping the model across a change to the code is [Hot reloading](./hot-reloading)'s.

# Open questions

- **`later`'s name and shape**, and how a task's message reaches the loop: settled in
  [#3698](https://github.com/nanyx-lang/nanyx/issues/3698).
- **`Log`.** The plan had the host provide a `Log` that writes to the browser's console, but the standard library has
  no `Log` context yet. Until it has one, `dbg` is the way to the console.
- **More events.** Only clicks and input have handlers. Others, such as a form's submit (which wants its default
  prevented), a key press with its key, and focus, need `nanyx.html` attributes and the runner to listen for them; an
  event whose data isn't text needs more than `eventTextLength` and `takeEventText` to pass it.
- **Drawing large views.** Each view is written whole as JSON and patched whole into the page. A binary encoding, or a
  diff the host works out itself and sends as patches, can come once it is measured to matter. An input's text over
  64 KiB is cut short.
- **A page that isn't cross-origin isolated.** Without `SharedArrayBuffer` the worker can't block, and the page says so
  in place of the app. WebAssembly's JavaScript Promise Integration would let `nextEvent` suspend the module instead, on
  the page itself with no worker, where a browser supports it.
- **Several entry points**, for a host whose platform calls a program in more than one way, is
  [#3687](https://github.com/nanyx-lang/nanyx/issues/3687).
