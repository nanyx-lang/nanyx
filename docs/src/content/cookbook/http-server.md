---
title: Simple HTTP Server
description: Build a basic web server
order: 3
---

Build a basic web server: a program whose entry point answers HTTP requests, run under the HTTP host, `nanyx.http.host`.

# Setup

```bash
nanyx new my_server
cd my_server
```

Then name the HTTP host in the manifest, `my_server.nyxp`, in place of the console host, with the port to serve on:

```nanyx fragment
package = (name = "my_server", version = "0.1.0", sources = ["src/**/*.nyx"])
host = (package = "nanyx.http.host", settings = (port = 3000))
```

# The code

In `src/main.nyx`:

```nanyx fragment
module main

@entry
def main: Request -> Response = { request ->
  match Request.segments(request)
    | [] -> Response.text(200, "Welcome to Nanyx!")
    | ["hello", name] -> Response.text(200, "Hello, {name}!")
    | _ -> Response.text(404, "Not Found")
}
```

The entry point is the handler itself, a `Request -> Response` function: the host owns the server, listens on the
port, and calls the handler for each request. `Request.segments` is the path of the request's URL, without its query,
split at its `/`s and each part decoded, so `/hello/Ada` is `["hello", "Ada"]` and `/` is `[]`.

# Run it

```bash
nanyx run
```

`nanyx run` serves the program until you press Ctrl+C:

```text
Serving http://localhost:3000/ (Ctrl+C to stop)
```

Open `http://localhost:3000/hello/Ada` and it answers `Hello, Ada!`.

# Keep state between requests

Each request is answered by a fresh instance of the program, so a value the handler makes is gone when it has
answered. What it must keep, it keeps in `KeyValue`, a store of strings by key that the host provides. A handler that
requires it gets it: here `POST /notes` keeps the request's body as a note, and `GET /notes` lists them.

```nanyx fragment
@entry
def main: [KeyValue] Request -> Response = { request ->
  match request.method, Request.segments(request)
    | #post, ["notes"] ->
      set("notes", notes() ++ request.body ++ "\n")
      Response.text(201, "Noted")
    | #get, ["notes"] -> Response.text(200, notes())
    | _ -> Response.text(404, "Not Found")
}

--| The notes kept so far, one a line.
def notes: [KeyValue] () -> string = { _ ->
  match get("notes")
    | #some(kept) -> kept
    | #notFound -> ""
}
```

`get(key)` gives `#some(value)` or `#notFound`, `set(key, value)` keeps a value, `delete(key)` removes one, and
`keys()` lists the keys in order. `nanyx run` keeps them in the project's `.nanyx` folder, so they are still there when
the server restarts. A test gives the handler a store of its own, kept in memory, with `keyvalue.inMemory`
([Keeping state between requests](../advanced/hosts#keeping-state-between-requests)).

The todo API in [`examples/todo.api`](https://github.com/nanyx-lang/nanyx/tree/main/examples/todo.api) is a larger
example. Its routes require a `TodoStore`, a [context](../advanced/contexts) of its own with members such as
`allTodos`, `addTodo` and `deleteTodo`, and know nothing of how the todos are kept: its `@entry` alone requires
`Tcp`, connects to Redis on `127.0.0.1:6379` with [nanyx.redis](https://github.com/nanyx-lang/redis), and runs them
under an instance that keeps each todo there as its JSON, numbered with Redis's `INCR`, with a set of the numbers of
the todos still there, so listing them reads only those, while its tests run them under
one that keeps a list in memory ([Connecting over TCP](../advanced/hosts#connecting-over-tcp)). It speaks JSON with `nanyx.json` ([Parse JSON Data](json-parsing)): it
decodes a request's body into a record type with `json.decode`, answers a body that doesn't fit with a 400 and an error
object saying why, and writes its answers with `json.encode`, with an `application/json` content type and the status
code each route calls for, 201 and a `location` for a todo it adds, 204 for one it removes, 405 for a method a path
doesn't take.

# Key concepts

- **The handler is the entry point.** The HTTP host takes a `Request -> Response`, and provides `Http` for requests
  the handler makes itself, and `KeyValue` for what it keeps, but neither `Console` nor `FileSystem`: a library that
  writes files can't be used here.
- **Each request runs on its own.** Every request is answered by a fresh instance of the program, so no memory is
  shared between requests, and one whose handler crashes is answered with a 500 while the others carry on. What
  outlasts a request is in `KeyValue`.
- **Pattern matching on routes**, with list patterns over the path's segments, and [string
  patterns](../advanced/string-patterns) that read a segment as a value, `["todos", "{id:d}"]`: readable routing without a
  framework.