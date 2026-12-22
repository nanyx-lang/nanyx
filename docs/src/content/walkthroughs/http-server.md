---
title: Simple HTTP Server
description: Build a basic web server
order: 3
---

Build a basic web server: a program whose entry point answers HTTP requests, run under the HTTP host, `nanyx.http.host`.

# Setup

```bash
nanyx new my_server --host nanyx.http.host
cd my_server
```

`--host` makes the package on the HTTP host in place of the console host. Its manifest, `my_server.nyxp`, names the
host and the port to serve on:

```nanyx fragment
host = (package = "nanyx.http.host", settings = (port = 3000))
```

# The code

`nanyx new` wrote `src/main.nyx`:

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
      set("notes", notes() ++ (Request.bodyText(request) ?? "") ++ "\n")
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
([Keeping state between requests](../standard-tools/hosts#keeping-state-between-requests)). What is only worth keeping for
a while, such as a token another server gave, goes in `MemoryCache` instead
([Caching between requests](../standard-tools/hosts#caching-between-requests)).

# Keep state in Redis

`KeyValue` belongs to one server. To share what the program keeps between servers, or with other programs, keep it in
a database such as [Redis](https://redis.io), with the [nanyx.redis](https://github.com/nanyx-lang/redis) package. Add
it to the package:

```bash
nanyx install nanyx.redis
```

which adds it to the manifest's `dependencies` and locks its version in `nanyx.lock`:

```nanyx fragment
dependencies = [(package = "nanyx.redis", from = #version("0.5.0"))]
```

Start a Redis server. With [Docker](https://www.docker.com):

```bash
docker run --rm -d -p 6379:6379 redis
```

`-p 6379:6379` publishes the container's port 6379 on your machine's. Without it, Redis listens only inside the
container, and the program's connections to `127.0.0.1:6379` are refused.

Then, in `src/main.nyx`, the handler answers each request under `redis.connect`, which lends it a connection to Redis
and keeps the connection for a later request. Code that uses Redis requires the `Redis` context, which `redis.connect`
provides. `/` counts its visits with `incr`, `/hello/<name>` keeps the name it greets with `set`, and `/last` reads it back with
`get`:

```nanyx fragment
module main

import (
  nanyx.redis/fake as fake
  nanyx.redis/redis as redis & (Redis)
)

@entry
def main: [Async, Tcp] Request -> Response = { request ->
  match redis.connect("127.0.0.1", 6379) { respond(request) }
    | #some(response) -> response
    | e -> Response.text(503, "Redis isn't answering on 127.0.0.1:6379: {e}")
}

--| Answers `request`, keeping in Redis how many visits `/` has had and the last name greeted.
def respond: [Async, Redis] Request -> Response = { request ->
  match Request.segments(request)
    | [] ->
      match redis.incr("visits")
        | #some(n) -> Response.text(200, "Welcome to Nanyx! You are visitor {n}.")
        | e -> Response.text(500, "{e}")
    | ["hello", name] ->
      match redis.set("last", name)
        | ok -> Response.text(200, "Hello, {name}!")
        | e -> Response.text(500, "{e}")
    | ["last"] ->
      match redis.get("last")
        | #some(name) -> Response.text(200, "The last greeted was {name}.")
        | #notFound -> Response.text(200, "No one has been greeted yet.")
        | e -> Response.text(500, "{e}")
    | _ -> Response.text(404, "Not Found")
}

--| What `main` answers for a GET of `path`.
def get: [Async, Tcp] string -> string = { path ->
  Response.bodyText(main(Request.of(#get, "http://localhost{path}"))) ?? ""
}

@test
def `counts visits and remembers the last name greeted` = {
  fake.serve {
    assert(get("/last") == "No one has been greeted yet.")
    assert(get("/") == "Welcome to Nanyx! You are visitor 1.")
    assert(get("/") == "Welcome to Nanyx! You are visitor 2.")
    assert(get("/hello/Ada") == "Hello, Ada!")
    assert(get("/last") == "The last greeted was Ada.")
  }
}
```

`main` now requires `Tcp`, which the HTTP host provides under `nanyx run`, for the connection to Redis
([Connecting over TCP](../standard-tools/hosts#connecting-over-tcp)). Each of the client's functions gives its answer, or why
there is none, such as `#connectionFailed` when Redis isn't running, and never crashes the program: `get` gives
`#some(value)` or `#notFound`, `set` gives `ok`, and `incr` gives `#some` and the new count. With `nanyx run`, every
visit to `http://localhost:3000/` counts one more, and the count is still there after the server restarts, for as long
as Redis runs.

`nanyx test` runs the test with no Redis at all. `fake.serve(body)`, from `nanyx.redis/fake`, runs `body` under a `Tcp`
whose every connection is answered by a Redis kept in memory, starting empty, so the handler is tested as it is. The
same works in a script:

```nanyx
::install nanyx.redis 0.5.0

import (
  nanyx.redis/fake as fake
  nanyx.redis/redis as redis
)

--| Counts one more visit in the Redis on `127.0.0.1:6379`, and gives what it answered.
def visit: [Async, Tcp] () -> string = { _ ->
  match redis.connect("127.0.0.1", 6379) { redis.incr("visits") }
    | #some(visits) -> "{visits}"
    | e -> "{e}"
}

fake.serve {
  println(visit())
  println(visit())
}

-- #some(1)
-- #some(2)
```

The todo API in [`examples/todo.api`](https://github.com/nanyx-lang/nanyx/tree/main/examples/todo.api) is a larger
example. Its routes require a `TodoStore`, a [context](../language-guide/contexts) of its own with members such as
`allTodos`, `addTodo` and `deleteTodo`, and know nothing of how the todos are kept: its `@entry` alone requires
`Tcp`, borrows a connection to Redis on `127.0.0.1:6379` with nanyx.redis, and runs them
under an instance that keeps each todo there as its JSON, numbered with Redis's `INCR`, with a set of the numbers of
the todos still there, so listing them reads only those, while its tests run them under
one that keeps a list in memory. It speaks JSON with `nanyx.json` ([Parse JSON Data](json-parsing)): it
decodes a request's body into a record type with `json.decode`, answers a body that doesn't fit with a 400 and an error
object saying why, and writes its answers with `json.encode`, with an `application/json` content type and the status
code each route calls for, 201 and a `location` for a todo it adds, 204 for one it removes, 405 for a method a path
doesn't take.

# Key concepts

- **The handler is the entry point.** The HTTP host takes a `Request -> Response`, and provides `Http` for requests
  the handler makes itself, `KeyValue` for what it keeps, `MemoryCache` for what it keeps for a while, and `Tcp` for a
  database such as Redis, but neither `Console` nor `FileSystem`: a library that writes files can't be used here.
- **Each request runs on its own.** Every request is answered by a fresh instance of the program, so no memory is
  shared between requests, and one whose handler crashes is answered with a 500 while the others carry on. What
  outlasts a request is in `KeyValue`, or in a database such as Redis.
- **Pattern matching on routes**, with list patterns over the path's segments, and [string
  patterns](../language-guide/string-patterns) that read a segment as a value, `["todos", "{id:d}"]`: readable routing without a
  framework.