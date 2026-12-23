# nanyx.browser.host

The browser host for [Nanyx](https://github.com/nanyx-lang/nanyx): it runs an app in a web page, as Elm does. A program
marks a def with each of `@model`, the model it starts with, `@update`, which gives the next model from a model and a
message, and `@view`, which draws a model with [`nanyx.html`](https://nanyx.dev/docs/stdlib/html).

```nanyx fragment
@model
def start = 0

@update
def update: int, Msg -> int = { count, msg ->
  match msg
    | #increment -> count + 1
}

@view
def view: int -> Html(Msg) = { count -> button([onClick(#increment)]) { text("{count}") } }
```

`nanyx new acme.counter --host nanyx.browser.host` starts one, and `nanyx run` serves it on port 3000 (the host's
`port` setting), building it again and reloading the page when a source file changes.

Its views are styled with stylesheets in the package's `static/` directory, which `nanyx build` copies beside the page:
the `title` setting titles the page and `stylesheets` names the ones it links, as
`settings = (title = "Counter", stylesheets = ["counter.css"])`. `nanyx run` restyles the page when one changes.

`nanyx build` writes the module and the page that runs it, `index.html` and its scripts, into `out/`. Serve it
cross-origin isolated, with `Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Embedder-Policy: require-corp`.

The compiler ships this package, and it builds with that compiler only (`nanyx = "=<version>"`), since a host uses the
compiler's internals. A package names it as its host with `host = (package = "nanyx.browser.host")`.

## Documentation

[The browser host](https://nanyx.dev/docs/standard-tools/hosts#the-browser-host) on the Hosts page.
