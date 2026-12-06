---
title: "Proposal: Testing"
description: "Writing tests with @test and assert, and running them with nanyx test"
order: 7
---

Writing tests, asserting, test files and test packages, `@test(#io)`, `@test(#crashes)`, tests from a table
(`@test(#cases(rows))`), `nanyx test` and the editor's test explorer are built: see [`@test`](../tour/attributes#test),
[Tests from a table](../tour/attributes#tests-from-a-table), [Test files](../tour/packages#test-files),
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

Settled with the maintainer on 6 December 2026:

- **A test file sees only what a module exports.** A file selected by `tests`, or a test package, reaches no private
  definition of the modules it imports, and nothing marks a module open to its tests. A test that needs a private
  definition sits beside it, in the same module.
- **Where tests go is a matter of style, with a rule of thumb.** Tests beside the code they test are fine for scripts and
  small programs. In a library or a larger program they are poor style: its tests belong in test files or a test
  package, where they check what its users can see ([Test files](../tour/packages#test-files)).

Settled with the maintainer on 6 December 2026, for tests in doc comments:

- **A block fenced ```` ```nanyx test ```` in a doc comment is a test** of the package's test build, its code what a
  `@test` def's block would be. It sees only what its module exports, as a test file does, takes `@test`'s arguments
  after `test`, and is named by what its comment documents, `` random.between.`example 1` ``. Built: see
  [Tests in doc comments](../tour/attributes#tests-in-doc-comments) and
  [Test builds](../deep-dives/test-builds#tests-in-doc-comments).
- **Every example in a doc comment is a test or a fragment.** ```` ```nanyx fragment ```` stays a sample that isn't run,
  and a plain ```` ```nanyx ```` block in a doc comment is warned about, by `stdlib-docs` and the linter.
- **An example a library bug breaks is skipped, not marked to crash:** ```` ```nanyx test skip=#<issue> ````, as the
  docs pages' blocks are, so that it runs again once the issue is fixed and the skip removed.
- **The standard library and the shipped packages are checked:** their factual examples in prose become test blocks,
  and CI runs them all.

# What is left

- **Tests in doc comments, the rest of the plan:**
  1. The warning for a plain ```` ```nanyx ```` block in a doc comment, and the docs site showing test blocks as checked:
     built ([`unmarkedDocExamples`](../standard-tools/official-linter#example-in-a-doc-comment-neither-a-test-nor-a-fragment)).
  2. `nanyx test --stdlib`, which runs the standard library's doc tests, and a test that runs them and the shipped
     packages' in CI: built ([`nanyx test`](../standard-tools/command-line#nanyx-test)).
  3. The formatter formatting the code in doc comments' blocks: built
     ([Examples in doc comments](../standard-tools/formatter#examples-in-doc-comments)).
  4. The standard library's and the shipped packages' examples written as test blocks, module by module.
  5. A skipped block listed as skipped, with its issue, rather than left out.
  6. A script's doc tests, and an editor showing a doc test's errors in the doc comment as it shows a test's.
  7. Later, and only when the maintainer agrees: test blocks on the docs site's hand-written pages.

- **A generated fake.** `NYX0312`, a test that requires a context the test host doesn't provide, could offer a fix that
  loads a fake of the missing context with `use`, each of its members a function that crashes until the test fills it
  in ([#2932](https://github.com/nanyx-lang/nanyx/issues/2932)).
- **`@test(#io)` under another host.** It gives the console host's contexts, which a program under the HTTP host, whose
  prelude has no `Env` or `FileSystem`, can't name, so such a test is `NYX0312` for now.
- **Live mode and the importing modules' tests.** Live mode re-runs a saved file's tests, but not the tests of the
  modules that import it. [Live coverage](./live-coverage) plans to re-run every test whose coverage a change reaches.

# Tests from a table

Built in [#3597](https://github.com/nanyx-lang/nanyx/issues/3597): see
[Tests from a table](../tour/attributes#tests-from-a-table). Decided with the maintainer on 2 December 2026: the rows
are a list of records, each row is a test of its own, named by its number with its values beside it, one report line
per row, and no generated rows yet.

What was open, and how the first version settles it:

- **`#cases` with `#io` and `#crashes`.** They combine in one tuple, `@test(#io, #cases(rows))`, in any order, and
  each row runs with the real contexts or expects the crash, as any test so marked does. A row is a test like any other.
- **Rows the editor can list.** The rows must be written out, in the attribute or as the value of a def of the same
  module, so that `nanyx test --list` and the editor know them from a check, without running anything. Rows a function
  builds, and rows from another module, are `NYX0013` for now; allowing them would need the runner to ask the build
  for its rows, and the editor to list them only after a run.
- **Numbered from 1,** as a table's rows are counted, so `[2]` is the second row.

# Left for later

These fit the design but are not part of the first version:

- **Property-based testing.** A library, with a context that generates values, rather than a language feature. It
  could feed `#cases` from a generator.
- **Snapshot tests**, which compare a value's printed form with one stored in a file.
- **Virtual time.** The test host providing an `Async`, in place of the real one every test has now, and a `Clock` whose `sleep` advances at once, with tasks run in a
  fixed order, so tests of `sleep`, `race` and timeouts run instantly and the same way every time.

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
| 7. Tests from a table, `@test(#cases(rows))`: built ([Tests from a table](../tour/attributes#tests-from-a-table)) | [#3597](https://github.com/nanyx-lang/nanyx/issues/3597) |

# Open questions

- **Dots in test names.** A name in backticks cannot hold a dot, because dots separate the parts of a qualified name, so a test cannot be called `` `parses 1.5` ``. Is that worth lifting for tests?
