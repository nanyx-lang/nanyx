---
title: "Plan: Live coverage"
description: "Coverage gutters in VS Code, and re-running on each save the tests a change reaches"
order: 7.5
---

The goal is testing in the editor like NCrunch's. After each save, and once per save, not on each keystroke, the editor
re-runs the tests the change reaches. Each line is marked green when only passing tests ran it, and red when a failing
test ran it. The line a test failed at shows an X with the failure.

Built so far: [`nanyx test --coverage`](../standard-tools/command-line#coverage), which records which places of the
project's code each test runs and where a failing test failed ([Test coverage](../deep-dives/test-coverage)).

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
2. Measure what coverage costs a run of the examples' tests, and how long it takes from a save to the gutters, before
   anything is optimised.
3. The extension: the Coverage profile, the gutters, the X at the failing line, and a setting to turn them off.
4. The store, `nanyx test --impacted`, and coverage carried across builds.
5. Live mode per package, with `--impacted`.
6. Coverage of traces, and impacted replays (see below). An issue is filed for it once step 4 settles the store's
   format.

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

# Open questions

- **Whether a plain Run collects coverage.** That depends on what it costs, which step 2 measures. It is for the
  maintainer to decide with those numbers.
- **Keeping the compiler warm.** A watch keeps its process across saves but checks and builds each time. Reusing the
  checked modules between runs, or running tests from the language server, which checks the package already, would
  shorten a save's round trip.

# Left for later

- LCOV output, for other tools.
- How many times a point ran, not only whether it did.
- The branches of `&&` and `||`, which are inside one point.
