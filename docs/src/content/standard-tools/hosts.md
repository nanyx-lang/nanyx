---
title: "Hosts"
description: "What runs a program's entry point, which contexts it provides, and how to write one with foreign functions"
order: 8
---

A **host** is what runs a Nanyx program. It takes the program's entry point, loads the contexts the program may use, such as `Console`, and runs it. Every application names its host, and the compiler checks that the entry point fits it.

A host is an ordinary Nanyx package. The compiler ships one, the console host `nanyx.cli.host`, for command-line programs, and anyone can write another. Only a host can reach the world outside the program, through the foreign functions its embedder provides, so a library can do nothing the host's contexts don't allow.

# Choosing a host

A package names its host in its manifest's `host` field. A host the compiler ships needs no version, which makes it the compiler's own:

```nanyx fragment
package = (name = "acme.tool", version = "0.1.0", sources = ["src/**/*.nyx"])
host = (package = "nanyx.cli.host")
```

Any other host is found by its directory, relative to the manifest, as a dependency is, and has no version: `host = (package = "acme.server", from = #path("../server"))`. `nanyx new` writes the console host into a new package's manifest, the HTTP host with `--host nanyx.http.host`, or the browser host with `--host nanyx.browser.host` ([`nanyx new`](./command-line#nanyx-new)).

A package whose manifest names no host is a **library**. It can't be run, and an `@entry` in it is an error (`NYX0031`). See [Packages and projects](../tour/packages#entrypoints).

[`nanyx run`, `nanyx build` and `nanyx check`](./command-line#running-and-checking-code) take `--host` to run a package under another host for one command: a host the compiler ships, `--host nanyx.cli.host`, or the directory of one, `--host ../server`.

A single `.nyx` file runs under the console host unless a `::host` directive at its top names another, in the same words a manifest would use (see [Directives](../getting-started/files-and-projects#directives)):

```nanyx fragment
::host acme.server ../server
```

## The entry point fits the host

The entry point is passed to the host's `run` function, so it must have the type `run` takes. Under the console host that is a function with no parameters, which may require `Async`, `Clock`, `Console`, `Env`, `FileSystem`, `Http`, `Random` and `Tcp`. An entry point that writes no type has the contexts the host provides, as a def whose type is written has those it declares, so a call in it that needs another is an error at the call (`NYX0237`). An entry point of another shape is an error at its `@entry` that names the host and both types:

```text
main.nyx:3:1: error NYX0237: Host can't run the entry point 'main'
  It doesn't fit the host 'nanyx.cli.host/cli.host'
  expected: [Async, Clock, Console, Env, FileSystem, Http, MemoryCache, Random, Tcp] () -> a
  found:    int -> int
```

A script's statements are its entry point, and run under its host in the same way.

# The console host

The console host, `nanyx.cli.host`, runs command-line programs. It provides eight contexts:

- [`Console`](../stdlib/console) reads standard input and writes standard output and standard error.
- [`Env`](../stdlib/env) gives the program's command-line arguments (`args`) and environment variables (`variable`), and ends it with an exit code (`exit`).
- [`FileSystem`](../stdlib/filesystem) reads and writes files, through the functions of the shipped package `nanyx.fs` ([`file`](../stdlib/file), [`dir`](../stdlib/dir) and [`path`](../stdlib/path)). `nanyx run` lets a program reach the current directory and, with [`--allow-dir`](./command-line#nanyx-run), given once for each, any others; a path outside them is `#permissionDenied`.
- [`Http`](../stdlib/client) makes HTTP requests, through the functions of the shipped package `nanyx.http` ([`client`](../stdlib/client)). Each call waits for its response.
- [`Async`](../stdlib/async) lets a function wait. The calls of `nanyx.fs` and `nanyx.http` wait, so they require it, and so does every function that calls them.
- [`Random`](../stdlib/random) gives random numbers, drawn from the operating system's random source, through the functions of `nanyx/random`. `random.seeded` gives the same numbers on every run instead.
- [`Clock`](../stdlib/clock) gives the time of day, `now()`, an `Instant`, and `ticks()`, a `Time(int)` that never goes backwards, for timing.
- [`MemoryCache`](../stdlib/memorycache) keeps values for a time, for as long as the program runs, through the functions of `nanyx/memorycache`.
- [`Tcp`](../stdlib/tcp) opens connections over TCP, which read and write bytes, through the functions of `nanyx/tcp`: see [Connecting over TCP](#connecting-over-tcp).

The host has a _prelude_: a module whose exports every module of the program sees without importing them. The console host's brings in `Async`, `Clock`, `Console`, `Env`, `FileSystem`, `Http`, `MemoryCache`, `Random`, `Tcp`, `print`, `println`, `eprint` and `eprintln`, so a program uses them with no import:

```nanyx
match args()
  | [name, ..._] -> println("Hello, {name}!")
  | [] -> println("Hello, whoever you are!")
```

`nanyx run greet.nyx Ada` prints `Hello, Ada!`; with no arguments, it prints `Hello, whoever you are!`. Arguments for the program go after the file or package.

A name the module defines or imports itself replaces the host prelude's, as it does the standard prelude's: after an import of a module that exports a `Clock` of its own, `Clock` in a `use` or a signature is that one. The host's is still the host's in its own code and the standard library's, and a program that has both runs: where a type or an error names the host's, it is qualified by its module, `nanyx/clock.Clock`.

`Console` and `Env` are declared in a separate package, `nanyx.cli`, which the compiler ships too. A library has no host, so it sees no host's prelude: it lists `nanyx.cli` in its dependencies, with no version, so the compiler's own, and imports what it uses:

```nanyx fragment
package = (name = "acme.report", version = "0.1.0")
dependencies = [(package = "nanyx.cli")]
```

```nanyx fragment
export module greetings

import nanyx.cli/console as (Console, println)

export def greet: [Console] string -> () = { name ->
  println("Hello, {name}!")
}
```

An application that depends on the library calls `greet` from its entry point, which the console host gives a `Console`.

## Built as a component

`nanyx build` writes a program under the console host as a [WebAssembly component](../deep-dives/components), which
`wasmtime run` (46 or later), or any runtime that implements WASI 0.3, runs as it is: `wasmtime run out/greet.wasm Ada`.
`nanyx run` runs the program as it always has, and `nanyx build --core` writes a core module, as before.

A component is built from the host's _component root_, `cli.host.wasi`, which provides everything the console host
does, on WASI 0.3. Its world is `nanyx:console/command`, which is `wasi:cli/command@0.3.0` with
`wasi:http/client@0.3.0`, and a component imports only what the program uses:

- A program that makes no HTTP requests is a `wasi:cli/command` component, which any WASI 0.3 runtime runs.
- One that does imports `wasi:http/client` too: `wasmtime run -S http out/greet.wasm` provides it.
- A component reaches only the directories the runtime that runs it opens for it: `wasmtime run --dir . out/greet.wasm`
  opens the current directory, where a relative path is found.
- The component root's `MemoryCache` keeps nothing: `memorycache.get` always gives `#notFound`, as a cache may.
- The component root doesn't provide `Tcp` yet, so a program that requires it is an error at its entry point in a
  component build ([`NYX0237`](./errors#nyx0237)), and runs under `nanyx run` only
  ([#3479](https://github.com/nanyx-lang/nanyx/issues/3479)).

# The HTTP host

The HTTP host, `nanyx.http.host`, serves a program whose entry point is a request handler, a `Request -> Response`
function. It provides `Http`, for requests the handler makes itself, with `Async`, so that the handler can wait on
them, `Random`, `Clock`, `KeyValue`, a store that keeps state from one request to the next, `MemoryCache`,
which keeps values between requests for a while, and `Tcp`, and neither `Console` nor `FileSystem`. While one handler waits, the host answers other requests. Each request is answered by a fresh
instance of the program, so no memory is shared between requests, and a handler that stops the program ends only its
own request, which is answered with a 500.

```nanyx fragment
@entry
def main: Request -> Response = { request ->
  match Request.path(request)
    | "/" -> Response.text(200, "Welcome!")
    | _ -> Response.text(404, "Not Found")
}
```

A package names it as its host with the port to serve on, `host = (package = "nanyx.http.host",
settings = (port = 8080))`, and `nanyx run` serves it there, on 3000 when no port is given. A host declares the
settings it takes, each with its default, so a setting it doesn't take is an error at the setting. See the
[HTTP server walkthrough](../walkthroughs/http-server).

`nanyx run` keeps a trace of each request it answers, in full, with what the handler read, in the project's
`.nanyx/traces`, to be shown and replayed in the editor, and says so when it starts: a request may hold secrets, such as
a token in a header. They are kept under the entry, so its newest 20 requests are kept, and one you pin. `nanyx run
--no-traces` keeps none ([`nanyx traces`](./command-line#nanyx-traces)). A component `nanyx build`
writes keeps none.

## Keeping state between requests

What a handler must keep beyond its request, it keeps in [`KeyValue`](../stdlib/keyvalue), a store of `string` values
by `string` keys: `get(key)` gives `#some(value)` or `#notFound`, `set(key, value)` keeps a value, `delete(key)` removes
one, and `keys()` lists the keys, in order. A handler that requires `[KeyValue]` is given it by the host, as it is given
`Clock`:

```nanyx fragment
@entry
def main: [KeyValue] Request -> Response = { _ ->
  def visits =
    match get("visits")
      | #some(text) ->
        match int.fromString(text)
          | #some(n) -> n
          | #invalidInt -> 0
      | #notFound -> 0

  set("visits", "{visits + 1}")
  Response.text(200, "Visit number {visits + 1}")
}
```

`nanyx run` keeps the store in a file in the project's `.nanyx/keyvalue`, beside its traces, with a `.gitignore` that
keeps it out of git: what one request sets, a later one gets, and so does a restarted server. Each request still has an
instance of its own, and reads the store through a call of the host's, so a request's trace holds what it read there,
as it holds the time it read. A program whose data outgrows it keeps it in a database over [`Tcp`](#connecting-over-tcp)
instead.

A test gives the code it tests a store kept in memory, with no host and no file, with `keyvalue.inMemory`, which takes
the entries the store starts with; a `use` of `KeyValue(get = ..., set = ..., delete = ..., keys = ...)` makes any
other:

```nanyx
import nanyx/keyvalue as keyvalue & (KeyValue)

def remember: [KeyValue] string -> int = { name ->
  set("name/{name}", name)
  list.length(keys())
}

@entry
def main = {
  keyvalue.inMemory(
    [("name/Ada", "Ada")]
    { _ ->
      println(remember("Grace"))
      println(get("name/Ada"))
    }
  )
}
```

```text
2
#some(Ada)
```

## Caching between requests

What a handler can always have again, but would rather not ask for each time, it keeps in
[`MemoryCache`](../stdlib/memorycache), such as a token another server gives for an hour, or what a slow query gave:

```nanyx fragment
import nanyx/memorycache as memorycache

def token: [Async, Http, MemoryCache] () -> #some(string) | HttpError = { _ ->
  match memorycache.get("bank/token")
    | #some(token) -> #some(token)
    | #notFound ->
      match signIn()
        | #some(token) ->
          memorycache.set("bank/token", token, 55min)
          #some(token)
        | e -> e
}
```

- **It is kept in the memory of the `nanyx` that serves the program**, and shared by every request. Unlike `KeyValue`'s
  store, nothing in it is written to a file, and it is gone when the server stops. A request's trace does hold what the
  request read from the cache and kept there, as it holds everything else it read.
- **It may forget.** A value is forgotten when its time has passed, and sooner when the cache is full: it holds 64 MiB of
  keys and values, and makes room by forgetting those that expire soonest. A reload under `--watch` starts with an empty
  one. What must be kept is `KeyValue`'s.
- **Every part of the program shares it**, so a key begins with what it is for. It must hold everything the value depends
  on: a token kept for one user, under a key that doesn't say who, is given to them all.

A test gives the code it tests a cache of its own with `memorycache.fresh`, under a `Clock` that says when values expire.

## Serving a browser client

A server can serve a [browser app](#the-browser-host)'s page beside its routes, from the same origin, so that the app
calls the server with relative URLs and no CORS. The host's `client` setting names the app's package by its directory,
relative to the manifest:

```text
host = (package = "nanyx.http.host", settings = (client = "../client"))
```

`nanyx build` of the server builds the client too, as `nanyx build` of it would, and writes its module and its page
into the server's `out/client`. `nanyx run` serves those at `/`, each with the headers that make the page cross-origin
isolated, as the browser host's own `nanyx run` serves it, wherever the server's handler answers a 404 and the path
names one of them; any other path is the handler's answer. A client that isn't a package under the browser host is an
error.

`nanyx run` builds the client again each time one of its source files, or one of a local dependency of its that the
server doesn't depend on, changes, and the page reloads. With `nanyx run --watch`, a change to the server, or to a
library both depend on, restarts the server, which builds the client again, and the page reloads once the server is up.
So a workspace of three packages, `shared`, a library of the types both sides use, `server` and `client`, each of the
last two depending on `shared` with `from = #path("../shared")`, has one origin and one dev loop:
[`examples/todo.app`](https://github.com/nanyx-lang/nanyx/tree/main/examples/todo.app) is one.
[`examples/tumbler`](https://github.com/nanyx-lang/nanyx/tree/main/examples/tumbler), a word-guessing game, is another,
split so for what the client mustn't have: the server keeps the words, and each game in its `KeyValue`, and scores
each pick with the scoring both sides share, so the page is sent the marks and never the word until the lock jams. It
keeps every game for good, where a real deployment would let old ones expire. Its client has no tick: it
asks the server with `later` in `update`, and shows a pick as being checked until the answer comes back as a message.
The requests the client makes are the server's requests, so `nanyx run` keeps a trace of each, with what the route
read from the store, to show and replay in the editor as any request's.
A `.nyxproj` beside the three packages makes such a workspace a [project](../tour/packages#projects), as both examples
are, whose `run` names `server`: `nanyx run --watch` in its directory serves both, and `nanyx test` there tests the
three.

## Reloading a server

Under [`nanyx run --watch`](./command-line#nanyx-run), a change to a server's code doesn't restart it:
the new build is compiled beside the one being served and, once it compiles, new requests go to it, while the listener
goes on listening, so the port never closes and no connection is dropped. A request finishes on the build it started on,
and a build is freed when the last request it answers ends, so for a moment requests of both builds run at once, and
share the `KeyValue` store, which a reload never touches. The new build opens [connections](#keeping-a-connection-between-requests) of its own. A build that doesn't compile is never loaded: its errors are
said where `nanyx run` runs, and the last build that compiled goes on serving. The watch's line for each change says
which happened: `[watch] Run 2 reloaded the server in 0.41 s: new requests go to the new build`.

After a reload, the requests of the [traces](./command-line#nanyx-traces) pinned in the project are
replayed through the new build, and each that now diverges, making a call its trace doesn't have, is said, with the
stack where it diverged: `The pinned trace of GET /todos now diverges: ...`. A server with a client builds the client
again too, and its page reloads.

## Served as a component

`nanyx build` writes a program under the HTTP host as a [WebAssembly component](../deep-dives/components) of the world
`wasi:http/service@0.3.0`, which `wasmtime serve` (Wasmtime 51 or later), or any runtime that implements the world, serves as it
is: `wasmtime serve -S cli out/app.wasm` serves it on port 8080, with `-S cli` for the stdout and stderr the program
writes `dbg` and its crashes to. `nanyx run` serves the program as it always has, and `nanyx build --core` writes a core
module, as before.

A component is built from the host's component root, `http.host.wasi`, which provides `Http`, `Async`, `Random` and
`Clock` on WASI 0.3, as the core root does, and a `MemoryCache` that keeps nothing. Neither root provides `Env`: the world has no environment to read. The
component root doesn't provide `KeyValue` or `Tcp` yet, so a program that requires either is an error at its entry point
in a component build ([`NYX0237`](./errors#nyx0237)), and is served by `nanyx run` only: no runtime of
the world yet keeps a `wasi:keyvalue` store between requests that it could be built on
([#3406](https://github.com/nanyx-lang/nanyx/issues/3406)), and `Tcp` waits for `wasi:sockets`
([#3479](https://github.com/nanyx-lang/nanyx/issues/3479)).

- **The runtime may reuse an instance.** `wasmtime serve` gives an instance of the component up to 128 requests, one
  after another, and the program runs afresh for each, so nothing the program computes is kept from one request to the
  next. The instance's memory is, though, and a request that crashes ends its instance, which the runtime answers with
  a 500. `wasmtime serve --max-instance-reuse-count 1` gives each request an instance of its own, as `nanyx run` does.
- **An instance answers one request at a time.** The runtime gives it no second request until it has written the
  first's response, and starts other instances for requests that come in meanwhile.
- **A request whose method `Request` has no case for,** such as `CONNECT` or `TRACE`, is answered with a 400, without
  calling the handler.

# Connecting over TCP

The console host and the HTTP host provide [`Tcp`](../stdlib/tcp), connections over TCP, so that a client for a network
protocol, such as Redis's or Postgres's, is an ordinary package written in Nanyx rather than something a host builds
in. A client requires `[Tcp]`, and so does everything that calls it, up to the entry point: a host that doesn't provide
`Tcp` keeps every such client out.

A connection reads and writes bytes, `Array(UInt8)`, through `nanyx/tcp`'s functions: `tcp.connect(host, port)`,
`tcp.write(connection, bytes)`, `tcp.read(connection, max)`, which gives up to `max` bytes of what has arrived, and none
once the other end has closed the connection, and `tcp.close(connection)`. A connect, a write and a read each wait while
the program's other tasks run, so they require `Async`:

```nanyx fragment
import nanyx/tcp as tcp

@entry
def main: [Async, Tcp] Request -> Response = { _ ->
  match tcp.connect("localhost", 6379)
    | #some(connection) ->
      ignore(tcp.write(connection, string.toUtf8("PING\r\n")))

      def reply = match tcp.read(connection, 512)
        | #some(bytes) ->
          match string.fromUtf8(bytes)
            | #some(text) -> text
            | #invalidUtf8 -> "?"
        | _ -> "no reply"

      tcp.close(connection)
      Response.text(200, reply)
    | _ -> Response.text(503, "Redis isn't running")
}
```

`tcp.secure(connection, serverName, trust)` puts TLS over a connection, as the server `serverName`, before anything
else is written, or, for a protocol such as Postgres's or SMTP's, once the server has agreed to it. `trust` says how the
server's certificate is checked: `#system`, against the authorities the system trusts; `#authority(pem)`, against the
certificates in `pem` alone, as for a database whose certificate a private authority signed; or `#unchecked`, which
encrypts but takes any certificate. A certificate that fails the check is `#other`, saying why.

`nanyx run` connects on the program's behalf, and a request's trace holds what each connection read, so a request
replays with no server running; a replay whose program writes something else to a connection than the request did stops
there. A connection the program leaves open is closed when its run, or under the HTTP host its request, ends. A
component doesn't provide `Tcp` yet ([#3479](https://github.com/nanyx-lang/nanyx/issues/3479)).

### Keeping a connection between requests

A connection `tcp.connect` opens lasts no longer than its request. One a request borrows with `tcp.borrow(key, host,
port)` and gives back with `tcp.giveBack(connection, kept)` stays open for a later request, so that a client that signs in
once it connects does so once, not for every request. A client's package does this for its users, with a function such as
nanyx.postgres's or nanyx.redis's `connect`, which borrows a connection, runs a function with it and gives it back.

```nanyx fragment
match tcp.borrow("cache", "localhost", 6379)
  | #some(connection, #none) -> ...         -- just opened: sign in
  | #some(connection, #some(kept)) -> ...   -- an earlier request's, with what it gave back
  | #timeout -> ...                         -- as many as may be are lent
  | e -> ...
```

- **The key** says which connections are interchangeable: the server and who is signed in, with something that proves it,
  such as a hash of the password. A request's trace holds it.
- **`kept`** is bytes of the client's, what the next must know to go on using the connection.
- **One request at a time** has a connection. One that isn't given back, as when the handler crashes, is closed.
- **What a client gives back must be as good as new.** The host knows no protocol, so the client ends what was left
  open, such as a transaction, and closes a connection it can't vouch for.
- **Limits.** Under `nanyx run`, at most 10 connections are open under a key, and a borrower waits up to 15 seconds for
  one. A connection is closed once it has been idle for 5 minutes, or is an hour old when it is given back or borrowed, or
  the server at the other end closes it. A reload under `--watch` starts with none.

[nanyx.redis](https://github.com/nanyx-lang/redis), from the package index, is such a client: a Redis client written
over `Tcp`, with `fake.serve`, a Redis kept in memory, for tests.
[`examples/todo.api`](https://github.com/nanyx-lang/nanyx/tree/main/examples/todo.api) keeps its todos in Redis with it,
behind a `TodoStore` context of its own, so that only its `@entry` requires `Tcp`, to borrow a connection for each
request with `redis.connect`: its tests run the routes against a list in memory, and the Redis-backed store against `fake.serve`.

# The playground host

The playground host, `nanyx.playground.host`, runs a console program in a web page, as the [playground](./playground)
does. It stands in for the console host: it provides the same `Console`, from `nanyx.cli`, whose output goes
to the page, `Random`, drawn from a generator the page seeds, `Clock`, the browser's time, and `Async`, so that a
program can start [tasks](../language-guide/async) and sleep, so a program that needs only those compiles under it unchanged. It
provides nothing else, no `Env`, `FileSystem` or `Http`, so a program that needs one of them is an error naming the
host:

```
error NYX0205: 'file.read' requires the context 'FileSystem', which the host 'nanyx.playground.host/playground.host' does not provide
```

The compiler built for the browser runs a script under it unless the script's `::host` names another; elsewhere a
script runs under it with `::host nanyx.playground.host`. The package ships the JavaScript that runs such a program in a web
worker and passes what it prints, and what its `dbg`s print, to the page. Reading a line waits for a line typed in the
page, and gives `#endOfInput` once the input has ended.

# The browser host

The browser host, `nanyx.browser.host`, runs an app in a web page, as Elm does. A program marks three defs: `@model`, the
model it starts with; `@view`, which draws a model as an `Html` of [`nanyx.html`](../stdlib/html); and `@update`, which
gives the next model from a model and the message one of the view's handlers gave. The site's
[demos](/demos) are apps for it, among them Nim, whose players' strategies are contexts
([Demos](../deep-dives/demos)).

```nanyx fragment
module main

type Msg = #increment | #decrement

@model
def start = 0

@update
def update: int, Msg -> int = { count, msg ->
  match msg
    | #increment -> count + 1
    | #decrement -> count - 1
}

@view
def view: int -> Html(Msg) = { count ->
  div([]) {
    button([onClick(#decrement)]) { text("-") }
    text("{count}")
    button([onClick(#increment)]) { text("+") }
  }
}
```

with `host = (package = "nanyx.browser.host")` in its manifest. Its prelude brings `nanyx.html`'s elements and
attributes, and its [`Key`](../stdlib/key), into every module. An element takes its attributes, then a block whose
statements are its children, in loops and branches too ([`html`](../stdlib/html),
[Collecting statements](../language-guide/workflows#collecting-statements)). It provides `Random`, from the browser's `crypto.getRandomValues`, and `Clock`, the
browser's time, to `update` and `view`, and to `update` also `Async`, `Http` and `Later`, below. It provides no
`Console`, `Env` or `FileSystem`.

The three may be in one module or several, and needn't be exported. They must agree: `@update` and `@view` take the
type `@model` is, and `@update` takes the messages `@view` gives. One that doesn't fit the others is `NYX0237` at its
attribute, with the type expected of it and where the others are, and so is a `@view` that requires a context the host
doesn't provide, such as `Console`. The host knows nothing the compiler was told specially:
[its `run`'s type](#naming-its-entry-points) says all of this.

## Keys

`onKeyDown` and `onKeyUp` give the message their function makes from the [`Key`](../stdlib/key) pressed or let go:
`#arrowUp`, `#space`, `#character("q")`, or `#other("Shift")` for a key without a case of its own. A key goes to the
handler of the focused element or the nearest element around it that has one, and, while nothing in the app has the
focus, as in a game, to a handler on the view's outermost element:

```nanyx fragment
type Msg = #jump | #duck(bool) | #ignored

def view: Model -> Html(Msg) = { model ->
  div(
    [
      onKeyDown(
        { key ->
          match key
            | #space | #arrowUp -> #jump
            | #arrowDown -> #duck(true)
            | _ -> #ignored
        }
      )
      onKeyUp({ key -> if key == #arrowDown then #duck(false) else #ignored })
    ]
  ) {
    text("...")
  }
}
```

A key held down is pressed again each time it repeats. The page doesn't scroll for the space bar, the arrows, Page Up,
Page Down, Home or End that a key handler hears, unless the focus is on a field, a button or a link, which use them, or
Ctrl, Alt or Meta is held; every other key does what it always does.

[`examples/lostping`](https://github.com/nanyx-lang/nanyx/tree/main/examples/lostping), an endless runner, is played
so: its root element's key handlers jump and duck, a tap on the room jumps too, and the game moves on a tick each frame,
`later({ sleep(16ms); #tick(run) })`, which `update` asks for again after each tick while the game runs.
[`examples/stowage`](https://github.com/nanyx-lang/nanyx/tree/main/examples/stowage), a falling-crate puzzle, ticks
only when its load is next due to fall, sleeping for the time left, so it draws a view only for a fall or a key.
[`examples/glowworm`](https://github.com/nanyx-lang/nanyx/tree/main/examples/glowworm), a worm crawling a grid, ticks
only when the worm is next due to crawl, `later({ sleep(wait); #tick(run) })`, and keeps the turns pressed between two
crawls, so that quick ones aren't lost. The [Demos](/demos) page has all three to play.

## Pointers

`onPointerDown` and `onPointerUp` give a message when a pointer, a finger, a pen or a mouse button, is pressed on an
element and when it lets go, so a button can do something for as long as it is held, as a game's on-screen pad does. A
pointer lets go when it is lifted, when the browser cancels it, or when it leaves the element, so a finger dragged off a
button lets it go, and only a pointer pressed on the element lets go of it. A touch on an element with a pointer handler
doesn't scroll or zoom the page, nor open its menu when held:

```nanyx fragment
button([class("pad"), onPointerDown(#walk(#forward)), onPointerUp(#stop(#forward))]) { text("▲") }
```

## Large views

Each frame, the host writes the whole view for the page, and the page compares all of it with what it shows. A view with
a large part that seldom changes, such as the hundreds of walls of a scene drawn in 3D with CSS, can say so with
[`lazy`](../stdlib/html#lazy): the part is drawn again only when its key changes, and otherwise the page leaves it as it
is, so it costs almost nothing a frame. Its handlers go on working.

```nanyx fragment
def view: Model -> Html(Msg) = { model ->
  div([class("scene"), style("transform", camera(model.player))]) {
    lazy(key = "walls-{model.level.id}", render = { walls(model.level) })
    for model.sprites | s -> sprite(s)
  }
}
```

The key is the promise that the part is the same: it names everything `render` reads, here the level, so that the walls
are drawn again when the level changes and only then. A key that leaves out something `render` reads draws the part as
it was; in development the host checks the parts it kept now and then, and says on the page's console when one would be
drawn differently now. `render` reads no context, not the clock nor random numbers, and two lazy parts in one view need
two keys. In a scene of 1,000 walls under one key, with a camera and three sprites moving each tick, a frame's view is
471 bytes rather than 133 KB, and the page takes 0.14 ms rather than 0.92 to draw it.
[`examples/overdue`](https://github.com/nanyx-lang/nanyx/tree/main/examples/overdue), a first-person walk through a
library drawn so, keeps its shelves, its books and its on-screen pad in three lazy parts.
[`examples/thaw`](https://github.com/nanyx-lang/nanyx/tree/main/examples/thaw), a block breaker, keys its wall by the
score, which changes exactly when a block is hit, so the wall is drawn again only then.
[`examples/reckon`](https://github.com/nanyx-lang/nanyx/tree/main/examples/reckon), a spreadsheet, keys each row by
the number of changes made, the cell selected and, for the selected cell's row, the text being typed, so typing a
formula draws one row of the twenty.

## Effects in `update`

`update` does effects through contexts, as code under any host does: a request is `Http`'s, from `nanyx.http`, so a
library written for a server works in an app unchanged, and `update`'s type says what it may do. But a request made in
`update` itself would hold up the app until it was answered. So what `update` shouldn't wait for it starts with
`later`, which runs it as a task and gives back at once; what the task gives back is a message, which comes to
`update` when the task is done, as a handler's does, while the app goes on handling events:

```nanyx fragment
import nanyx.http/client as http

type Msg = #load | #loaded(string) | #tick

def update: [Async, Clock, Http, Later(Msg)] Model, Msg -> Model = { model, msg ->
  match msg
    | #load ->
      later({
        match http.get("/todos")
          | #some(response) -> #loaded(Response.bodyText(response) ?? "")
          | _ -> #loaded("")
      })

      later({
        sleep(500ms)
        #tick
      })

      model with (loading = true)
    | #loaded(body) -> model with (loading = false, todos = body)
    | #tick -> model
}
```

The messages come in the order the tasks finish. `Later(Msg)` in `update`'s type is the host's, at the app's own
messages, so a task can only give a message `update` takes. A request's URL may be relative, which is read against the
page's, and the page sends it with `fetch`, so a server other than the page's must allow it (CORS). `sleep` waits on
the page's timers.

`nanyx new acme.counter --host nanyx.browser.host` starts such a package, with the counter above, which
[`examples/counter`](https://github.com/nanyx-lang/nanyx/tree/main/examples/counter) is too.

`nanyx run` builds the program and serves the page on the host's `port`, 3000 unless the manifest's
`settings = (port = 8080)` gives another, and says where: open that address in a browser. Each time a source file or the
manifest changes, it builds the program again, and the page reloads itself, keeping the app's model
([Reloading an app](#reloading-an-app)); a build that fails is said where `nanyx run` runs, and the page keeps the last
one.

`nanyx build` writes the module and, beside it, the host's runner: `index.html`, the page's script and the worker's,
and `program.json`, which names the module and gives the host's settings. Serve `out/` as it is. The program runs in a web worker, which waits for
the page's next event, a request's answer or a timer, so the page has to be cross-origin isolated, served with `Cross-Origin-Opener-Policy:
same-origin` and `Cross-Origin-Embedder-Policy: require-corp`, as `nanyx run` serves it; a page that isn't says so in
place of the app. What the
program's `dbg`s print goes to the browser's console. How the host and its runner work is in
[Hosts](../deep-dives/hosts#how-its-built) in the Deep dives section.

## The timeline

Served by `nanyx run`, the host keeps a timeline of the app: each message it gives `update`, in order, a `later` task's
among them as the message it comes back as, what `update`'s `Http`, `Clock` and `Random` were answered with while it
ran, and the model after it. A model shares its parts with the one before it, so keeping each costs what changed. The
timeline keeps up to 1000 steps, the model it starts with among them: past that, the oldest after the first are
dropped, which the page says once in its console. A deployed page, served any other way, keeps none of it.

The page asks for it through `nanyxTimeline`, which it makes in development, each call a promise of the host's answer:
`count()`, how many steps there are, numbered from 0, the model it starts with; `message(n)`, `answers(n)` and `model(n)`, step *n*'s
message, what its effects were answered with and its model, each as `dbg` writes it; `view(n)`, the view of step
*n*'s model, as the page draws it, made without running anything else; `pause()`, after which no event reaches `update`
and a task `later` started that finishes is held until the app resumes; `show(n)`, which pauses it showing step *n*'s
view; `resume()`, from where it was; and `resumeFrom(n)`, from step *n*'s model, dropping the steps after it. VS Code's
Timeline view is built on it: `nanyx run` relays its commands to the page, as lines such as `model 3`, and the page's
answers back ([A browser app's timeline](./vs-code-extension#a-browser-apps-timeline)). A step can also be
debugged on its own, its one `update` run again under the debugger with its effects answered from the timeline
([A browser app's update](./debugger#a-browser-apps-update)).

### Saving a timeline

A timeline is saved to a file and opened again later, as a [recording](./recording) is: attached to a
bug report, it shows what the reporter did. `nanyxTimeline.save()` gives the file's text, and `download()` saves it as
`timeline.nyxtimeline`; the Timeline view's **Save** does the same. The file holds the timeline's messages and what
their effects were answered with, each message written through its type's description, as a reload writes it, and the
shape hashes of the build's model's and messages' types. It holds no model.

`nanyx run --replay <file>` opens it: the page makes the model again by replaying the messages from the first model, each
`update`'s effects answered from the file, and pauses at the last step, with every step to look at in the Timeline
view, as if the app had just run them. A file saved by a build whose model's or messages' types differ is refused
([NYX0320](./errors#nyx0320-recording-of-another-program)); with `--live` too, its messages are read as
this build's types are, as a reload reads them, and the replay goes on live from the first effect the new code asks for
that the file doesn't have. A file that isn't a saved timeline is [NYX0322](./errors#nyx0322-unreadable-recording).
A page opened while it is served opens the timeline again, and so does each fresh page, until a build changes the app's
types; a reload for a new build keeps the model as any reload does. A timeline that dropped its oldest steps, past the
1000 it keeps, can't be replayed, and opens as the app starts, from its `@model`.

## Reloading an app

When `nanyx run` builds the app again, the page reloads and the app keeps its model, so a form half filled in is still
half filled in after a change to the view. Before the page reloads, the old build writes the model and the timeline's
messages through their types; the new one reads the model back as its own type, and draws it. A change to the model's
type is read by these rules:

- A field added with a [default](../tour/records#fields-with-defaults), or one that may be absent, is filled with it,
  and a tag added to a union changes nothing: the model is kept.
- A field removed or renamed, a field whose type changed so that its value no longer reads as it, and a tag removed that
  the model holds, each stop the model being read, at a path such as `Model.todos[].done`.

A model that can't be read is made again: the new build starts from its `@model` and is given the timeline's messages, in
order. What `update` asked of `Http`, `Clock` and `Random` while it handled each is answered as it was the first time,
not done again, and a `later` task isn't started, since the message it came back as is in the timeline too. Where the
new code makes a call the timeline doesn't have, it goes on live from there, and the messages after that one are left
out. Where the messages themselves no longer read as the new message type, the app starts from its `@model`.

A model holding a map, a set, a function, a sized number or a nominal type isn't carried yet: it is made again from the
messages. VS Code's **Replay from start** makes it again even when its type is unchanged, as after fixing a bug in
`update`, when the model kept is still the one the bug made; `nanyx run` takes it at `/__nanyx/replay`
([A browser app's timeline](./vs-code-extension#a-browser-apps-timeline)). What each reload did is
printed where `nanyx run` runs, and in the page's console:

```text
[reload] Kept the model
[reload] The model changed at Model.todos[].done, which is no longer a whole number: replayed 42 messages
[reload] Replayed 17 of 42 messages: Http GET /api/items differs, live from there
[reload] Restarted from the start: message 3 no longer reads as Msg: Msg no longer has the tag #toggle
```

A timeline past its limit of steps has dropped messages, so its app starts from its `@model` when its model can't be read.

## Styling an app

A view gives its elements classes with `class("controls")`, and an inline style with `style("color", "red")`. The
stylesheets for those classes, and any images or fonts, go in the package's `static/` directory, beside its manifest.
`nanyx build` copies the directory's files beside the page, and the host's settings name the page's title and the
stylesheets it links, which are paths in `static/`:

```
host = (package = "nanyx.browser.host", settings = (title = "Counter", stylesheets = ["counter.css"]))
```

The page is titled with the program's name when there is no `title`. While `nanyx run` serves the app, a change to a
stylesheet in `static/` restyles the page where it is, so the app keeps its model, and a change to any other file there
reloads the page. Neither builds the program again. A `static/index.html` takes the place of the host's page, for an app
that wants a page of its own; it has to start the program as the host's does.

# The test host

The test host, `nanyx.test.host`, runs one test of a program's: a test build runs under it in place of the program's own
host, and its entry point runs the test at the index the host gives it ([Test builds](../deep-dives/test-builds)). It
provides `Console`, whose output it gives the runtime and whose input is empty, `Random`, seeded with the runtime's
seed as [`random.seeded`](../stdlib/random) seeds it, and `Async`, and nothing else, so a test that requires any other
context loads it with `use` (`NYX0312`). A test marked [`@test(#io)`](../tour/testing) has the console host's
real `Console`, `Env` and `FileSystem` instead, written in the host library `nanyx.wasi`. Its `filesInMemory` root,
`test.host.memory`, which [`nanyx test --files-in-memory`](./command-line#nanyx-test) builds tests from,
keeps such a test's files in memory over the real ones.

# Where `dbg` prints

[`dbg`](../stdlib/console#dbg) needs no context, so it works under every host, but where what it prints goes is the
host's to decide. A debug build that `nanyx run` runs gives each `dbg` it reaches to the runtime first, with where it is
written and the value's text:

- **The console host** writes it to standard error, `[main.nyx:12] 84`, in order with what the program writes there
  itself, or, run with [`--dbg-to`](./command-line#nanyx-run), as the editor runs it, to that file, a
  line of JSON each, and nothing to standard error.
- **The HTTP host** writes it to the server's log, with the request it came from, `dbg (GET /hello): [src/main.nyx:5]
  "Ada"`, and never into the response.
- **A host of your own** gets the console host's: the line on standard error. So does a module written by `nanyx build`
  or `nanyx wasm` and run by another WebAssembly runtime, which writes it there itself.

A release build has no `dbg` to print.

# Hosts and contexts

A host provides the contexts a program may require, and only those. A function that requires a context the host doesn't provide can't be called from the entry point, so a host that provides no `FileSystem` guarantees that neither the program nor any library it uses touches the file system. A library says what it needs in its types, `[Console]`, and runs under every host that provides it.

# Writing a host

A host is a package whose manifest says it is one, in its `package`'s `host` field: `root` names the module that exports `run`, and `prelude`, which may be left out, the module whose exports every module of a program it runs sees.

```nanyx fragment
package = (
  name = "acme.shout.host"
  version = "0.1.0"
  sources = ["src/**/*.nyx"]
  host = (root = "shout.host", prelude = "shout.prelude")
)
```

A host's name ends in `.host`, and only a host's does: the library a host runs programs against, which declares the
contexts it provides, takes the short name, and the host is that name with `.host` after it, as `nanyx.cli` and
`nanyx.cli.host` are. A program names its host once, in its manifest, while a library names the short name wherever it
imports the library, so the short name goes to the library. A package that declares a `host` under another name, or is
named `.host` and declares none, is an error at its name ([`NYX0053`](./errors#nyx0053)).

Naming a package as a host when its manifest doesn't declare it one is an error.

## Naming its entry points

A program's entry point is the def marked `@entry`, unless its host names other attributes, in `entries`. A host whose
program is several things names one for each, and a program marks each part where it is, in one module or several:

```nanyx fragment
host = (root = "loop.host", prelude = "loop.prelude", entries = (model = #one, update = #one, view = #one, finish = #optional))
```

```nanyx fragment
@model
def start: State = (count = 0)

@update
def step: State -> State = { state -> state with (count = state.count + 1) }

@view
def draw: State -> string = { state -> "{state.count}" }
```

`run` takes the parts as a record, with a field for each attribute, and its type relates them to each other: here one
type variable is the model of all three. An `#optional` attribute may be left out, so its field is one that
[may be absent](../tour/records#fields-that-may-be-absent), and the record is then a type with a name:

```nanyx fragment
export type App(m) = (model: m, update: ([Console] m -> m), view: (m -> string), finish?: ([Console] () -> ()))

export def run: [HostRuntime] App(m) -> () = { app -> ... }
```

A host that names one attribute, `entries = (handler = #one)`, is passed its def as it is, as the def marked `@entry` is.

- The defs needn't be exported, and each may write its type or not.
- A second def with one attribute is an error at it ([`NYX0043`](./errors#nyx0043)). A program that marks some of its
  parts but not all is an error where its manifest names the host ([`NYX0061`](./errors#nyx0061)), and one that marks
  none has nothing to run.
- A part that doesn't fit `run`, or the other parts, is an error at its attribute ([`NYX0237`](./errors#nyx0237)). The
  type of `run` is how a host says what its parts must agree on: under the one above, a `@view` of another model than
  `@model`'s is told it doesn't fit the def marked `@model`, and where that is. Where two parts agree and a third
  doesn't, the third is the one reported.
- `@entry` is unknown under a host that names others.
- A host can't name an attribute the compiler has a meaning for, such as `@test` or `@component`, and at least one of
  its attributes is `#one`.
- A script marks its parts itself, all in its one file.

## Other roots, and a runner

A host may also have a component root, which `nanyx build` builds a [WASI 0.3 component](../deep-dives/components)
from: `component = (root = "shout.host.wasi", world = "wasi:cli/command@0.3.0")`, beside `root`. It exports `run` as the
root does, written against the WIT of the world it names, which the package keeps in its `wit` directory, with the
packages that WIT uses under `wit/deps`. It provides no context the root doesn't: one more is an error at its `run`
(`NYX0275`). It may provide fewer, one whose WASI interface no runtime serves yet: a program that requires it is then an
error at its entry point in a component build alone (`NYX0237`), and runs under `nanyx run` as before. A host whose programs may be library components, packages with `@component` defs and no `@entry`,
also names the world they are built in, which imports what its other world does and exports nothing:
`library = "nanyx:console/library"`, beside `world`. Without one, building a library component under the host is an
error.

A host may also have a root that runs a program with its files in memory, which
[`nanyx run --files-in-memory`](./command-line#nanyx-run), as the editor's live mode runs a program,
builds the program from in place of `root`: `filesInMemory = "shout.host.memory"`, beside `root`. It exports `run` as
the root does, and runs the entry point with a `FileSystem` that keeps what the program writes in memory, over the real
files, as `nanyx.fs`'s [`filesystem.overlay`](../stdlib/filesystem) does. The console host's is `cli.host.memory`,
whose `run` calls `cli.host`'s `provide` with the entry inside `filesystem.overlay`. A program built without the flag
is built from `root` as always, and has none of it. Without one, `--files-in-memory` under the host is an error.

A host whose imports have no standard on the other side ships the code that implements them, such as a web page and
the scripts that load the module into it, in a directory its manifest names: `runner = "runner"`, beside `root`. The
directory is in the package, relative to its manifest, and is packed with it, so a host from the package index has it
too. `nanyx build` writes its files beside the module it writes, keeping the folders in it, so that with a runner
holding `index.html` and `js/page.js`, `out/` holds the module, `index.html` and `js/page.js`, a site that can be served
as it is. A runner that isn't a directory in the package is an error at it. The playground host's runner is its
`runner` directory, the page's script and the worker's. Beside the runner's files, `nanyx build` writes `program.json`,
which names the module, `{"module": "app.wasm", "settings": {"port": 3000}}`, and gives each setting the host takes, as
the program's manifest gives it or by default, so the runner reads its program's settings there. And it copies the
program's package's `static/` directory over them, so an app can ship files the runner's page uses, as a browser app's
stylesheets are ([Styling an app](#styling-an-app)).

A core module runs its program as it is instantiated, from its start function. A host whose imports read the module's
memory while the program runs, as a page's do, needs the instance before that: with `start = #exported`, beside
`root`, a core module built under it with `nanyx build --core` or `nanyx wasm` exports its start as `__nanyx_start`
instead, for what instantiated it to call. The playground host says so. The default is `start = #onInstantiate`.

A host's roots may also export `provide`, which takes a function of the shape `run` does, calls it under the contexts
the host provides, and gives back what it returns: `export def provide: [HostRuntime] ([Log] () -> a) -> a`. A
component's export that requires contexts, an [`@component`](../tour/attributes#component) def such as
`[Clock] int -> int`, is called through it, so it runs under the host's contexts as the entry point does. A context
`provide` doesn't provide is an error at the export (`NYX0237`), and under a host whose roots have no `provide`, as the
HTTP host's haven't, so is every export that requires contexts. The console host's roots export one, and their `run`
calls it. The host here provides one context, `Log`, which writes a line in capitals. The context is declared in a module of its own:

```nanyx fragment
--| What a program under the shouting host can do.
export module shout.log

--| Writes a line, loudly.
export context Log = (line: string -> ())
```

The prelude re-exports it, so a program calls `line` without importing anything:

```nanyx fragment
export module shout.prelude

export shout.log (Log)
```

The root module exports `run`, which takes the entry point, loads the contexts the host provides with `use`, and calls it. `run`'s parameter type is the entry shape the host accepts: here, a function with no parameters that may require `Log`. What the entry point returns is ignored.

```nanyx fragment
export module shout.host

import (
  nanyx/host
  nanyx/string
  shout.log as (Log)
)

@extern("wasi_snapshot_preview1", "fd_write")
def fdWrite: [HostRuntime] Int32, Int32, Int32, Int32 -> Int32

def writeLine: [HostRuntime] string -> () = { text ->
  def loud = string.uppercase(text) ++ "!\n"
  def iovec = allocate(12)
  writeI32(iovec, addressOf(loud))
  writeI32(iovec + 4, byteLength(loud))
  ignore(fdWrite(1, iovec, 1, iovec + 8))
  keepAlive(loud)
  free(iovec)
}

export def run: [HostRuntime] ([Log] () -> a) -> () = { entry ->
  use Log(line = { text -> writeLine(text) })
  ignore(entry())
}
```

An application that names this host, `host = (package = "acme.shout", from = #path("../shout"))`, gets `Log` and nothing else:

```nanyx fragment
module main

@entry
def main = {
  line("hello")
}
```

It prints `HELLO!`. A call to `println` in it is an unknown function, since this host provides no `Console`.

## `HostRuntime`

`run` and the functions it calls require [`HostRuntime`](../stdlib/host-runtime), a context with no members that marks the host. The toolchain provides it only to the modules of the host's own package (its root, its component root, and the modules they share) and of the [host libraries](#host-libraries) it depends on; anywhere else, including the other packages the host depends on, a function that requires it, or calls one that does, is an error (`NYX0238`). Foreign functions and host memory require it, so only the host can call them, and a library can only reach the outside world through the contexts the host chose to provide.

## Foreign functions

A **foreign function** is a function the WebAssembly module imports from its embedder: under `nanyx run`, a WASI call such as `fd_write`. It is declared with the [`@extern`](../tour/attributes#extern) attribute, which names the import's module and name, and a def with a type and no value:

```nanyx fragment
@extern("wasi_snapshot_preview1", "proc_exit")
def procExit: [HostRuntime] Int32 -> ()
```

- **Its type** takes and returns only WebAssembly's value types, written as the sized numbers `Int32`, `Int64`, `Float32` and `Float64`, or `()` for no result. Strings, records and lists don't cross the boundary: a host passes their addresses and lengths, in [host memory](#host-memory). Any other type, a value after the type, or arguments other than two strings is an error (`NYX0241`).
- **It requires `HostRuntime`**, and a type without it is an error (`NYX0242`). Any module may declare a foreign function, but only a host can call one.
- **Each import is declared once.** Two foreign functions that name the same import with different types are an error (`NYX0243`).
- **The embedder provides it.** `nanyx run` provides WASI preview 1's functions. An import it doesn't provide fails when the module is loaded, with an error that names the import.

A foreign function can be called, but naming one as a value, rather than calling it, can't be compiled yet.

## Host memory

A foreign function deals in addresses in the module's linear memory: WASI's `fd_write` reads the bytes it writes from a buffer, and `args_get` writes the arguments into one. [`host.memory`](../stdlib/host-memory), which a host imports through `nanyx/host`, gives it that access. Every function in it requires `HostRuntime`:

- `allocate` and `free` a block of bytes;
- `readByte`, `readI32` and `readI64`, and `writeByte`, `writeI32` and `writeI64`, at an address;
- `addressOf` and `byteLength`, where a string's bytes are and how many there are, and `stringAt`, a new string copied from an address and a length;
- `keepAlive`, which keeps a string alive until it is called, for one whose address is written into memory a foreign function reads, as the iovec above is;
- `hostState`, the address of 4096 bytes set aside for the host, all zero at the start, for what it keeps from one call to the next.

These are the only unchecked operations a host performs. A read or a write outside the module's memory traps, but one inside it where the host has no block reads or overwrites the program's own data.

## Waiting on the host

A call that waits, such as a request, shouldn't hold up the program's other [tasks](../language-guide/async). A host's code that waits
starts what it waits for, then looks whether it has finished, and between looks calls
[`host.async`](../stdlib/host-async)'s `waitOnHost`, from `nanyx/host`. That stops the task, and the scheduler runs the others. Once
every task is waiting, the scheduler calls the host's wait, the function `waitOnHost` was given, which blocks until
something the host started may have finished, or until a timeout. Then each task that waited on the host looks again.
The console host's requests work this way, on the runtime's `nanyx:http` and its `nanyx:async` wait:

```nanyx fragment
@extern("nanyx:async", "wait")
def runtimeWait: [HostRuntime] Int32 -> ()

def answerOf: [Async, HostRuntime] Int32, Int32 -> Int32 = { handle, kind ->
  def length = httpPoll(handle, kind)

  if length >= 0 then length else
    waitOnHost(runtimeWait, -1)
    answerOf(handle, kind)
}
```

The hosts' component roots wait the same way, on one waitable set the instance shares
([Components](../deep-dives/components#waiting-while-other-tasks-run)).

The second argument is how long the task can wait before it must look again, in milliseconds, or -1 for as long as it
takes: a sleep passes what is left of it. The scheduler calls the host's wait with the shortest any task passed. A host
whose waits block, as WASI preview 1's file functions do, needs none of this: the call holds the instance until it is
done, and the other tasks run after it.

## Host libraries

Hosts share what they are written on through _host libraries_: packages whose manifest says `hostLibrary = true` in its `package`. A host library's modules may require `HostRuntime`, as a host's own do, when the build host's package depends on it, or when the library is checked or packed on its own, so two hosts call the same foreign functions without each declaring them:

```nanyx fragment
package = (name = "acme.platform", version = "0.1.0", sources = ["src/**/*.nyx"], hostLibrary = true)
```

A program that depends on a host library can import it, but can't call what requires `HostRuntime` there, since the program's own code may not require it. The compiler ships one, `nanyx.wasi`, which the console host and the HTTP host are written on.

# Packages the compiler ships

The compiler ships the packages every program needs beside itself, in a `packages` directory next to the `nanyx` executable, so a program builds and runs with nothing downloaded:

- `nanyx.cli.host`, the console host;
- `nanyx.cli`, its interface package, which declares `Console` and `Env`;
- `nanyx.fs`, the interface package of the file system, which declares `FileSystem`, `Path` and the functions on them;
- `nanyx.http`, the interface package of HTTP, which declares `Http`, `Request`, `Response` and the functions on them;
- `nanyx.http.host`, the HTTP host;
- `nanyx.wasi`, the [host library](#host-libraries) the console and HTTP hosts are written on: the console's `Console`, `Env` and `FileSystem` on WASI preview 1, WASI's random source and clocks, the runtime's `nanyx:http`, `nanyx:keyvalue` and `nanyx:tcp`, and the component model's canonical ABI and WASI 0.3 interfaces their component roots use;
- `nanyx.html`, HTML views as values, which the browser host draws and any program can write out as text;
- `nanyx.playground.host`, the playground host, which runs a console program in a web page;
- `nanyx.browser.host`, the browser host, which runs an app of a `@model`, an `@update` and a `@view` in a web page;
- `nanyx.test.host`, the test host, which runs one test of a program's in a test build.

A package the compiler ships is a package from the [package index](../tour/packages#package-dependencies) like any other: a manifest names it at a version, and the lockfile locks it with its SHA-256. The compiler seeds the version it ships into the package cache, so that version needs no download, and a build with no network finds it. A host, and the host library hosts are written on, build with the compiler they ship with only. In a `::host` or `::install` directive a package the compiler ships needs no version at all, `::install nanyx.cli`, which is the version it ships. The standard library, `nanyx/...`, is built into the compiler and is never listed as a dependency.
