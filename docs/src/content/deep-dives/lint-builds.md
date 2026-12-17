---
title: "Lint builds"
description: "How the compiler reads a linter package, builds its lint build once, and runs it over each module"
order: 23.5
---

A linter written in Nanyx is a package that declares itself a linter, and a project runs it by naming it in its
manifest's `linters` ([Linters](../standard-tools/linters#writing-a-linter)). The compiler builds it into a lint build, a core
module whose entry point, under the linter host, `nanyx.analysis.host`, lints one module, and runs it over each module
that type-checked. The contract a linter is written against, and the host that runs it, are on [Linters](linters). This is the shape a [test build](test-builds) has: a root the
compiler writes, under a host the compiler ships, run once per thing it checks.

# Reading a linter package

`Manifest.check` reads a manifest's `linters`. Each entry is a `LinterEntry`, in `Manifest.LinterPackages`: a package
found by its path, `from = #path(...)`, or one from the index at a version, `from = #version(...)`, which `Resolution`
locks in `nanyx.lock` as it locks a host, though it is no part of the program. A linter the compiler ships, as the
official linter, `nanyx.lint`, is at the compiler's version, and its entry needs no `from`. A script's `::linter` directives are read the same way
(`Manifest.linterEntries`), naming a linter the compiler ships or one at a version, but none by its path;
`Package.scriptLinters` reads its package from the store, a shipped one from its seeded copy, with no lockfile.

The package's own manifest declares it a linter in its `package`'s `linter` field, which `Manifest.check` checks
(`checkLinterDeclaration`) and `LinterPackages.ofManifest` reads into a `LinterDeclaration`: its root module, its name,
which is the first part of its rules' codes, and its rules, each a `Rule`.

`Package.ofManifestFrom` reads the linter packages of the package it builds, and only that one's: a dependency's
linters don't run on its dependants. `Package.linterIn` reads each, with the packages it depends on, through the build's
lockfile but apart from the build's own packages. It refuses a package that doesn't declare itself a linter, one that
doesn't depend on `nanyx.analysis`, or depends on another version of it than the compiler's, whose contract the compiler
doesn't answer, and settings that name a rule the linter doesn't declare, each at the `linters` entry or the setting
(`Manifest.linterSettings`). The editor's compile of a manifest reports the same (`Package.compileManifestFrom`).

# Making a linter

The compiler's core (`NanyxCompiler`) doesn't reference the WebAssembly backend or the runtime, so it can't build or run
a lint build itself. It takes linters as functions, `LinterOptions`, as it always has, and `LintBuilds.make` makes one
from a `LinterPackage` given a `LintRunner`: `Assemble`, which turns a lint build's typed root into WebAssembly, and
`Load`, which compiles that once and gives a function that lints a module. The CLI's runner, `LintRunners.Wasm`, gives
`Transpiler.Wasm.LintBuild.assemble` and `Nanyx.Runtime.WasmLinter.load`, which runs it with Wasmtime; the compiler
built for the browser gives the same `assemble` and `BrowserLinter`'s load, which runs it with the browser's
WebAssembly engine ([below](#in-the-browser)).

The CLI makes a package's linters as it finds the package (`CliCommands.TryFindPackage`, with `Package.withLinters`), so
`nanyx check`, `build`, `run` and `test` all lint with them; `Package.buildReporting` runs `Package.Linters`. A script's
are made as `nanyx run` and `check` compile it (`Script.compileFileMakingIn`, with `Script.linterOptions`). `nanyx lsp`
gives the language server the same runner (`ServerSettings.LintRunner`), and `ServerSettings.LinterOptionsFor` makes a
document's linters with it (`Package.lintersFor`). A server started without one runs no linter.

## The official linter

The official linter is its package, `nanyx.lint`, made and run as any linter package is: its rules, with their ids,
titles, severities and descriptions, are its manifest's, and the compiler has none of its own. Where no linter package
can be made, as in the compiler's core, which can't run a lint build, it doesn't run. The linter tests
(`Features/Linters`) and the language server's run it as a project does, through the package
(`TestSupport.officialLinter`, `LanguageServerTestBase.TestSettings`).

The package's rules walk the tree in `lint.tree` and make their fixes' edits in `lint.edits`. Its spans are offsets into the module's text, as the compiler's are. The rules
about types (`lint.types`) pass types they were given back to the compiler, to write them (`describe`, `describeAll`)
or to unfold an alias (`unfold`). `LintAnswers.answerer` keeps each type it gives out by its data, so the type a rule
passes back is the one the compiler gave it, with its variables told apart and its aliases' meaning, which the data
alone doesn't carry.

## The lint build

A lint build's root is `__lint.nyx` in the linter package's directory (`LintBuilds.rootSource`), which imports the root
module the linter declares and whose `@entry` is its `lint`:

```nanyx fragment
import (
  acme.lint as linter
  nanyx.analysis/analysis as (Report)
  nanyx.analysis/syntax as (Module)
)

@entry
def lint: [Analysis] Module -> list(Report) = { m -> linter.lint(m) }
```

It is compiled as a file of the package, under the linter host (`Package.withHost`), as a test build's root is compiled
under the test host. A root that doesn't compile is no error of the project's: the linter that can't be made fails each
module it would lint, as `<name>/linterFailed`, with the root's first errors, and the build goes on.

## Built once

`LintBuilds.make` keys a lint build by the SHA-256 of what it is built from: the root's source, and each source file of
the linter's package, of the packages it depends on and of the linter host's, by its path and its text. The build is
kept in the package cache, at `.lint/<compiler version>/<sha>.wasm`, so the next process reads it rather than building
it, and each process compiles each lint build once, keeping the function `Load` gives by its key. Compiling one for
Wasmtime is most of what a command's first lint costs, so the CLI keeps the compiled module too
(`WasmLinter.loadKeptIn`, `LintRunners.KeepingIn`), in the package cache at
`.lint/compiled/<sha of the build>-<Wasmtime's version>-<the machine's kind>.cwasm`: the next process reads that
file, and one Wasmtime refuses, as another version's, is compiled again and written over. The language server, which
lasts, keeps none. A linter from the
package index, from GitHub or shipped with the compiler is in a directory that never changes, so each process makes it
once and keeps it, and a keystroke in the editor finds it made: it costs an instance and a call per module. A linter
found by its path may be being edited, so a keystroke reads its package under the linter host and its files again to
make the key, tens of milliseconds, and finds the build compiled already unless they changed. `LintBuilds.count` says how many lint builds the process has built, which a test of the
language server counts.
The official linter's lint build ships with the compiler, so that the first lint with `nanyx.lint` after an upgrade
loads it rather than building it: building it from scratch takes seconds, in a Release build about 2 to check it and 6.5
to compile it to WebAssembly, and grows with the rules the package implements
([#3261](https://github.com/nanyx-lang/nanyx/issues/3261)). The compiler's build writes it with the checked library:
`Nanyx.Compiler.CheckedLibrary` writes `lint-builds/<sha>.wasm` beside `checked-library.bin`, with `lint-builds/build`,
the build of the compiler that wrote it (`CheckedLibrary.build`), and `CheckedLibrary.targets` puts the folder beside
each program that uses the compiler, and in what it publishes, so the release's archives carry it. It reads the
packages the compiler ships from their own copies (`SeededPackages.inMemory`); when one of their manifests can't be read,
as when the standard library has an error every manifest is checked against, it fails the build with what is wrong with
them, each line as MSBuild writes an error ([#3660](https://github.com/nanyx-lang/nanyx/issues/3660)). `LintBuilds.make`
reads a lint build from there first (`LintBuilds.shippedIn`), but only one of the files it was built from, by its
SHA-256, and from this build of the compiler; then the package cache's; and builds one only when neither has it, as for
a linter from the index or a path, or a compiler built from changed sources. The compiler built for the browser
publishes it with its page instead, in `wwwroot/lint-builds` (`ShipLintBuilds` is false there, [below](#in-the-browser)).
A timing test,
`FirstLintTimeTests`, keeps the three steps of a build from scratch under twenty-five seconds in a Release build, as the
nightly Timing workflow runs it: half as much again as the 16.7 seconds it took on the workflow's runner, where checking
is slower than here.

Running it is stage 1a's: `LintAnswers.lintWith` answers the questions the build asks through `nanyx:lint`
(`Nanyx.Runtime.WasmLinter`), from the module's `SemanticModel`, and reads its reports, and `Linters.run` makes them
diagnostics at the rules' configured severities, applies `@allow` and reports a linter that fails. A lint build exports
its start, as `__nanyx_start` (`LintBuild.assemble` sets `ExportStart`), rather than running it as it is instantiated:
the runner instantiates it and then calls it, since a browser gives an import the instance's memory only once it is
instantiated.

## In the browser

The [playground](playground) runs the compiler in the browser, which has no Wasmtime, and runs linter packages all the
same ([#3183](https://github.com/nanyx-lang/nanyx/issues/3183)). `BrowserCompiler` compiles a page's program with
`Script.compileUnder`, which makes the linters its `::linter` directives turn on with `LintBuilds.make`, as the CLI does,
and `BrowserLinter.Runner`. Its `Load` hands the build to `compiler.js` (`lint-runner`'s `load`, a `JSImport`), which
compiles it with `new WebAssembly.Module`, and its lint of a module calls `run`, which instantiates it with imports of
its own and calls its start: `nanyx:lint`'s `ask` calls `BrowserLinter.Answer`, a `JSExport`, which answers with the
function `LintAnswers.lintWith` gave it, the CLI's answerer; `answer` writes that answer into the instance's memory;
`report` gives the reports to `BrowserLinter.Report`; and a crash's message, from `nanyx:crash`, or a trap, to
`BrowserLinter.Fail`, said as `WasmLinter.describe` says it. The browser runs .NET on one thread, so all of this runs
inside the compile that asked for it, the build calling back into .NET while .NET waits on it; and synchronously, which
the compiler's worker allows, and a page's main thread for a module of up to 8 MB. Nothing stops a linter that never
ends, as Wasmtime's epoch does on the CLI: the playground can only run the linters the compiler ships.

The page has `nanyx.lint`'s lint build from the compiler's build: `Nanyx.Browser.csproj` publishes the writer's
`lint-builds` in `wwwroot/lint-builds` and lists its files in `lint-build-files.txt`, which `compiler.js` reads, as it
reads `package-files.txt`, and hands each to `BrowserCompiler.AddFile`, so it is in `LintBuilds.shippedDirectory` in
the runtime's in-memory file system. A linter the compiler ships without a lint build would be built in the page, under
the runtime's interpreter, which takes far longer than on the CLI, and kept in the page's in-memory package cache.
