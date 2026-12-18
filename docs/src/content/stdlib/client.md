---
title: client
description: Making HTTP requests, through a context a host provides
order: 15.5
---

The HTTP client is `nanyx.http/client`, in the HTTP interface package, `nanyx.http`, which the compiler ships. Import
it under its own name, `import nanyx.http/client as client`, to call `client.get`, `client.post` and `client.send`.
Each requires `Http`, which the console host provides, and its prelude brings `Http`, `HttpError`, `Request`,
`Method` and `Response` into every module of a program. A script names the package with `::install nanyx.http`, and a
package lists it in its manifest's `dependencies` at the compiler's version. Any function that makes requests declares
`[Async, Http]` in its type, as a library's do, since a request waits for its answer: a library gets `Http`, and
`HttpError`, by importing `nanyx.http/client`, and `Async` by importing `nanyx/async`.

```nanyx fragment
::install nanyx.http

import nanyx.http/client as client

def status: [Async, Http] string -> string = { url ->
  match client.get(url)
    | #some(response) -> "{response.status}"
    | #timeout -> "no answer"
    | _ -> "unreachable"
}

println(status("https://example.com"))
```

A call waits until its answer comes, so it requires `Async`, which the console and HTTP hosts provide. While it
waits, only its instance does: the HTTP host answers other requests meanwhile.

Each call gives the response, or why there was none as an `HttpError`:

```nanyx fragment
match client.post("https://example.com/notes", "Buy milk")
  | #some(response) -> println("{response.status}: {response.body}")
  | #timeout -> println("No answer in time")
  | #connectionFailed(why) -> println("Couldn't connect: {why}")
  | _ -> println("The request failed")
```

`client.send` takes a whole [`Request`](./request), for another method, headers or a timeout of its own:

```nanyx fragment
def request = Request.of(#put, "https://example.com/notes/1") with (headers = [("Content-Type", "text/plain")])

match client.send(request with (body = "Buy eggs"))
  | #some(response) -> println(response.status)
  | _ -> println("The request failed")
```
# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Making HTTP requests, through a context a host provides.

Code that makes requests declares `[Async, Http]` and calls [`get`](#get), [`post`](#post) or [`send`](#send), which
go through whichever `Http` instance its caller supplies. Each waits for the response, and gives
it, or why there was none as an [`HttpError`](#httperror). The console host (`nanyx.cli.host`) supplies `Http`
to the program's entry point; a host that doesn't provide it guarantees that nothing in the
program reaches the network. Import the module as `import nanyx.http/client as client` to call
`client.get`, `client.post` and `client.send` by those names; a library depends on `nanyx.http`
and imports it the same way.

## `HttpError`

```nanyx fragment
type HttpError = #timeout | #connectionFailed(string) | #invalidUrl | #cancelled | #other(string)
```

Why a request had no response: none came in the request's `timeout`, the server couldn't be
reached (with what the system said), the URL isn't an absolute `http` or `https` one, the task it
was made in was cancelled, as a task `race` lost is, or another reason, described.

## `Http`

```nanyx fragment
context Http = (
  sendRequest: [Async] Request -> #some(Response) | HttpError
)
```

Outbound HTTP, which a host supplies. Its member is what a host implements; code calls
[`get`](#get), [`post`](#post) and [`send`](#send), which are written on it.

- `sendRequest`: Sends `request`, waiting for its response. Only the instance that sends it waits.

## `send`

```nanyx fragment
def send: [Async, Http] Request -> #some(Response) | HttpError
```

Sends `request`, and gives its response.

## `get`

```nanyx fragment
def get: [Async, Http] string -> #some(Response) | HttpError
```

Gets `url`, and gives the response.

## `post`

```nanyx fragment
def post: [Async, Http] string, string -> #some(Response) | HttpError
```

Posts the text `body` to `url`, in UTF-8, and gives the response. To post bytes, or to set
headers, make the request and [`send`](#send) it.

<!-- End of the generated reference. -->
