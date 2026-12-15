---
title: "New templates"
description: "nanyx new --template: scaffolding a package that is ready to run, such as an HTTP API with its host, JSON and a request handler"
order: 3.5
---

`nanyx new` makes a console program today: a manifest with the console host and the official linter, and a
`src/main.nyx` that prints "Hello, World!". With `--host nanyx.http.host` it makes a server instead, whose `@entry`
answers `/` and `/hello/<name>`, and with `--host nanyx.browser.host` a counter in a web page ([`nanyx new`](../standard-tools/command-line#nanyx-new)). Anything more starts by
editing that: the [Simple HTTP Server](../walkthroughs/http-server) walkthrough, for one, has you add `nanyx.redis` and write
the handlers that keep state before the server does anything of its own. A template goes further: it scaffolds a whole
starting point, ready to run and to test.

```bash
nanyx new acme.todos --template http
cd todos
nanyx run      # serves on port 3000
nanyx test     # the template's tests pass
```

# What a template gives

A template makes a package that builds, runs, passes its tests and is formatted, from the moment it's made. For
`http`, that is:

- **A manifest** with `nanyx.http.host` as its host (`settings = (port = 3000)`), `nanyx.json` among its
  dependencies at the newest version the index has, the official linter, and a lockfile written by resolving them, as
  `nanyx install` would.
- **A request handler**, `src/main.nyx`: an `@entry` that routes over `Request.segments` with string patterns
  ([String patterns](../language-guide/string-patterns)), answering `GET /` with a JSON greeting and anything else with a
  404, written as the todo API example writes its routes: each route a `proc` block whose failures become error
  responses in one place.
- **A test**, `@test`, that sends the handler a request and checks the response, so `nanyx test` has something to run
  from the start.
- **The files every package wants**: a `.gitignore` that leaves out `.nanyx/`, and a short README saying how to run
  it, test it and where to read next.

The package's name runs through what the template writes: the manifest's `name`, the directory, and anything else that
names the package, such as the README's title.

# The first templates

| Template | What it makes |
|----------|---------------|
| `console` | Today's `nanyx new`: the console host, and an `@entry` that prints a greeting. The default. |
| `http` | An HTTP API, as above. |
| `library` | A package with no host, one `export module`, a function with a doc comment, and a test of it. |

Later ones, once the first are settled: `http-redis` (the `http` template with a `TodoStore`-style context backed by
`nanyx.redis`, and a test against its `fake.serve`), `cli` (arguments read with `nanyx.cli`), and a linter or a
host for those who write them.

# Open questions

- **Where templates come from.**
  - (a) Built into the compiler, so they work offline and move with the language.
  - (b) Packages: a template is a package from the index that declares itself one, as `dotnet new` installs template
    packages and `cargo generate` reads a repository.
  - (c) Both: the first templates built in, and packages later for anyone else's.

  (c) is the likely answer. It starts small and leaves room for others' templates, but whether templates written by
  others are wanted at all is open.
- **How `--template` and `--host` meet.** `--host` chooses the host, of the three the compiler ships that a program runs under, and writes the smallest `@entry` that fits it (`NewPackage.starters`). Does
  `--template http` replace it, or do both stay, with `--template` taking the host it names and `--host` an error
  beside a template that names one?
- **Choosing one when none is given.** Does `nanyx new` with no `--template` ask which one, when it runs in a
  terminal, or always make the console template? Asking is friendlier. Never asking keeps the command scriptable and
  the same everywhere.
- **Versions.** A template names its dependencies without versions, and `nanyx new` resolves them to the newest
  versions the index has, which needs the network. Offline, does it fall back to the versions the compiler ships, fail,
  or leave the dependency for `nanyx restore` to resolve?
- **Keeping templates working.** Every template is made, checked, formatted and tested in the compiler's tests, as the
  docs' examples are, so a change to the language that breaks one fails a test. A template that is a package from
  the index needs the same, in its own repository.
- **The editor.** A command in the VS Code extension, "Nanyx: New package from a template", that asks for the name and
  the template.

# Done when

Tracked in [#3554](https://github.com/nanyx-lang/nanyx/issues/3554). 
The questions above are settled here, and the work is filed in stages that are Ready, starting with `--template` and
the `console`, `http` and `library` templates built in.
