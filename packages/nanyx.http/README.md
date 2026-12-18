# nanyx.http

The HTTP interface for [Nanyx](https://github.com/nanyx-lang/nanyx): an HTTP client, through the `Http` context a host
provides, and the request and response types that clients and servers share.

| Module | What it has |
| --- | --- |
| `nanyx.http/client` | `get`, `post` and `send`, the `Http` context and `HttpError`. |
| `nanyx.http/request` | `Request` and `Method`. |
| `nanyx.http/response` | `Response`. |
| `nanyx.http/wire` | How requests and responses are written as text, for hosts. |

The compiler ships this package, at its own version. The console host provides `Http` to a program's entry point; a
host that doesn't guarantees that nothing in the program reaches the network. Serving HTTP is the HTTP host's,
[`nanyx.http.host`](../nanyx.http.host).

## Install

```bash
nanyx install nanyx.http
```

A script names it in an `::install nanyx.http` line.

## Use

```nanyx
import nanyx.http/client as client

match client.get("https://example.com")
  | #some(response) -> println("{response.status}: {Response.bodyText(response) ?? ""}")
  | #timeout -> println("No answer in time")
  | _ -> println("The request failed")
```

A function that makes requests declares `[Async, Http]` in its type.

## Documentation

[client](https://nanyx.dev/docs/stdlib/client), [request](https://nanyx.dev/docs/stdlib/request) and
[response](https://nanyx.dev/docs/stdlib/response) in the standard library reference.
