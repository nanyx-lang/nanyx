---
title: "Proposal: Testing"
description: "Writing tests with @test and assert, and running them with nanyx test"
order: 7
---

Writing tests, asserting, test files and test packages, `@test(#io)`, `@test(#crashes)`, `nanyx test` and the editor's
test explorer are built: see [`@test`](../tour/attributes#test), [Test files](../tour/packages#test-files),
[`assert`](../stdlib/console#assert), [`nanyx test`](../standard-tools/command-line#nanyx-test),
[Testing](../standard-tools/vs-code-extension#testing) in the VS Code extension, and
[Test builds](../deep-dives/test-builds). This page keeps the decisions behind them and what is still open.

# Decided

Settled with the maintainer on 26 November 2026 ([#2936](https://github.com/nanyx-lang/nanyx/issues/2936)):

- **Crash boundaries aren't a prerequisite.** The runtime runs each test in a fresh instance, as it answers each
  request in one for the HTTP host ([Test builds](../deep-dives/test-builds#the-runner)). The language-level `isolate` on
  [Concurrency and crash boundaries](./concurrency-and-crash-boundaries#isolate-a-crash-boundary-as-a-value) waits for
  a use the runner can't cover.
- **The test host is a shipped package,** `nanyx.test.host`, beside the console and HTTP hosts. Its root imports the
  runtime's `nanyx:test`, as the HTTP host's imports `nanyx:serve`, to learn which test to run.
- **What it needs first is crash reports as data:** a crash's message, place and stack.
- **The test host provides `Async`, `Console` and `Random` only.** Its `Async` waits on a real clock; virtual time,
  below, would replace it.
- **`assert` checks in release builds too, and takes no message.** It is built in, like `dbg`, because only the
  compiler has what its message needs: the source text of the expression, and a printer for the type of each value in
  it. That is why there is no `assertEqual` or `assertContains`: `assert(xs \contains(3))` already prints `xs`.

# What is left

- **A generated fake.** `NYX0312`, a test that requires a context the test host doesn't provide, could offer a fix that
  loads a fake of the missing context with `use`, each of its members a function that crashes until the test fills it
  in ([#2932](https://github.com/nanyx-lang/nanyx/issues/2932)).
- **`@test(#io)` under another host.** It gives the console host's contexts, which a program under the HTTP host, whose
  prelude has no `Env` or `FileSystem`, can't name, so such a test is `NYX0312` for now.
- **Live mode and the importing modules' tests.** Live mode re-runs a saved file's tests, but not the tests of the
  modules that import it: knowing them needs the package's imports, which `nanyx test --list` doesn't give.

# Tests from a table

Planned in [#3597](https://github.com/nanyx-lang/nanyx/issues/3597). A test that checks one function against many inputs
is written today as a loop that prints a line per row. `@test(#cases(rows))` runs the test once per row instead, and
reports each row as a test of its own:

```
def tests = [
  | input    | expected |
  | "+ 2 x"  | 5.0      |
  | "42"     | 42.0     |
]

@test(#cases(tests))
def `polish notation` = { (input, expected) ->
  assert(polishFunctional(input) == #some(expected))
}
```

Decided with the maintainer on 2 December 2026:

- **The rows are a list of records,** a def's name or a list written in the attribute, so a
  [table literal](../getting-started/basics#table-literals) is one as it is. The test takes one parameter, the record a
  row is, and takes it apart by field name. A row type that doesn't fit is a type error at `#cases`.
- **Each row is a test.** It runs in its own instance, passes or fails on its own, and keeps its own trace.
- **A row is named by its index,** `polish notation [2]`, with its values shown beside the name: after it in
  `nanyx test`'s report, and as the description of the row's item in VS Code's Testing view, which shows it greyed
  beside the label `[2]`. A failure shows the row's values with the `assert` message.
- **One line per row** in the report, however many rows there are.
- **No generated rows yet.** Property-based testing, below, is left for later.

Open: whether `#cases` combines with `#io` and `#crashes` in one attribute, and how.

# Left for later

These fit the design but are not part of the first version:

- **Property-based testing.** A library, with a context that generates values, rather than a language feature. It
  could feed `#cases` from a generator.
- **Snapshot tests**, which compare a value's printed form with one stored in a file.
- **Virtual time.** The test host providing an `Async`, in place of the real one every test has now, and a `Clock` whose `sleep` advances at once, with tasks run in a
  fixed order, so tests of `sleep`, `race` and timeouts run instantly and the same way every time.
- **Docs as tests.** Running the code blocks in docs as tests. The compiler's own tests already run the docs' ([compilation](../deep-dives/compilation#docs-examples)); `nanyx test` could do the same for a package's.

# Prior art

- **Rust**: `#[test]` functions beside the code in `#[cfg(test)]` modules, `cargo test`, and `assert!` that panics anywhere.
- **Zig**: `test` blocks beside the code, compiled only by `zig test`.
- **Go**: `go test`, with tests in `_test.go` files in the same package.
- **pytest** and **Elixir's ExUnit**: a plain `assert` whose failure message shows the values in the expression, so no family of `assertEqual` functions is needed. Groovy and Kotlin call this "power assert".
- **Roc**: `expect`, built into the language, and `roc test`.
- **F#** and **Kotlin**: tests named with sentences in backticks, ``` ``adds two points`` ``` and `` `adds two points` ``.

# Plan

| Stage | Issue |
|---|---|
| 1. Crash reports as data: message, span and stack: built ([Crash stacks](../deep-dives/crash-stacks#the-crash-report)) | [#2933](https://github.com/nanyx-lang/nanyx/issues/2933) |
| 2. `assert`: built ([`assert`](../stdlib/console#assert)) | [#2934](https://github.com/nanyx-lang/nanyx/issues/2934) |
| 3. `@test` and test builds: built ([Test builds](../deep-dives/test-builds)) | [#2930](https://github.com/nanyx-lang/nanyx/issues/2930) |
| 4. `nanyx test`, `nanyx.test.host` and `nanyx:test`: built ([Test builds](../deep-dives/test-builds)) | [#2931](https://github.com/nanyx-lang/nanyx/issues/2931) |
| 4a. Defer a type error in an imported module: built ([Test builds](../deep-dives/test-builds#running-one)) | [#2967](https://github.com/nanyx-lang/nanyx/issues/2967) |
| 5. A context the test host lacks, and `@test(#io)`: built ([`@test`](../tour/attributes#test)) | [#2935](https://github.com/nanyx-lang/nanyx/issues/2935) |
| 6. Virtual time, editors, `@test(#crashes)` and later items: editors and `@test(#crashes)` built | [#2932](https://github.com/nanyx-lang/nanyx/issues/2932) |
| 7. Tests from a table, `@test(#cases(rows))` | [#3597](https://github.com/nanyx-lang/nanyx/issues/3597) |

# Open questions

- **Dots in test names.** A name in backticks cannot hold a dot, because dots separate the parts of a qualified name, so a test cannot be called `` `parses 1.5` ``. Is that worth lifting for tests?
- **Private definitions in test files.** Should a file selected by `tests` be able to reach the private definitions of a module it names, as Go's tests in the same package can?
