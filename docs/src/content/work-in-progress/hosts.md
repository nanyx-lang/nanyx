---
title: "Hosts"
description: "Hosts still to come (a sandbox host, composite hosts), what the HTTP host still needs, and the open questions"
order: 3
---

The console, HTTP, playground and browser hosts are built. How to choose, use and write a host is in [Hosts](../standard-tools/hosts),
and how the compiler builds hosts, and why they have the shape they do, is in [Hosts](../deep-dives/hosts) in the Deep
dives section. This page keeps the hosts still to come, what the built ones still lack, and the open questions.

# Hosts still to come

Each host takes one entry shape and provides a set of contexts:

| Host | Entry shape | Provides |
| --- | --- | --- |
| Plugin / sandbox host | host-defined | only what the embedder grants |
| Test host | test functions | fakes or recorders of the contexts the code under test requires |

# Running in a browser

A console program runs in a page under the [playground host](../standard-tools/hosts#the-playground-host).

## A browser host

A browser app runs under the [browser host](../standard-tools/hosts#the-browser-host), which is built. The browser owns the
main loop, so the entry is a description of the app rather than a procedure, as in Elm: a record of `init`, `update`
and `view`, which the host runs in a web worker that blocks waiting for the page's next event. What it still lacks is
on [Browser host](./browser-host).

# Serving HTTP

The [HTTP host](../standard-tools/hosts#the-http-host) is built: its entry is a `Request -> Response` handler, and
`nanyx run` serves it with a fresh instance per request. What it still needs:

- **More contexts.** It provides `Http`, `Async`, `Random`, `Clock`, `KeyValue`, `MemoryCache` and `Tcp`. `Log` and `Env` are planned, and
  later perhaps a database. `Log` doesn't exist yet. `Env`'s members are written in the console host's root
  module; moved into the [host library](../standard-tools/hosts#host-libraries) `nanyx.wasi`, they could be shared. It won't
  provide `Console` or `FileSystem`.
- **Route patterns.** A `#Path` pattern would match a path and bind its parts. It isn't built; the
  [HTTP server walkthrough](../walkthroughs/http-server) splits the path and matches the parts with a list pattern:

  ```nanyx fragment
  @entry
  def main: [Log, Clock, Env] Request -> Response = { req ->
    match req.method, req.path
      | #get, "/" -> Response.text(200, "Welcome")
      | #get, #Path('/hello/{name}')(name) -> Response.text(200, "Hello, {name}!")
      | _ -> Response.text(404, "Not Found")
  }
  ```

- **More of `KeyValue`.** The store a program keeps state in between requests is built
  ([Keeping state between requests](../standard-tools/hosts#keeping-state-between-requests)); no memory is shared between
  requests, since a deployed runtime gives each request an instance too, and a request's trace records what it read
  from the store. What is still to come:
  - **In a component** ([#3406](https://github.com/nanyx-lang/nanyx/issues/3406)). The component root doesn't provide
    `KeyValue` yet, so a component build of a program that requires it is `NYX0237`. It would map `KeyValue` onto
    `wasi:keyvalue`, the WASI interface for a store the runtime provides. `wasmtime serve`'s own store is kept in
    memory and starts afresh for each instance, so it keeps nothing between requests; Spin 4.1 serves
    `wasi:http/handler@0.3.0` and provides `wasi:keyvalue` stores it is told of in its manifest, untried.
  - **A typed layer**, a library over `KeyValue` that writes and reads records through their type descriptions, so a
    program doesn't write JSON by hand; and a database context for a program that outgrows a key-value store. Neither
    changes the context.
- **Set-up shared between requests.** When a program needs something made once, such as its
  configuration, the entry gains a second part. It doesn't keep state: that is `KeyValue`'s. It is still one shape,
  and it mirrors the browser host's `init`:

  ```nanyx fragment
  @entry
  def main = (
    init = { -> loadConfig() }        -- runs once, and may require Env
    handle = { config, req -> ... }   -- runs for each request
  )
  ```

  The host takes the handler alone until a program needs `init`. It isn't for connections: made once, one couldn't be
  replaced when it dies, nor used by two requests at once. Those are
  [borrowed](../standard-tools/hosts#keeping-a-connection-between-requests).
- **More of borrowed connections.** They are a prototype, which nanyx.postgres is the first to use. Still open:
  - the limits as `settings` of the host in the manifest, for whoever runs the server to choose;
  - in a component, which has no `Tcp` yet: a runtime that reuses an instance for one request after another could keep
    connections in the instance, behind the same two calls.
- **Streamed bodies.** A body is a `string`. Streaming wants a lazy body, such as a
  [lazy sequence](../deep-dives/lazy-sequences).
- **Serving more widely**: a server bound to other addresses than `localhost`.

Routing, middleware and templates are libraries, not part of the host: a router is a function from routes to a
handler, so it produces a `Request -> Response` ([Hosts are not frameworks](../deep-dives/hosts#hosts-are-not-frameworks)).

# Libraries for a host

A library for a kind of host depends on the host's interface package, never on the host
([Interface packages](../deep-dives/hosts#interface-packages)). What is still to come:

- **A terminal UI** needs raw keys, the terminal's size, cursor control and colour: a `Terminal` context, declared in
  `nanyx.cli`, which the console host provides and a browser host doesn't. The library is ordinary
  `[Terminal]` code, and a program whose host doesn't provide `Terminal` gets a compile error naming it at the
  library's call, as it does for `FileSystem`. A terminal's raw mode and size aren't in WASI, so the console host's
  `Terminal` would be built on imports the CLI's own runtime provides. A program using it then runs under
  `nanyx run`, but not under another WASI runtime, which is accurate: it needs that host.
- **Which hosts a library works with**, shown by the package index with nothing written by its author: a package's
  `api.json` lists the contexts it requires, and a host lists those it provides.

# What a host doesn't build in

A program can use only the contexts its host provides ([Hosts and contexts](../standard-tools/hosts#hosts-and-contexts)), and
a [host library](../standard-tools/hosts#host-libraries) is for a host's authors: a program can't call what requires
`HostRuntime` in it. So a program that wants Postgres under a host that doesn't provide it has no way to reach it. That
is by design: it is how a host guarantees what no part of a program touches. The aim is to make it rare without giving
the guarantee up, in two layers.

## Hosts provide primitives, and drivers are packages

A host provides a few low-level capabilities, and a client for Redis, Postgres or SMTP is an ordinary package written
in Nanyx on them. The first, `Tcp`, is built: the console host and the HTTP host provide it under `nanyx run`, and a
request's trace holds what each connection read ([Connecting over TCP](../standard-tools/hosts#connecting-over-tcp)). What is
still to come:

- **`Tcp` in a component**, on `wasi:sockets` ([#3479](https://github.com/nanyx-lang/nanyx/issues/3479)). Until then a
  component build of a program that requires it is `NYX0237`.
- **TLS in a component.** `tcp.secure` puts TLS over a connection under `nanyx run`, on .NET's `SslStream`; a
  component waits for `wasi:sockets` and then for `wasi:tls`, still a proposal, which upgrades a connection as
  `tcp.secure` does. Client certificates (mutual TLS) are not offered yet.

It costs each protocol a client written in Nanyx, and the hosts sockets and TLS, once.

**The first driver is Redis**: a `nanyx.redis` package over `Tcp`. Its protocol, RESP, is a few lines of text framing,
against Postgres's authentication, extended query protocol and type encodings, and a local Redis needs no TLS, so it
proves `Tcp` before TLS exists. It is useful straight away, as a cache or a store shared by a served program's requests.
Postgres followed, as [nanyx.postgres](https://github.com/nanyx-lang/postgres). Each is a context, `Redis` or `Postgres`,
that the package's `connect` provides over a connection kept between requests
([Keeping a connection between requests](../standard-tools/hosts#keeping-a-connection-between-requests)). What Postgres
still lacks:

- **A `query` that reads rows as a type**: SQL text with its parameters passed apart, never spliced in, and each row
  decoded by the row type's description, as `nanyx.json`'s decoders are. A linter package, not the compiler, checks a
  query's columns and parameters against the project's schema.
- **Transactions as a scoped context**: `transaction { ... }` supplies a `[Tx]` that commits when the block returns and
  rolls back when it fails, and a cursor in the transaction's scope can't leave it (NYX0233), as on
  [Contexts](../language-guide/contexts#types-in-a-scope).

## Host extensions, for what needs native code

What can't be written over primitives, such as a native library, the system's keychain or a GPU, would be a **host
extension**: a package that declares a context and implements it with foreign functions, as a host does. A program
names its extensions in its manifest beside its host,

```
host = (package = "nanyx.cli.host")
extensions = [(package = "acme.keychain")]
```

and the toolchain runs the host's `run` with each extension's `provide` around the entry, so the entry is given the
host's contexts and the extensions'. What a program may touch is still decided in one place, its manifest. The hard
part is the embedder's: `nanyx run` has to load an extension's native implementation, and a component build has to
import the extension's WIT. It waits for a case that can't be built on primitives.

# The test runner is a host

`nanyx test` runs the program under a test host, `nanyx.test.host`, which runs test functions instead of an `@entry`
([Test builds](../deep-dives/test-builds)). The same mechanism that lets production code run as a CLI or a web service
lets it run in a test with no IO. That's a useful check that the design is general enough. What is still open about
tests is on [Testing](./testing).

# Composing hosts

Real services often need more than one long-running activity, for example an HTTP server plus a background worker plus
a scheduled job. Because a host is a function that takes an entry, a composite host is a function that takes a record
of entries:

```nanyx fragment
@entry
def main = (http = handler, worker = processQueue, nightly = Schedule.daily(at = "02:00", cleanup))
```

The composite host runs each part under the right sub-host and coordinates startup and shutdown. The open question is
whether composition is a language-level concept, with every host composable, or something a dedicated `ServiceHost`
provides. .NET's Generic Host, with `IHostedService`, takes the second approach.

[Entry points](./entry-points) proposes how a host takes any number of entry points, each marked with an attribute the
host names, which would let one host run all three.

# Plan

1. **The browser host**: built. What it still lacks is on [Browser host](./browser-host#plan). The
   [demos](/demos) are its apps.
2. **The test host**: built ([Test builds](../deep-dives/test-builds)).
3. **The rest of [Serving HTTP](#serving-http).** The HTTP host's component root, exporting `wasi:http/handler`, is
   built ([#2239](https://github.com/nanyx-lang/nanyx/issues/2239)).
4. **`nanyx.redis` ([#3429](https://github.com/nanyx-lang/nanyx/issues/3429))**, on the `Tcp` context the hosts provide,
   as [What a host doesn't build in](#what-a-host-doesnt-build-in) plans: built, and
   [`examples/todo.api`](https://github.com/nanyx-lang/nanyx/tree/main/examples/todo.api) keeps its todos with it
   ([Connecting over TCP](../standard-tools/hosts#connecting-over-tcp)). TLS is built, as `tcp.secure`, and
   [nanyx.postgres](https://github.com/nanyx-lang/postgres) is a Postgres client over `Tcp`.

# Open questions

- **Host configuration typing.** The `settings` of the manifest's `host` are checked against the settings the host
  declares in its manifest, with their defaults: a misspelt key is an error, and so is a value of another kind than its
  default. Whether to check them against a record type the host exports, as Nanyx types are checked, is open
  ([#2746](https://github.com/nanyx-lang/nanyx/issues/2746)).
- **Composing hosts.** Language-level, or a dedicated host? See [Composing hosts](#composing-hosts).
- **Any number of entry points**, marked with one attribute, such as `@trigger`. A host can name an attribute for each
  part of one program already ([Naming its entry points](../standard-tools/hosts#naming-its-entry-points)). See
  [Entry points](./entry-points) ([#4341](https://github.com/nanyx-lang/nanyx/issues/4341)).
- **Loading a host extension's native code** under `nanyx run`, and its imports in a component. See
  [Host extensions](#host-extensions-for-what-needs-native-code).
