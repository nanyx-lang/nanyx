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
name starts `__`, such as a derived instance's. A test build names each module's definitions by the module it imports
them as, `__test0.add`, so the check reads the name after the last dot.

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

# What it costs

A point that runs is five instructions, with no branch and no call, and a point that doesn't run costs nothing. In a
loop that branches on each of its elements, recording coverage adds about seven units of fuel for each point run, 6.5%
of the loop's work, and leaves the rest as it was (`CoverageTests.fs`). On the examples' tests it adds 2 to 4% to the
module and nothing that can be measured to a run of the tests, which is a small part of `nanyx test`'s time: the
check and the build take most of it.
