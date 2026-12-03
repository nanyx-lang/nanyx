---
title: "Browser host"
description: "The plan for a host that runs an Elm-style app, an init, update and view, in a web page"
order: 3
---

A browser app is an `init`, an `update` and a `view`, as in Elm. The browser host runs it in a web page, and
`nanyx.html` gives the views it draws. Neither is built. This page has the design, what a spike showed of it, and the
plan. Why a browser app needs a host of its own is on [Hosts](./hosts#running-in-a-browser).

# What a program looks like

```nanyx fragment
module main

type Msg = #increment | #decrement

def update: int, Msg -> int = { count, msg ->
  match msg
    | #increment -> count + 1
    | #decrement -> count - 1
}

def view: int -> Html(Msg) = { count ->
  div([], [
    button([onClick(#decrement)], [text("-")])
    text("{count}")
    button([onClick(#increment)], [text("+")])
  ])
}

@entry
def main = (init = 0, update = update, view = view)
```

The entry is a record, not a function. That needs nothing new: an `@entry` is checked against the parameter of its host's
`run`, whatever its type, and the browser host's `run` takes
`(init: m, update: (m, a) -> m, view: m -> Html(a))`.

# How it runs

The program runs in a web worker, and the page owns the DOM. The host's `run` is a loop:

1. It calls `view` on the model and gives the page the tree through an import, `render`. Each event handler in the tree
   gets an index, in the order the view wrote them, and the host keeps their messages in that order.
2. It calls another import, `nextEvent`, which blocks the worker with `Atomics.wait` until the page posts an event: the
   index of the handler that fired, and the event's text if it has one, such as an input's value.
3. It calls `update` with that handler's message, and goes round again.

The model is the loop's own variable. So nothing has to be kept in the module between calls into it, and the compiler
needs no re-entrant exports and no state kept in the module between calls. The playground host already blocks a worker
this way to read a line ([`worker.js`](https://github.com/nanyx-lang/nanyx/blob/main/packages/nanyx.playground.host/runner/worker.js)).

The page's script builds the DOM from the first tree and patches it from each one after, keeping a child by its `key`
where it has one. The tree crosses as text, JSON at first; a binary encoding, or a diff the host works out itself and
sends as patches, can come once it is measured to matter.

The host provides `Clock`, `Log`, to the browser's console, and `Random`, from `crypto.getRandomValues`. It provides
no `Console`, `FileSystem` or `Env`, so a library that requires one is an error under it, as under any host. What `update`
does for anything more, such as a request or a timer, is [open](#open-questions).

A page can use `SharedArrayBuffer`, which `Atomics.wait` needs, only when it is cross-origin isolated: served with
`Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Embedder-Policy: require-corp`. `nanyx run` serves it so, and
anywhere else it is deployed has to as well.

# The spike

A throwaway host built this way ran a counter: it was built with `nanyx build --core`, served with those headers, rendered,
and three clicks went round `update` and were drawn. It needed no change to the compiler, but turned up three things:

- **The start has to be exported.** A core module runs its entry from its start section, during
  `WebAssembly.instantiate`, before the page has the instance, so `render` has no memory to read the tree from. The
  playground's build exports the start instead (`WasmOptions.ExportStart`); `nanyx build` has no way to ask for it.
- **The runner has nowhere to live.** The page's script and the worker's are a host's, but a host package couldn't ship
  them for `nanyx build` to write out. It can now: a host's manifest names its runner directory
  ([Writing a host](../advanced/hosts#writing-a-host)).
- **A view written with tags directly doesn't check.** A tag in a lambda's body doesn't get its payload's type from the
  annotation, so children whose handlers give different messages are a mismatch
  ([#3678](https://github.com/nanyx-lang/nanyx/issues/3678)). Views written with functions that return `Html(a)`, as
  `nanyx.html`'s will be, check.

# `nanyx.html`

Views are values of a library that needs no context and no host, so the same view can be drawn by the browser host or
written out as HTML text by an HTTP handler:

- `Html(a)`, a text node or an element with a tag, attributes and children, where `a` is the type of the messages its
  handlers give, and `Attribute(a)`, a property, a style or an event handler: `onClick(message)`, or
  `onInput({ text -> message })` for an event that carries text.
- Functions for the common elements, `element(tag, attributes, children)` for the rest, and `text`.
- `Html.map`, which turns a part's messages into its parent's.
- `Html.toString`, which writes a view as HTML, escaping its text and leaving out its handlers.

The browser host's prelude re-exports it.

# Plan

1. **What the host needs from the toolchain**, which can be done in either order:
   - A host's manifest asks for its program's start to be exported ([#3679](https://github.com/nanyx-lang/nanyx/issues/3679)).
   - Done: a host package ships a runner directory that `nanyx build` writes beside the module
     ([#3680](https://github.com/nanyx-lang/nanyx/issues/3680)).
   - `nanyx.html` ([#3681](https://github.com/nanyx-lang/nanyx/issues/3681)).
2. **`nanyx.browser.host`**: the loop, the runner and the three contexts, running a counter and a todo list
   ([#3682](https://github.com/nanyx-lang/nanyx/issues/3682)).
3. **`nanyx run`** serves a browser app and reloads it on a change, and `nanyx new --template browser` starts one
   ([#3683](https://github.com/nanyx-lang/nanyx/issues/3683)).
4. **Effects in `update`**, once decided ([#3684](https://github.com/nanyx-lang/nanyx/issues/3684)).
5. **The [Nim demo](./nim-demo)**, the host's first real user ([#3685](https://github.com/nanyx-lang/nanyx/issues/3685)).

Keeping the model across a change to the code is [Hot reloading](./hot-reloading)'s.

# Open questions

- **How `update` does effects** ([#3684](https://github.com/nanyx-lang/nanyx/issues/3684)). As Elm, by returning
  commands that the host performs and whose results come back as messages; through contexts, as the other hosts do,
  which a worker can block on, though while it waits no other event is handled; or through contexts with tasks, so a
  request runs while the app goes on handling events. [Hosts](./hosts#a-browser-host) recorded the Elm way, for a host
  that can't block, but in a worker it can.
- **How the page finds the module.** `nanyx build` writes the runner beside the module, but names the module after the
  package, `out/<package>.wasm`, which the host's `index.html` can't know. The page could be told the name when it is
  written, the module could be written under a name the host's manifest gives, or `nanyx run` could serve it at a
  fixed path.
- **A page that isn't cross-origin isolated.** Without `SharedArrayBuffer` the worker can't block. WebAssembly's
  JavaScript Promise Integration would let `nextEvent` suspend the module instead, on the page itself with no worker,
  where a browser supports it.
