---
title: "Test coverage"
description: "How nanyx test --coverage records which places of a project's code each test runs"
order: 23.1
---

[`nanyx test --coverage`](../standard-tools/command-line#nanyx-test) records which places of the project's own files
each test runs: its coverage points. The text report ends with how many of each file's points the tests ran between
them. The JSON report lists every point and gives, for each test, those it ran, and where a failing test failed, so
that an editor can mark each line by the tests that ran it.

# Coverage points

A point is a place a test may run (`Coverage.fs`):

- each statement of a block, except a local function's `def`, whose body has points of its own;
- each arm of a `match`, and each branch of an `if`;
- each function's body: a lambda's, a top-level def's or a local one's.

A body that is a block has no point of its own, since its statements have them. A point is where its node is
written, its span. A line that no point's span covers, such as a type declaration or a comment, has nothing to run.
A line that several points' spans cover is run by the innermost point, the one with the smallest span. So an arm that
didn't run, inside a statement that did, is a line that didn't run.

Only the project's own files have points (`WasmOptions.CoverageIn`, the files `nanyx test` gives it, as
`--show-values` gives its files, see [Debug probes](./debug-probes#dbg)). The standard library's and the packages'
code is compiled as it always is. So is what the compiler made up: a node with no file, and a definition whose own
name starts `__`, such as a derived instance's. A definition is known by its one name, `tested/geometry:__tests`, or
after its module where it is still named so, so the check reads the name after its module (`MadeUpNames.isMadeUp`).

# The build

Before the program is lowered, after it is type-checked, `Coverage.wrap` numbers the points from 0 in the order its
walk meets them and puts a call of `CoverageSyntax.covered`, `__covered`, a name no code can write, at each one. For a
block's statement, the call is a statement of its own, `__covered(3)`, put before the statement and before the
attribute lines it has, since an attribute applies to the statement after it. For an arm, a branch or a body, the call
is around the expression, `__covered(3, body)`. The walk leaves a local function's `def` alone, since the lowering reads
functions written one after another together. It leaves a workflow's bind and return alone as well. One node in two
places, as an `assert` has for a value its message shows, which the backend evaluates once, is one point, numbered once
by its span. It wraps before `ShownValues.wrap` does, so that the numbers are the same whether or not a replay shows
values.

The lowering makes each call a probe of the kind `Covered` (`CoreIrProbes.covered`), before the expression it is
around, which stays in tail position. Unlike the debugger's probes, it calls nothing. `CoverageMarks` writes it as a
store of 1 to the point's byte in the module's coverage block, at the address a global holds, then sets the last point
that ran:

```wat
global.get $__nanyx_coverage
i32.const 1
i32.store8 offset=3
i32.const 3
global.set $__nanyx_last_point
```

The coverage block is a byte for each point, one more than the highest number any function records
(`ModuleFacts.CoveragePoints`). It sits after the module's static data and below its heap, where nothing else writes, so
it starts zeroed in each instance. The module exports its address, its size and the last point as `nanyx_coverage`,
`nanyx_coverage_size` and `nanyx_last_point`. A module built without points has none of them. Neither does any build
but `nanyx test --coverage`'s, so a program, a page and a component are as they were. A point is a flag, not a count:
a constant store needs no load, and an editor asks only whether a line ran.

# The run

The test build is the one `nanyx test` always makes ([Test builds](./test-builds)), with the points added. It exports
its start function, so that the runner instantiates each test's instance first and calls the test after. Otherwise the
test would run inside the instantiation, and a test that trapped there would leave no instance to read. Once the test
ends, whether it passed, crashed, trapped or ran out of time, `WasmTester` reads the block's bytes and the last point
from the instance (`TestRun.Coverage`). A point makes no call outside the test, so a test's trace holds the same calls
with coverage as without, and is kept as it is.

`nanyx test` lists the points (`CodeGen.coveragePoints`), with the walk `wrap` makes, and adds the points of each
function the build left out because nothing calls it, from the files as written (`Coverage.withSource`), as
`ShownValues.withSource` adds such functions. Those points can never run, and are reported as not run. Each point is
written by its file and its place in that file's list, sorted by where it starts, so a test's `covered` names a file's
points by those numbers.

A failing test's `failedAt` is where it failed:

1. the place it crashed in, as an `assert` does, when that place is in a project file;
2. otherwise, the innermost frame of its stack in a project file, at the start of its line, as for a trap in a function
   the test called;
3. otherwise, the last point it ran, as for a test that ran out of time.

# The store

A run with `--coverage` keeps what each test ran in the project's `.nanyx/coverage/coverage.json`, beside its traces,
with a `.gitignore` that keeps it out of git (`CoverageStore` in the runtime). A run in CI, where the `CI` environment
variable is `true`, keeps none, nor does a run of the standard library's tests or a replay. Each entry is keyed by
what ran, its kind and its name, `test` and a test's full name, so that a trace's replay can be kept beside the tests
later.

A point is kept by the top-level item it is in, not by its line, so that it is found again however the code around
the item moves (`CoverageStore.fileOf`):

- **The item's key**, from its kind and name and how many of that kind and name came before it in the file:
  `def add#0`, `type Shape#0`, `import#1`. A module block's items are the file's own.
- **The hash of its text**, with the attribute lines before it, since an attribute applies to the item after it:
  `@test(#io)` is part of its test's def.
- **Where the point starts and ends in the item's text.**

Each entry also keeps:

- whether the test passed;
- where it failed, kept as a point is, with what it said;
- the shape of each file it ran in, the hash of the file's items that aren't functions' definitions;
- the hash of what the project is built with besides its own files: the compiler's version, the manifest and the
  lockfile, and every file of a dependency's code (`DependenciesOf`).

The store is written once a run ends, and also when a run is stopped part way, as a watch stops one when a file
changes: the tests that ended have shown their results, so what they ran is kept, and the next run tells what reaches
them from it. A test the stop interrupted keeps what its run before ran. A package's store keeps only the tests the package has, so a test renamed or deleted is dropped. Scripts beside each
other share a store, so a script's keeps every test.

## What a change reaches

`nanyx test --impacted` runs the tests a change since their last run reaches (`CoverageStore.impacted`):

1. a test that ran a function whose definition's text has changed, or that is gone;
2. a test that ran in a file whose shape has changed: a type, a context, an instance, a top-level value, an import or
   the module's header changed, or one was added or removed. Such a change can change what runs with no call
   changing, as an instance changes which code a call reaches, so every test that ran in the file runs;
3. every test, when what the project is built with besides its own files has changed;
4. a test the store has nothing of, as a new one.

A function's definition added to a file reaches nothing, since nothing calls it until a function that does changes.
Lines added between items reach nothing either, since no item's text changes. A comment inside a function is part of
its text, so it reaches the tests that ran the function. `--impacted` records coverage, as `--coverage` does, so each
test that runs is kept again, and with `--watch` each run is told from the last:

```mermaid
flowchart TD
  build["Check and build the tests, with coverage points"] --> pick["Choose the tests a change reaches, by what the store says each last ran<br/>(CoverageStore.impacted)"]
  pick --> run["Run them, keeping what each ran"]
  run --> save["Save it in the store, .nanyx/coverage/coverage.json<br/>(CoverageSession.Save)"]
  save --> wait["--watch: wait for a change"]
  wait -->|a file changes| build
```

A change while the tests run stops the run, and the store keeps what the tests that ended ran before the next run
starts.

## Coverage carried

Once a run ends, the JSON report's `coverage` object gives every test the store has, the ones that didn't run among
them. Each point is placed where its item is now, so the lines of a test that didn't run again move with its code
(`CoverageStore.carried`). A point in an item whose text has changed is left out: the test that ran it was reached by
the change, and ran again. The text report's coverage counts every test's last run in the same way.

# What it costs

A point that runs is five instructions, with no branch and no call, and a point that doesn't run costs nothing. In a
loop that branches on each of its elements, recording coverage adds about seven units of fuel for each point run, 6.5%
of the loop's work, and leaves the rest as it was (`CoverageTests.fs`). On the examples' tests it adds 2 to 4% to the
module and nothing that can be measured to a run of the tests, which is a small part of `nanyx test`'s time: the
check and the build take most of it.
