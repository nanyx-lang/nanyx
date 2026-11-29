# nanyx.http.host

The HTTP host for [Nanyx](https://github.com/nanyx-lang/nanyx): it serves a program whose `@entry` takes a `Request` and
gives a `Response`, answering each request on the port its settings name. Its prelude brings in `Request`, `Response`
and the `Http` client, so a handler can make requests of its own.

The compiler ships this package, and it builds with that compiler only (`nanyx = "=<version>"`), since a host uses the
compiler's internals. It also builds a program as a WebAssembly component, for the `wasi:http` service world.

## Use

Name it in the manifest in place of the console host, with the port to serve on:

```nanyx
(
  package = (name = "my_server", version = "0.1.0", sources = ["src/**/*.nyx"])
  host = (package = "nanyx.http.host", version = "<the compiler's version>", settings = (port = 3000))
)
```

```nanyx
module main

@entry
def main: Request -> Response = { request ->
  Response.text(200, "Hello from {Request.path(request)}")
}
```

`nanyx run` serves it until stopped.

## Documentation

[The HTTP host](https://nanyx.dev/docs/advanced/hosts#the-http-host) on the Hosts page, and the
[HTTP server](https://nanyx.dev/docs/cookbook/http-server) cookbook recipe.
