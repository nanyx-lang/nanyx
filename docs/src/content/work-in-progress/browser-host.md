---
title: "Browser host"
description: "What the browser host, which runs an Elm-style app in a web page, still lacks, and the open questions"
order: 3
---

The browser host, `nanyx.browser.host`, is built: a program's entry is a record of `init`, `update` and `view`, drawn
with [`nanyx.html`](../stdlib/html), and `nanyx build` writes the module and the page that runs it in a web worker.
How to use it is in [The browser host](../advanced/hosts#the-browser-host), and how it works in
[Hosts](../deep-dives/hosts#how-its-built) in the Deep dives section. This page keeps what it still lacks.

# Plan

1. **`nanyx run`** serves a browser app cross-origin isolated and reloads it on a change, and
   `nanyx new --template browser` starts one ([#3683](https://github.com/nanyx-lang/nanyx/issues/3683)). Until then
   `out/` has to be served by hand, with the two headers.
2. **Effects in `update`**, once decided ([#3684](https://github.com/nanyx-lang/nanyx/issues/3684)).
3. **The [Nim demo](./nim-demo)**, the host's first real user ([#3685](https://github.com/nanyx-lang/nanyx/issues/3685)).

Keeping the model across a change to the code is [Hot reloading](./hot-reloading)'s.

# Open questions

- **How `update` does effects** ([#3684](https://github.com/nanyx-lang/nanyx/issues/3684)). As Elm, by returning
  commands that the host performs and whose results come back as messages; through contexts, as the other hosts do,
  which a worker can block on, though while it waits no other event is handled; or through contexts with tasks, so a
  request runs while the app goes on handling events. [Hosts](./hosts#a-browser-host) recorded the Elm way, for a host
  that can't block, but in a worker it can.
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
