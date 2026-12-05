---
title: "Browser host"
description: "What the browser host, which runs an Elm-style app in a web page, still lacks, and the open questions"
order: 3
---

The browser host, `nanyx.browser.host`, is built: a program's entry is a record of `init`, `update` and `view`, drawn
with [`nanyx.html`](../stdlib/html), `update` does effects through contexts and starts what it shouldn't wait for with
`later`, whose result comes back to it as a message, `nanyx build` writes the module and the page that runs it in a
web worker with the package's `static/` files beside it, titled and styled as the `title` and `stylesheets` settings say,
`nanyx run` serves the page and reloads it after a change, or restyles it after a change to a stylesheet, and
`nanyx new --host nanyx.browser.host` starts
one. How to use it is in [The browser host](../advanced/hosts#the-browser-host), and how it works in
[Hosts](../deep-dives/hosts#how-its-built) in the Deep dives section. Its first real app is the docs site's
[Nim demo](/demos/nim) ([Demos](../deep-dives/demos)). This page keeps what it still lacks.

# Plan

1. **A `browser` template**, when `nanyx new` has [templates](./templates): what `--host nanyx.browser.host` makes
   today, a counter, is the start of one.

Keeping the model across a change to the code is [Hot reloading](./hot-reloading)'s, and going back through an app's
messages and models is [Time-travel debugging](./time-travel-debugging)'s.

# Open questions

- **Work at the start.** `init` is a value, so an app that loads something when it starts has nothing to call `later`
  from: it needs a first message, which the host doesn't give. An `init` that may be a function under `Later`, or a
  message the host gives `update` before the first event, would do. The Nim demo starts with a human to move first for
  this reason: with a computer player first, nothing would start their move.
- **What a request can carry.** A response's body is read as text, and its headers are those `fetch` lets a page see,
  which a server of another origin limits with CORS. A body that isn't text needs `nanyx.http` to have one.
- **`Log`.** The plan had the host provide a `Log` that writes to the browser's console, but the standard library has
  no `Log` context yet. Until it has one, `dbg` is the way to the console.
- **More events.** Only clicks and input have handlers. Others, such as a form's submit (which wants its default
  prevented), a key press with its key, and focus, need `nanyx.html` attributes and the runner to listen for them; an
  event whose data isn't text needs more than `eventTextLength` and `takeEventText` to pass it.
- **Drawing large views.** Each view is written whole as JSON and patched whole into the page. A binary encoding, or a
  diff the host works out itself and sends as patches, can come once it is measured to matter. An input's text over
  64 KiB is cut short.
- **A page that isn't cross-origin isolated.** Without `SharedArrayBuffer` the worker can't block, and the page says so
  in place of the app. WebAssembly's JavaScript Promise Integration would let the host's wait suspend the module
  instead, on the page itself with no worker, where a browser supports it.
- **Typed styles.** A view styles an element with `class(...)` and stylesheets, or `style(name, value)`, whose names and
  values are strings. Typed style properties, `color(red)` or a record of them, could check them, at the cost of
  writing CSS's properties out in `nanyx.html`. Measured lengths, `2rem`, would want [units](../advanced/units-of-measure).
- **A template's stylesheet.** `nanyx new --host nanyx.browser.host` makes an unstyled counter; the template could give it
  a `static/` stylesheet as `examples/counter` has.
- **Several entry points**, for a host whose platform calls a program in more than one way, is
  [#3687](https://github.com/nanyx-lang/nanyx/issues/3687).
