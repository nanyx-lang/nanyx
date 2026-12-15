# Nanyx

Nanyx is a statically typed, general-purpose functional programming language. Its types are inferred, its data is
immutable, and a function's type says what it needs from the outside world. It compiles to WebAssembly and runs under a
host, such as a console program, an HTTP server or an app in a web page.

```nanyx
type Payment =
  | #card(brand: string, last4: string)
  | #invoice(reference: string, days: int)
  | #unpaid

def describe: Payment -> string = {
  | #card(brand, last4) -> "{brand} ending {last4}"
  | #invoice(reference, days) -> "invoice {reference}, due in {days} days"
  | #unpaid -> "unpaid"
}

def orders = [
  (id = 1, total = 40.0, payment = #card(brand = "Visa", last4 = "4242"))
  (id = 2, total = 15.5, payment = #invoice(reference = "A-17", days = 30))
  (id = 3, total = 9.75, payment = #unpaid)
]

for orders | order -> println("Order {order.id}: {order.total}, {describe(order.payment)}")
-- Order 1: 40.0, Visa ending 4242
-- Order 2: 15.5, invoice A-17, due in 30 days
-- Order 3: 9.75, unpaid
```

The orders are records that need no declaration, `Payment` is a union of tags, and the match must cover every tag.
Only `describe` has a type written out, and it didn't need one.

A function that reaches the outside world says so in its type, as a context. Whoever calls it decides what that
context is, so a test can hand it a fake:

```nanyx
context Mailer = (send: (to: string, body: string) -> ())

def notifyShipped: [Mailer] list(string) -> () = { customers ->
  for customers | customer -> send(to = customer, body = "Your order has shipped")
}

use Mailer(send = { m -> println("Sending to {m.to}") }) in notifyShipped(["ann@example.com"])

use Mailer(send = { m -> println("In a test: {m.to}") }) in notifyShipped(["bo@example.com"])

-- Sending to ann@example.com
-- In a test: bo@example.com
```

## Why Nanyx

- **Correct without ceremony.** Types are inferred, records are structural and tag unions are matched exhaustively, so
  you write few annotations and the compiler still finds the mistakes. There is no null and no exception for an
  ordinary failure.
- **Effects you can see.** [Contexts][contexts] list what a function needs, such as a console, a clock or a database,
  in its type. The same mechanism supplies typeclass-style constraints, and a [scoped context][memory] can't outlive
  the scope that provides it.
- **Immutable, without the copying.** Values never change under you, but memory is [reference counted][refcount] and
  reused in place when nothing else holds it, and [scoped mutation][memory] lets an algorithm update cells and
  collections where it needs to.
- **Bugs you can replay.** A run can be [recorded][recording] and replayed exactly. Each test, and each request a
  server answers, keeps a [trace][traces] that the editor shows and that can be replayed against code you've changed.
  `nanyx run --debug`, and the VS Code extension, give you a [debugger][debugger].
- **Unfinished programs still run.** A type error doesn't stop `nanyx run`: the program runs until it reaches the code
  with the error. `--release` refuses any error.
- **WebAssembly and hosts.** A program runs under a [host][hosts] that gives it the outside world. The compiler ships a
  console host, an HTTP host and a browser host, and you can write your own.

## Getting started

Install the compiler, `nanyx`. On Windows, use [Scoop](https://scoop.sh):

```powershell
scoop bucket add nanyx https://github.com/nanyx-lang/scoop-nanyx
scoop install nanyx
```

On macOS and Linux, use [Homebrew](https://brew.sh):

```bash
brew install nanyx-lang/nanyx/nanyx
```

Or download the archive for your platform from the [releases page](https://github.com/nanyx-lang/nanyx/releases),
unpack it and put `nanyx` on your `PATH`. Each release is self-contained. If you use VS Code, the **Nanyx** extension (`nanyx.nanyx`) can download the compiler for you.
[Installation][install] has the details.

Make a package and run it:

```bash
nanyx new acme.hello
cd hello
nanyx run       # Hello, World!
nanyx test
```

`nanyx new acme.api --host nanyx.http.host` makes an HTTP server instead. Then take the [tour][tour], or see the
[command line][cli] for the rest of what `nanyx` does.

## Status

Nanyx is in a closed alpha. Releases come often, and a release may change the language in ways that break programs.
There are no deprecation periods.

- **The language.** The core design is settling: types, records, tags, pattern matching, contexts, workflows and scoped
  mutation are all built. Smaller features are still added and changed; the [Work in progress][wip] section says what
  is being designed.
- **The compiler and runtime.** Everything the docs describe outside Work in progress compiles and runs: the site's
  examples are compiled and run by the compiler's tests.
- **The standard library.** The prelude, collections, strings, numbers, time, JSON, regular expressions and more, with a
  [reference][stdlib] generated from the library's doc comments. Packages for the file system, HTTP, HTML views and
  command-line arguments ship with the compiler, with hosts for console programs, HTTP servers and browser apps.
- **Tools.** Windows, macOS and Linux builds; a formatter, linter, test runner, package manager and package index; a
  VS Code extension with a language server, debugger and test explorer, and a [Zed][zed] extension with the language
  server and a Tree-sitter grammar.
- **Production use.** Not yet. There is no stability promise, and performance work is ongoing.

The [changelog][changelog] lists what each release changed.

## Learn more

- [The documentation][docs], starting with the [tour][tour]
- [Principles][principles], and why there is [no overloading][overloading], [no currying][currying] and
  [no `string | int`][unions]
- [Deep dives][deepdives] into how the compiler and runtime work
- [`examples/`](examples) in this repository, for longer programs

## Working on the language

Contributions, bug reports and documentation fixes are welcome. Before changing anything, read
[AGENTS.md](AGENTS.md): it says where code goes, how tests and docs are kept, and how releases work, for people and
agents alike.

| Path | Contents |
|---|---|
| `compiler/` | The compiler: an F# parser, type checker and WebAssembly backend, the C# command-line tool (`nanyx`), the language server, and the runtime, which embeds Wasmtime |
| `stdlib/` | The standard library, written in Nanyx |
| `packages/` | The packages the compiler ships, such as the hosts and `nanyx.http` |
| `docs/` | The documentation site, built with Astro |
| `examples/` | Example programs and packages |
| `extension/` | The VS Code extension |
| `editors/zed/` | The Zed extension |
| `tree-sitter-nanyx/` | The Tree-sitter grammar, which the Zed extension colours code with |

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and [Node.js](https://nodejs.org) for
the docs site and the extension. From `compiler/`:

```bash
dotnet build Nyx.Compiler.slnx
dotnet test Nyx.Compiler.slnx
dotnet run --project Nanyx.Compiler.Cli/NanyxCompiler.Cli.csproj -- run hello.nyx
```

[`compiler/README.md`](compiler/README.md) covers building and testing, [docs/README.md](docs/README.md) the docs
site, and the extension's own README the extension. CI runs on `main` after a merge, not on pull requests, so run the
tests before you merge. A change to `<Version>` in `compiler/Directory.Build.props` is a release
([Releases][releases]).

[docs]: https://nanyx.dev/docs
[tour]: https://nanyx.dev/docs/tour/variables
[install]: https://nanyx.dev/docs/getting-started/installation
[zed]: https://nanyx.dev/docs/standard-tools/zed
[cli]: https://nanyx.dev/docs/standard-tools/command-line
[contexts]: https://nanyx.dev/docs/advanced/contexts
[memory]: https://nanyx.dev/docs/advanced/memory
[refcount]: https://nanyx.dev/docs/deep-dives/reference-counting
[recording]: https://nanyx.dev/docs/standard-tools/recording
[traces]: https://nanyx.dev/docs/standard-tools/command-line#nanyx-traces
[debugger]: https://nanyx.dev/docs/standard-tools/debugger
[hosts]: https://nanyx.dev/docs/standard-tools/hosts
[stdlib]: https://nanyx.dev/docs/stdlib/standard-library
[changelog]: https://nanyx.dev/docs/meta/changelog
[wip]: https://nanyx.dev/docs/work-in-progress/workstreams
[deepdives]: https://nanyx.dev/docs/deep-dives/compilation
[releases]: https://nanyx.dev/docs/deep-dives/releases
[principles]: https://nanyx.dev/docs/meta/principles
[overloading]: https://nanyx.dev/docs/coming-from-other-languages/overloading
[currying]: https://nanyx.dev/docs/coming-from-other-languages/currying
[unions]: https://nanyx.dev/docs/coming-from-other-languages/arbitrary-unions
