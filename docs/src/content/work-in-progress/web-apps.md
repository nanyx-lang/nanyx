---
title: "Proposal: Web apps"
description: "A server and a browser client that share their types and stay in step, or one app on the server whose page is only its UI"
order: 3
---

This page proposes how a web app with a server and a browser client is built in Nanyx: as two programs that share a
library, their types and the API between them, built and served together; or as one program that runs on the server,
whose page is only its UI. Both lean on what Nanyx has: packages, the [HTTP host](../standard-tools/hosts#the-http-host) and
the [browser host](./browser-host), and contexts.

# Two programs that share a library

Each step is useful without the ones after it.

## Step 1: one workspace

Built: a workspace of three packages, `shared`, `server` under the HTTP host and `client` under the browser host, both
depending on `shared` by its path, served from one origin with one dev loop, the HTTP host's `client` setting
([Serving a browser client](../standard-tools/hosts#serving-a-browser-client)). [`examples/todo.app`](https://github.com/nanyx-lang/nanyx/tree/main/examples/todo.app)
is one. What is left of it:

- **Deploying it.** Only `nanyx run` serves the client. The component `nanyx build` writes for `wasmtime serve` is the
  server's handler alone, so a deployed server needs something else to serve `out/client`, and a server that keeps its
  state in `KeyValue` can't be built as a component yet. Open: whether the component serves the client's files itself,
  from files it carries, or a deployment serves them beside it.

## Step 2: the API is a context

The API between the two is a context in `shared`:

```
context TodoApi = (
  list: () -> list(Todo),
  add: string -> Todo,
  finish: TodoId -> ()
)
```

The server provides an instance whose functions do the work. The client's `update` requires `[TodoApi]`, and is given
an instance that calls the server: each member is a route, its arguments the request's JSON body and its result the
response's, written and read by `nanyx.json`'s `json.encode` and `json.decode`, which work on any type already. A test
gives an instance in memory, as `examples/todo.api`'s tests keep its todos. A change to the API is a type error on
whichever side hasn't caught up, and neither writes the wire protocol.

Open: how the client's instance and the server's routes are made from the context's type (a derived instance, a host's
work, or a library function over type values), how the server names the context it serves (one of
[#3687](https://github.com/nanyx-lang/nanyx/issues/3687)'s several entry points), what a member gives when the call
fails on the way, and which types may cross ([#3770](https://github.com/nanyx-lang/nanyx/issues/3770)).

## Step 3: a stale page finds out

Shared types make the two agree when they are built, not once one is deployed: a page left open calls a newer server.
The build stamps both with a hash of the API context's type; the client sends it with each call, and a server whose
hash differs answers that the page is stale, which the browser host reloads. Open: a hash of the whole context or of
each member, and what happens to a call in flight ([#3771](https://github.com/nanyx-lang/nanyx/issues/3771), after step 2).

## Step 4: the server pushes

A member that gives a stream, `changes: () -> Stream(TodoEvent)`, which the client's `update` gets as messages, as it
gets a `later` task's result, over server-sent events or a WebSocket: a live or shared view with no polling. Open: what
a `Stream` is, how `update` starts and ends a subscription, reconnecting and back-pressure
([#3772](https://github.com/nanyx-lang/nanyx/issues/3772)).

# One program on the server

The other model, as Blazor Server and Phoenix LiveView run it: one application, on the server, and the page is only
its UI. Every event goes to the server, the server's `update` runs, and the page gets the new view.

The browser host is most of the way there already. It runs the app apart from the page, in a worker, sends each view to
the page as JSON and gets events back. A host that runs the same `@model`, `@update` and `@view` on the server, one model
for each open page, and carries the views and the events over a WebSocket in place of a worker's messages, needs no
change to the app. Its `update` is given the server's contexts, a database's among them, so it has no API to declare:
steps 2 to 4 are what this model doesn't need.

What it costs, and what is open ([#3773](https://github.com/nanyx-lang/nanyx/issues/3773)):

- **Latency.** Each event is a round trip, so typing waits on the network. Some events, an input's text, may want to
  stay on the page until a submit.
- **Memory.** A model for each open page lives on the server while the page is open, and for some time after it
  disconnects.
- **Reconnecting.** A model is a value, so the host can keep it across a dropped connection, or write it down and read
  it back after a restart, which Blazor Server can't do with its circuits.
- **Views over the wire.** A view is sent whole today; over a network a diff matters sooner (the browser host's
  [Drawing large views](./browser-host#open-questions)).
- **One app, two hosts.** Whether one app builds for either host, the browser host or this one, with only the contexts
  its `update` requires deciding which.

# Later, perhaps: one program for both

Ur/Web, Links and Eliom compile one program to both sides, and a call from client code to server code becomes a remote
call. Nanyx could split a program by its contexts: a function that requires `Db` or `FileSystem` can only run on the
server. It is neat, since the type checker knows each function's contexts already, but it hides a network call in what
reads as an ordinary one, and makes what a server exposes hard to see. Not proposed until step 2, or the server model,
has been used.

# Which first

Step 1, then the server model and step 2 side by side: the server model is the shorter way to a working app, since it
reuses the browser host's protocol and needs no API, and step 2 is what an app that must work offline or at scale needs.
[`examples/todo.app`](https://github.com/nanyx-lang/nanyx/tree/main/examples/todo.app) is the first app for both.
