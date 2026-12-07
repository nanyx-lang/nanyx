---
title: "Plan: Live coverage"
description: "Coverage gutters in VS Code, and re-running on each save the tests a change reaches"
order: 7.5
---

The goal is testing in the editor like NCrunch's. After each save, and once per save, not on each keystroke, the editor
re-runs the tests the change reaches. Each line is marked green when only passing tests ran it, and red when a failing
test ran it. The line a test failed at shows an X with the failure.

Built so far: [`nanyx test --coverage`](../standard-tools/command-line#coverage), which records which places of the
project's code each test runs and where a failing test failed ([Test coverage](../deep-dives/test-coverage)); and the
extension's [coverage marks](../standard-tools/vs-code-extension#coverage) and **Run with Coverage**, from any run of
the Testing view or live mode; and `nanyx test --impacted`, which runs only the tests a change reaches, from the
coverage the project keeps ([The store](../deep-dives/test-coverage#the-store)), which live mode runs for the whole
script or package on each save ([Live mode](../standard-tools/vs-code-extension#live-mode)).

# Decided

- **Both VS Code's coverage and decorations of the extension's own.** VS Code's coverage API knows only whether a line
  was covered, not by passing or by failing tests. So a "Coverage" run profile feeds it, for the Test Coverage view, its
  percentages and its filter by test. The extension also draws the green and red marks and the X from the same data, after
  any run, from the Test Explorer or live mode. The extension targets VS Code 1.106. The coverage API is 1.88, and
  per-test coverage (`loadDetailedCoverageForTest`) is 1.93.
- **A change reaches a test by definition, with a fallback to the module.**
  - A test is re-run when a function definition it ran changed or is gone.
  - It is re-run when a file it ran has a change to something other than a function definition: a type, a context, an
    instance, a top-level value, an import or the module's header. Such a change can alter what runs with no call
    changing, as an instance changes which code a call reaches.
  - A new test, and one with no coverage yet, always runs.
  - Every test runs when a manifest, a local dependency or the set of files changes.
- **The command line decides what a change reaches,** so that a terminal can do it too. It keeps each test's coverage in
  the project's `.nanyx/coverage`, beside its traces. Each point is stored by the definition it is in, the hash of that
  definition's text, and where in the text it is. So the lines of a test that wasn't re-run move with its definition. CI
  keeps none, as with traces.
- **Live mode runs one task per package** in place of one per file: `nanyx test --watch --coverage --impacted`. It
  supersedes running only a saved file's own tests.
- **A coverage run keeps traces,** as any test run does, since a point calls nothing outside the test.

# Plan

1. `nanyx test --coverage`: built ([Test coverage](../deep-dives/test-coverage)).
2. Measure what coverage costs: done (see [Speed](#speed)).
3. The extension's Coverage profile, its marks, the cross at the failing line, and `nanyx.testing.coverage`: built
   ([Coverage](../standard-tools/vs-code-extension#coverage)).
4. The store, `nanyx test --impacted`, and coverage carried across builds: built
   ([The store](../deep-dives/test-coverage#the-store)).
5. Live mode per package, with `--impacted`: built ([Live mode](../standard-tools/vs-code-extension#live-mode)).
6. Coverage of traces, and impacted replays (see below,
   [#3884](https://github.com/nanyx-lang/nanyx/issues/3884)).

# Traces

Tests are covered by their own runs. A trace of a test or of an HTTP request ([`nanyx traces`](../standard-tools/command-line#nanyx-traces)) is
another thing that can run code, and is how a request is covered.

- **Coverage of a trace.** `nanyx traces replay` in a coverage build gives the lines that request or test ran. The
  editor can then show what `GET /orders` touches with the same gutters. A replay reports the same `covered` and
  `failedAt` as `nanyx test --coverage` does, with the place a replay diverged as its `failedAt`.
- **Impacted replays.** On save, each trace whose last coverage touched a changed definition replays by itself, as an
  impacted test re-runs, showing its new values or where it now diverges.
- **The store keys what it covers by kind and name,** a test by its full name and a trace by its path, so that a trace's
  coverage is kept and compared as a test's is.

# Speed

Measured on 6 December 2026, with a release build of the compiler, on the examples' tests:

| Example | Tests | Points | Module, plain → with coverage | Running every test, plain / with coverage |
|---|---|---|---|---|
| stowage | 22 | 276 | 179.4 → 187.0 KB (+4%) | 154 / 121 ms |
| glowworm | 12 | 162 | 112.3 → 115.9 KB (+3%) | 388 / 368 ms |
| overdue | 16 | 242 | 159.8 → 164.6 KB (+3%) | 133 / 123 ms |
| lostping | 10 | 118 | 85.8 → 87.7 KB (+2%) | 61 / 69 ms |

The differences in running time are noise, and change sign from one run to the next. Counted in fuel, a loop that
branches on each of 3,000 elements does 6.5% more work with coverage, about seven units for each point it runs. So a
plain run from the Testing view records coverage by default.

From a save to the results of `nanyx test --watch` on stowage takes 4.1 to 4.75 s, with or without coverage. About
3.7 s pass before the run starts. Then Wasmtime compiles the module, 0.6 s, and the 22 tests run in about 20 ms. In
one process that has done it a few times, the same steps take about 2.3 s: reading the manifest 0.3 s, the check
1.3 s, the build 0.5 to 0.7 s, and compiling and running the tests 0.14 s. So the watch does about 1.5 s of work
on each save that a warm process wouldn't.

# Open questions

- **Keeping the compiler warm** ([#3885](https://github.com/nanyx-lang/nanyx/issues/3885)). First, `--watch` could keep what it doesn't need to do again between runs: the package
  store, the host's build and the checked dependencies. That should save about 1.5 s of the 4.4 s. Next, it could
  check only the modules that changed, since the check is 1.3 s of what is left. Running the tests from the language
  server, which checks the package already, would go further. That needs its own process for the tests, so that a
  test that runs away can't stop the server.

# Left for later

- LCOV output, for other tools.
- How many times a point ran, not only whether it did.
- The branches of `&&` and `||`, which are inside one point.
