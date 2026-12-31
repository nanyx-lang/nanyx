---
title: "Test builds"
description: "How the compiler finds a package's tests, checks them, and builds a module that runs one at an index"
order: 23
---

A test is a def marked `@test` ([Attributes](../tour/testing)). Only a test build has tests: it compiles a
package's sources and its test files to a core module whose entry point, under the test host, `nanyx.test.host`, runs the
test at the index the host gives it. What is still open about tests is on
[Testing](../work-in-progress/testing).

`nanyx test` makes a package's test build and runs it in these steps (`CliCommands.TestIn`), each described below:

```mermaid
flowchart TD
  hosts["Add the test files and the test host<br/>(Package.withTests)"] --> docs["Add a module for each file's doc tests<br/>(Package.withDocTests)"]
  docs --> check["Check every module, giving each with tests a __tests<br/>(Package.build)"]
  check --> root["Write and check the root, __tests.nyx<br/>(Package.testResult)"]
  root --> wasm["Compile it, listing the tests in nanyx.tests<br/>(TestBuild.assemble)"]
  wasm --> list["Read the list and choose the tests<br/>(TestTable.read)"]
  list --> run["Run each in an instance of its own<br/>(WasmTester.run)"]
```

`nanyx test --list` stops once it has chosen them, and lists them.

# Finding the tests

`Attributes.applyAttributes` records each def marked `@test` in `ComponentDefs.Tests`, with its span, and keeps the
def as it is. `Library.fs` adds the module's own to `TypedModule.Tests`, a `Test` each: its module, its name, the name
of its def in the merged module, and its span. The root of a build gathers the tests of every module it reaches
(`ProgramGathering.modulesFromTheRoot`), each with its def named as the program names it
(`ModuleLinking.ownProgramTests`), as `ComponentExports` are gathered: its own first, then each module's before
those of the modules it imports. A module checked for an import has only its own.

A manifest's `tests` selects a package's test files (`Package.testFiles`). `Package.withTests` adds them to its
sources and gives the package the test host, found as `--host` finds one (`Package.withHost`), as its `TestHost`, and
`Package.testBuild` checks every file. The program's modules keep the package's own host, whose prelude they see, so
a module that calls `args()` under the console host, or names `Request` under the HTTP host, compiles in a test build
as it does in any other (#2996). Only the build's root, and the test host's own package, run under the test host
(`Library.hostOf`). A library has no host, nor a prelude, so its modules run under the test host, and see its prelude.

## Test packages

A manifest that gives `tests` and no `sources` is a test package's (`Manifest.isTestPackage`): `Manifest.check` gives it
no sources, rather than `**/*.nyx`, so its files are all test files, and `Package.ofManifestIn` gives it no `@entry`
and no `NYX0033`, since it exports nothing. It is a library, so `withTests` runs it under the test host. `nanyx run` and
`nanyx build` refuse it with `NYX0045`.

Its tests import the packages it depends on, an application among them. In a test build, a source file of an
application the program depends on, or of that application's host's package, is the application's
(`Library.applicationOf`): it runs under the application's host and sees its prelude, as in the application's own test
build, its imports of the host resolve in that host's package, and its `@entry` is an ordinary def. Its modules are
checked from their source, not from a checked file in the package cache (`Library.fromCheckedPackage`), which has them
as the application's own build does. In any other build, a package the program depends on is a library's.

`nanyx check` of a test package checks it as `withTests` has it, since it has no other files.

## In the editor

The editor, and `nanyx check` of one file, compile a file that only the manifest's `tests` selects as a test build
does (`Package.modulesFor`): with the package's sources and test files, under `withTests`'s hosts, so its imports find
the package's modules and its dependencies' exported ones, and an application it depends on keeps its host and its
`@entry` is an ordinary def. Its modules have a `TestHost` but no `TestRoot`, so no module gets a
`testDispatcher`, which the editor would show as a def of the file's, declared over its first test.

# Checking them

`TestChecks.errors` checks a module's tests when it is compiled, in every build:

- a test's type is `()` or `() -> ()`, which a block is, or, for one marked `#cases`, a function of one argument that
  gives `()` (`NYX0310`);
- code that isn't a test, the module's top-level expressions and its other defs, never refers to one (`NYX0311`): only
  a test build has them;
- a test requires only the contexts the test host provides, `Hosts.testContexts`: `Async`, `Console` and `Random` (`NYX0312`).

The official linter's unused-definitions rule skips a test, which nothing but a test build calls.

# Running one

A test beside its code is private to its module, so no other module can name it. Instead, in a test build
(`PackageModules.TestRoot`), `applyAttributes` gives each of the program's modules that has tests one more def, exported,
`Attributes.testDispatcher`:

```nanyx fragment
export def __tests = { index ->
  if index < 1
    then (if index == 0 then
      `adds points`()
      ()
    else ())
    else if index == 1 then
      `scales points`()
      ()
    else ()
}
```

Each test is called as a statement, followed by `()`, so a test that gives back a value is one error, its own `NYX0310`,
not a mismatch between the dispatcher's branches as well.

Each `if` halves the tests, so the body is only as deep as the logarithm of their number: lowering and emitting walk it
one level at a time, and a module of 1,000 tests, as an `if` inside the one before for each, overflowed the stack
([#3317](https://github.com/nanyx-lang/nanyx/issues/3317)); `TestCases.byIndex` builds it. A test marked `#cases` has
an index for each of its rows, each calling its `TestCases.helper` with the row's position, `__cases0(1)` (see
[Tests from a table](#tests-from-a-table)). Its type, and the contexts it requires, which are its tests', are inferred, as a def's written without a type are. Its
name and its parameter are declared, as the parser declares a written def's (`Attributes.withDispatcherDeclared`):
inference finds a def's symbol, and an unannotated one's contexts, by where it is declared, and a def that isn't
declared loses the contexts it requires. A program file's `@entry` is an ordinary def in a test build: the build runs
the tests, not the program.

`Package.testResult` compiles the build's root, `__tests.nyx` in the package's directory, which is none of its files
(`Package.testRootIn`). It imports each module with tests, and its `@entry` takes an index and counts through each
module's tests in turn, in the order of the package's files (`Package.testRootSource`):

```nanyx fragment
import geometry as __test0
import geometry.tests as __test1

@entry
def run = { index -> if index < 1 then __test0.__tests(index - 0) else if index < 3 then __test1.__tests(index - 1) else () }
```

The aliases, `__test0` and so on, are `TestRootSyntax.alias`. They are the root's own way to write its calls: the
backend knows each def a module brings in by its one name, `tested/geometry:perimeter`, whatever the alias, and a
crash's stack names it as the module does, `perimeter`, and leaves out `tested/geometry:__tests`
(`FunctionNames.source`; [#3081](https://github.com/nanyx-lang/nanyx/issues/3081)).

The root's `Typed.Tests` lists the tests in that order. The test host's `run` asks the runtime's `nanyx:test` which
index to run, and calls the entry point with it, under a `Console` whose output goes to the runtime, a `Random` seeded
with the runtime's seed, and the host's own `Async`:

- `index() -> i32`, the index of the test to run;
- `seed() -> i64`, the seed of its `Random`, as `random.seeded` takes one;
- `write(text: i32, length: i32)` and `writeError(text: i32, length: i32)`, what the test prints.

The program runs in the module's start function, so each test runs in an instance of its own, and a test that crashes
ends only that instance. One test's run goes down through the build:

```mermaid
flowchart TD
  instance["A new store and instance<br/>(WasmTester.runOne)"] --> start["Its start function calls the host's run<br/>(test.host.run)"]
  start --> ask["Ask the runtime which test, and its seed<br/>(test.runs.seededTest)"]
  ask --> entry["The root's @entry picks the module<br/>(Package.testRootSource)"]
  entry --> dispatch["The module's __tests picks the test<br/>(Attributes.testDispatcher)"]
  dispatch --> test["The test runs"]
  test --> report["Report it, and keep its trace<br/>(CliCommands.TestIn)"]
```

A build that keeps traces or coverage exports its start function, and the runner calls it once the instance is made
(`WasmOptions.ExportStart`). Each test's trace is kept in the project's `.nanyx/traces` unless `--no-traces` is given, or
the run is CI's or the standard library's (see [Recording](./recording)).

A test build is a debug build, as `nanyx run`'s is, so a type or name error in any module, the root's imports
included, is deferred (see [Deferred errors](./compilation#deferred-errors)): `nanyx test` reports each once, says
`Running 3 tests in tested with 1 deferred error`, and runs every test. A test that reaches the error fails with its
message and stack, as with any crash, and the others pass or fail on their own
([#2967](https://github.com/nanyx-lang/nanyx/issues/2967)). An error that can't be deferred, such as a syntax error,
stops the build, and no test runs. `nanyx test --release` refuses to run if there is any error.

# `#io` tests

`@test(#io)` marks a test that runs with the console host's real `Console`, `Env` and `FileSystem`
(`Hosts.ioTestContexts`, which has the `Async` and `Random` every test has too). `Attributes.applyAttributes` records whether each test is marked so (`MarkedTest.Io`), which
`TypedModule.Tests` carries (`Test.Io`); any other argument of `@test` is `NYX0013`. `TestChecks` checks a `#io` test
against those contexts, and any other against `Hosts.testContexts`. When every context a test lacks is one `#io`
provides, `NYX0312` says so, with a fix that adds `(#io)` after the test's `@test`.

The `nanyx.tests` table gives each test flags, 1 for a `#io` test, and `nanyx:test`'s `io()` gives that for the test the
instance runs. The test host loads the real contexts for it (see [Hosts](./hosts)), and the runner runs it in the
package's directory, or the script's, which it may read and write, with the environment variables of the command's
shell; any other test reaches no directory and sees no variables. What a `#io` test's real `Console` writes to standard
output is kept with what it printed (`TestRun.Output`).

`nanyx test --files-in-memory` builds the test build's root under the test host's `filesInMemory` root,
`test.host.memory` (`Host.InMemory`, swapped in by `Package.testBuild` and `Script.testBuild`), as `nanyx run
--files-in-memory` builds a program under the console host's. Its `run` is `test.host`'s with the `#io` branch inside
`nanyx.fs`'s `filesystem.overlay`. The two roots share the module `test.runs`, which holds the `nanyx:test` imports,
`isolated`, which runs a test that isn't `#io` with its fakes, and `seededTest`; each root exports only `run`, since a
function a host's root exports that requires a context its prelude doesn't name would make that context one the host
doesn't provide (see `ImportMerging`).

# Tests that expect a crash

`@test(#crashes)` and `@test(#crashes("text"))` mark a test that passes only if it crashes ([#3078](https://github.com/nanyx-lang/nanyx/issues/3078)).
`Attributes.applyAttributes` reads the argument, alone or in a tuple with `#io`, into `MarkedTest.Crashes`, an
`ExpectedCrash` (`AnyCrash`, or `CrashContaining` the text), which `Test.Crashes` carries; any other is `NYX0013`. The
`nanyx.tests` table gives the test flag 2, and 4 with the text after the flags when it names one, and `TestTable.read`
gives the runtime's `ListedTest.Crashes`.

What counts is a crash the program makes, a trap in `__nanyx_crashed`: `crash`, `orCrash` and a failed `assert`. An error
the compiler deferred to run time traps there too, so the core IR's `Crash` says whether it is one, and one that is calls
`__nanyx_deferred` first, which in a build that reports crashes to the runtime calls `nanyx:crash`'s `deferred` (see
[Crash stacks](./crash-stacks#the-crash-report)); `CrashImport` notes it. The runner then gives the test's outcome
(`WasmTester`'s `expected`): `Passed` for a crash that isn't deferred, whose message contains the text if there is
one, the message as the crash reported it to the runtime; `CrashedOtherwise`, with the crash, for one whose message
doesn't; `DidNotCrash` for a test that finished; and for anything else, a deferred error, a runtime error such as an
overflow, or a timeout, what it would be for any test. A match that doesn't handle every case is a deferred error, and
so not a crash a test can expect.

# Tests from a table

`@test(#cases(rows))` runs a test once for each row of a list of records, each row a test of its own
([#3597](https://github.com/nanyx-lang/nanyx/issues/3597)). `Attributes.applyAttributes` reads `#cases`, alone or in a
tuple with `#io` and `#crashes`, and `TestCases.rowsIn` finds its rows: the items of the list written in the attribute, or
of the list that is the value of the def it names, in the same module. Anything else is `NYX0013`, since the rows must
be known from a check, for `nanyx test --list` and the editor to list them without running anything. `MarkedTest.Cases`
carries them.

Every build, not only a test build, gives the module a def for each such test, `TestCases.helper`, that runs it with the
row at an index:

```nanyx fragment
def __cases0 = { index ->
  match rows
    | [__row0, __row1] -> `doubles each`(if index < 1 then __row0 else __row1)
    | _ -> ()
}
```

The test is called once, with the row the index picks, so a row the test can't take is one type error, reported at
`#cases`, where the helper is written; so is every node of it but its lambda and its `match`, which are written where
the attribute's argument starts. A deferred error replaces the outermost expression written at its span, so in a debug
build it is the rows or the call that stop the row's run, and the helper stays a function
([#3733](https://github.com/nanyx-lang/nanyx/issues/3733)). It is declared where the attribute's argument starts,
with nothing written there (`Attributes.withDispatcherDeclared`), and the editor's type hints leave it out. A
`testDispatcher` calls it once for each row. `TestChecks` checks the test's contexts as the helper requires them: the
test is inferred before its rows, so it may require a context of a type they give it, as `Eq` of a field compared with
`!=`, which the helper settles. A crash's stack leaves the helper out (`TestCasesSyntax.isHelper`).

The test takes its row apart with a tuple pattern, `{ (input, expected) -> ... }`, which reads a record's fields by name
only where the record's fields are already known (`Pattern.tupleElementField`), and the test is inferred before the rows
it is called with. Its rows are written out, so `TestCases.withRowFields` gives the pattern their fields' names: it reads
as `{ (input = input, expected = expected) -> ... }` would.

`Library.fs` gives `TypedModule.Tests` a `Test` for each row, with its `TestRow`: its number, from 1, and its values as
`TestCases.valuesOf` writes them from the source, `(input = 1, expected = 2)`. The root counts each row as a test, so
everything that runs, lists or traces a test by its index does a row the same way: the runner gives it an instance of its
own, `nanyx test` names it `` geometry.`doubles each` [2] `` (`TestListing.rowName`), and its trace is kept under that
name, so that each row keeps as many as any test.

# The module

`TestBuild.assemble` compiles the root, then `WasmBinary.withTests` adds a custom section, `nanyx.tests`, that lists
each test at its index: its module, its name, and its file, line and column, each from 1, the file named as a crash's
place names it, its flags, and for a row of a test marked `#cases` (flag 8), its number and values. The runtime reads it
with `TestTable.read`, to choose tests by name and to say where each is. What the backend can't compile is the
diagnostic `assemble` gives back instead, at its place, a doc test's mapped back to its comment, which `nanyx test`
reports and stops at.

# Tests in doc comments

A code block fenced ```` ```nanyx test ```` in a doc comment is a test of the package's test build
([Tests in doc comments](../tour/testing#tests-in-doc-comments)). `Package.testBuild` gives each source file whose doc
comments have one a module of its own, after the package's other files (`Package.withDocTests`), which `DocTests.ofSource`
makes up from the blocks:

```nanyx fragment
module geometry.__docs
import geometry
import geometry as geometry

@test
def __doc0 = {
  assert(double(21) == 42)
}
```

It is an ordinary module of the package, so the rest of a test build treats it as it treats a test file: its tests get
a `testDispatcher`, and the root imports it, after the package's files. It imports the documented module as a user does,
so a block sees only what that exports, and the imports at the top of a block are its. `@test`'s argument is what follows
`test` on the fence, and a block marked `skip=#<issue>` is left out. The defs are named `__doc0`, `__doc1` and so on
(`DocTestSyntax`), which no source can write. A block that gives back a value, as `add(2, 3) == 5` does, is `NYX0310`
at its fence, with a message of its own that says to check the value with `assert` and names no def (`TestChecks`). A module split across files has a made-up module for each of its files
with doc tests, `geometry.__docs`, `geometry.__docs2` and so on (`DocTests.moduleNameOf`).

The made-up module has no file. Its path is the documented file's with `#docs` after it, and its text is held in
`SharedFiles`' generated files, which `SharedFiles.readText` reads, and `PackageModules` reads its declaration from, as
from any file. It is compiled from its own text, with spans into that text, since passes such as `Asserts` and `DbgSites`
take an expression's text from the source by its span. Where a place leaves the compiler, it is mapped back to the doc
comment by `DocTests.originalSpan`, from where each made-up line comes from: a line of a block is copied whole, so a
place on it is the same place in the comment, and a line the module adds stands for the block's opening fence. The places
mapped are a diagnostic's (`Package.testBuild` and `testResult`, which keep only a doc test's errors, not a linter's or the
warnings about its imports), a crash's and an `assert`'s (`Place.ofSpan`, `PackageModules.placeOf`) and a `dbg`'s
(`CoreIrLowerDbg.site`). `DocTests.shown` gives a test its name, its module and the documented name, as
`` geometry.double.`example 1` ``, and its place, the fence, for the root's `Tests` and `TestListing`; the runner names
a doc test's own frame in a stack as the test.

A script has no package, and nothing imports it, so its examples see all its definitions, as its other tests do.
`Script.testBuild` compiles it with them, from the text `DocTests.ofScript` makes: the script's lines as they are, then
the imports at the top of its blocks, then its blocks as tests of its own, after it, at a path beside it with `#docs` after its name, `adder#docs.nyx`, which the
root imports by its path. A path import finds a generated file as it finds one on disk (`FileImports.resolvePath`), and
the root may import a script by its path though it declares a module (`Library`'s check of a test root's imports), so a
script that declares one runs its tests too. Its lines keep their places, so mapping them back is the identity, and its
tests are shown under the module it declares or its file's name, `` adder.add.`example 1` ``. The editor lists a script
with doc tests from that build (`TestListing.ofScriptBuild`), and any other script from its compile.

The standard library has no manifest, and its modules are the compiler's, so `nanyx test --stdlib` runs its doc tests in
a package made for them (`StandardLibraryTests.package`): a test package whose manifest alone is written, in a directory
of the system's temporary one for the compiler's version, and whose sources are the modules made up from each of the
library's files. The prelude's import nothing, and their tests are shown by what they document alone,
`` list.sum.`example 1` ``; any other module's import the public module a program imports it through
(`StandardLibrary.publicModuleOf`). Given a checkout of the library's source, the examples are read from it, and it is
the package's root, so a place is named `nanyx/list.nyx` either way. `StandardLibraryDocTests.fs` runs them, and each
shipped package's, in CI.

Every example in a doc comment is a test or a fragment. `DocTests.unmarkedFences` finds a block fenced ```` ```nanyx ````
alone, which `nanyx stdlib-docs` warns about in the library and the shipped packages (`StandardLibraryDocs.unmarkedExamples`),
and a test keeps them free of; the official linter's `unmarkedDocExamples` reports one in any module. The docs site labels
each block fenced ```` ```nanyx test ```` as checked, or not run until its issue is fixed when it is marked `skip=#<issue>`
(`site/tested-examples.mjs`), on a standard-library page's reference as anywhere else.

# The runner

`WasmTester.run`, in the runtime, runs the tests of a test build. It compiles the module once, with Wasmtime's epoch
interruption, then runs each test it is asked for in a store and an instance of its own, so a test that crashes fails
alone and no state leaks from one test to the next. The tests run several at once, on as many threads as the machine
has processors, each taking the next test (`runningAhead`), and each is still reported in its turn, in the order of
the tests' indexes. A test marked `@test(#io)` runs in its turn, on the thread that reports, since those tests share a
directory; so does every test under the debugger. On the program of 10,000 lines, running its 495 tests took 1.5
seconds one at a time and takes 0.09, or 0.27 with each test's trace kept. It gives each test's `TestRun`:

- its outcome: `Passed`, `Failed` with the `RunError` the instance stopped with, or `TimedOut` once it has run for
  longer than its time limit, 10 seconds unless it is given another (`WasmTester.defaultTimeout`): a timer moves the
  engine's epoch on every 20 milliseconds while tests run, and a store is interrupted once as many epochs have gone
  by as its time limit holds, which stops that test and none that runs beside it;
- what it printed through `nanyx:test` and each `dbg` it reached, in the order it wrote them: a test build is compiled
  with `DbgToEmbedder`, so a `dbg` goes to the runtime rather than to standard error;
- what it wrote to its standard error itself. A test that isn't marked `@test(#io)` has no input, and what it writes
  to its standard output and error is kept in memory (`WasmRunner.captureWrites`, which defines WASI's `fd_write` over
  Wasmtime's own): Wasmtime writes a program's standard streams to files, and making, reading and deleting three for
  each test took longer than running it.

A caller gives the runner what to do with a test's run as soon as it ends, on the thread that ran it, before it is
reported: `nanyx test` saves the test's trace there, so the traces of several tests are saved at once.

A test build is compiled with `CrashToRuntime`, so a crash, an `assert` that doesn't hold among them, comes with its
message, as well as its place and stack (see [Crash stacks](./crash-stacks)). A failed `assert(a == b)` gives the runtime its
two sides first, through `nanyx:crash`'s `compared`, each as `dbg` prints it (`AssertMessages.compared`, called before
the crash), which the run keeps as `TestRun.Compared` and `nanyx test --format json` writes as the failure's `expected`
and `actual`. The message itself labels them `expected:` and `actual:`, with a line from `AssertMessages.caret` under
two strings that marks the first character they differ in.
