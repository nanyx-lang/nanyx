---
title: request
description: HTTP requests
order: 15.7
---

A `Request` is a record, in the HTTP interface package `nanyx.http` (see [client](./client)); the console host's
prelude brings it, and `Method`, into every module of a program. Make one with `Request.of`, and change the rest
with `with`:

```nanyx fragment
def request = Request.of(#get, "https://example.com/report") with (timeout = 5s)
```
# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

HTTP requests.

A [`Request`](#request) is a record: its [`Method`](#method), its URL, its headers, its body, as bytes, and how long
to wait for an answer. [`Request.of`](#requestof) makes one with no headers and no body, and `with` changes the
rest: `Request.of(#put, url) with (timeout = 5s)`. [`Request.withText`](#requestwithtext) gives it a body of text,
and [`Request.bodyText`](#requestbodytext) reads one. Send one with `client.send`, from `nanyx.http/client`.

## `Method`

```nanyx fragment
type Method = #get | #post | #put | #delete | #patch | #head | #options
```

What a request asks the server to do.

## `Request`

```nanyx fragment
type Request = (method: Method, url: string, headers: list((string, string)), body: array(UInt8), timeout: Time(int))
```

An HTTP request: what it asks (`method`) of which resource (`url`), with its headers, each a name
and a value, in the order they are sent, and its body, the bytes sent after them, which may be
text, CBOR or an image. [`Request.withText`](#requestwithtext) writes text into the body, as UTF-8, and
[`Request.bodyText`](#requestbodytext) reads it back. `timeout` is how long to wait for the answer before giving
up: `5s`.

## `Request.of`

```nanyx fragment
def Request.of: Method, string -> Request
```

A request asking `method` of `url`, with no headers and an empty body, that waits 30 seconds for
its answer.

## `Request.withText`

```nanyx fragment
def Request.withText: Request, string -> Request
```

`request` with the body `text`, in UTF-8: `Request.of(#post, url) \withText("{\"a\": 1}")`. It
sets no header: add a `Content-Type` that says what the text is.

## `Request.bodyText`

```nanyx fragment
def Request.bodyText: Request -> #some(string) | #invalidUtf8
```

The body of `request` as text, read as UTF-8, or `#invalidUtf8` when its bytes aren't UTF-8.

## `Request.path`

```nanyx fragment
def Request.path: Request -> string
```

The path `request`'s URL names, without its query or fragment: `/hello/ada` for
`http://localhost:3000/hello/ada?greeting=hi`, and `/` for a URL with no path.

## `Request.segments`

```nanyx fragment
def Request.segments: Request -> list(string)
```

The segments of the path `request`'s URL names (see [`Request.path`](#requestpath)): the path split at each
`/`, without the empty segment before the first, and each segment percent-decoded after the split,
so a `/` written `%2F` stays in its segment. `["todos", "17"]` for
`http://localhost:3000/todos/17?full=yes`, `["a b", "c/d"]` for `/a%20b/c%2Fd`, and `[]` for `/`. A
`/` at the path's end leaves an empty segment after it: `["todos", ""]` for `/todos/`.

A handler routes by matching the segments with string patterns, path first, then method:
`["todos", "{id:d}"]` matches `/todos/17` with `id` the `int` 17, and not `/todos/abc`.

<!-- End of the generated reference. -->
