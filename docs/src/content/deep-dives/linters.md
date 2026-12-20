---
title: "Linters"
description: "The contract a linter written in Nanyx is given, how the compiler runs one, and the linter host"
order: 23.4
---

How linters are configured and what they report is described in [Linters](../standard-tools/linters), and the official
linter's rules in [Official style linter](../standard-tools/official-linter). Every linter is a Nanyx package, the
official one, `nanyx.lint`, among them: it is compiled to WebAssembly and run at compile time on the Wasmtime engine
the compiler already ships, or in the playground on the browser's, with no privileged access to the compiler, so that
the contract every other linter uses is the one that is tested. This page is that contract, and the host that runs a
linter for the compiler. How a linter package is read, built once and kept is on [Lint builds](lint-builds); what is
still open is on [Linters: compiler design](../work-in-progress/linters).

The compiler reports errors only. Everything that isn't an error is a linter's: a check that needs something only the
compiler knows is a new query on `Analysis`, public and versioned with the rest, never a warning of the compiler's, and
never a hook for the official linter alone.

# The contract

A linter is a function from one checked module to a list of reports. The module is given as its syntax tree, as
written, and the questions only type checking can answer (the type of a node, what a name refers to) are asked through a
context.

## Three packages

| Package | What it is |
|---------|------------|
| `nanyx.analysis` | The contract: the syntax tree's types ([`syntax`](../stdlib/syntax)), the types of types and symbols, of a report and a fix, and the `Analysis` context whose members answer questions about the module ([`analysis`](../stdlib/analysis)). A linter depends on it. |
| `nanyx.analysis.host` | The linter host's half in Nanyx. It runs a linter for the compiler: it reads the module the compiler gives it through `nanyx:lint`, an import of the runtime's own, runs the linter's `lint` with `Analysis`, and gives the reports back. |
| `nanyx.lint` | The official linter, written against `nanyx.analysis` like any other. |

All three are shipped packages under `packages/`, at the compiler's version, so an offline install lints a program with
nothing downloaded ([Shipped packages](shipped-packages)). This is the shape the test runner has: `nanyx.test.host` runs
one test of a test build for the runtime, talking to it through `nanyx:test` ([Test builds](test-builds)).

## A linter package

A linter is a library that declares itself a linter in its manifest, with its rules, as a host declares itself with its
root and prelude (how to write one is on [Linters](../standard-tools/linters#writing-a-linter)):

```nanyx fragment
package = (
  name = "acme.lint"
  version = "1.0.0"
  nanyx = "0.88"
  sources = ["src/**/*.nyx"]
  linter = (
    root = "acme.lint"
    name = "acme"
    rules = [
      (
        id = "noTodo"
        title = "TODO comment"
        severity = #info
        description = "A TODO comment left in the code."
      )
    ]
  )
)
dependencies = [(package = "nanyx.analysis")]
```

The rules are in the manifest so the compiler knows them without running anything: it checks a project's `settings` and
`::lint` directives against them, and `@allow` names them, before any linter is built (`LinterPackages.ofManifest` reads
them into a `LinterDeclaration`). `name` is the first part of its rules' codes, `acme/noTodo`; the official linter's is
`default`. A rule's `unnecessary = true` says what it reports is code that does nothing, which the editor draws faint.
The official linter's rules, their ids, titles, default severities and descriptions, are its manifest's,
`packages/nanyx.lint/nanyx.lint.nyxp`, and nowhere in the compiler.

The linter's root module exports `lint`:

```nanyx fragment
export module acme.lint

import (
  nanyx.analysis/analysis as (Analysis, Report)
  nanyx.analysis/syntax as (Module)
)

export def lint: [Analysis] Module -> list(Report) = { m ->
  ...
}
```

## What a linter sees

The module is given as data, its syntax tree as written: before desugaring, with its attributes, so that a rule reports
what the user wrote and a fix edits it. Each node is a record of its `id`, its `span` and its `kind`, by whose `id` the
`Analysis` context answers questions about it:

```nanyx fragment
export type Expr = (id: NodeId, span: Span, kind: ExprKind)

export type ExprKind =
  | #literal(Literal)
  | #name(string)
  | #call(name: string, nameSpan: #some(Span) | #none, arguments: list(Expr))
  | #block(list(Statement))
  | #match(values: list(Expr), arms: list(MatchArm))
  | ...
```

The node kinds mirror the parser's (`Ast.fs`): `Module`, `TopLevelItem`, `Statement`, `Expr`, `Pattern`, `TypeExpr`,
`Import`, and the records they hold, which name each other as mutually recursive types ([Recursive types](recursive-types)).
`LintSyntax` turns the parser's tree into this data. Spans are offsets into the module's text, with its line endings
made `\n`, as the compiler's are. Constructs the compiler desugars before checking, such as a `for` loop, are the calls
they are desugared to.

What type checking found out is asked of the context, by node or by symbol: `typeOf` is the type of an expression,
`symbolOf` the symbol a name refers to, `typeOfSymbol` and `contextsOf` a declaration's type and the contexts it
requires, `referencesTo` the nodes that refer to it, `describe` writes a type as the compiler's messages do, and the
[`analysis`](../stdlib/analysis) page lists the rest. `Ty` is a union a linter can match on, and an answer of `#unknown`
means the compiler doesn't know, which a rule must allow for.

The tree is data and the semantics a context: rules match on syntax all the time, which a tree of handles would turn
into a call per node, and one module's tree is small, made once per lint. The side tables (types, symbols, references)
are far larger, most of them a rule never looks at, and are the part of the compiler most likely to change shape, so
they stay behind queries.

## The compiler's analyses are queries

Some rules lean on what the compiler works out for its own errors. Each of these is a query on `Analysis`, which every
linter gets, rather than written again in Nanyx, where it would drift from the compiler's: `coveringArms`, the arms
before a match arm that between them match every value it does, from the pattern space exhaustiveness checking uses
(`PatternSpace.fs`); `redundantTypeName`, whether a pipe names a type its value's type finds anyway
(`InferState.RedundantTypeNames`); `docComments`, each doc comment with what it documents; `isPure`, whether an
expression can do nothing but give its value (`ExpressionPurity`); `isCollected`, whether a block collects a statement
through a `#collect` member (`InferState.Collected`); `taskResultOf`, what a task gives back; and
`preludeNames`, the names the prelude brings into scope. A rule that needs another such answer adds a query in the same
way, answered in `LintAnswers.fs`. A purely syntactic walk, such as which calls are in tail position, is the linter's
own.

## What a linter reports

```nanyx fragment
export type Report = (
  rule: string
  span: Span
  message: string
  subject: #some(string) | #none
  related: list((Span, string))
  fixes: list(Fix)
)

export type Fix = (title: string, edits: list(TextEdit))

export type TextEdit = (span: Span, newText: string)
```

A report is the rule that found it, by its `id`; where; the message; the one name a headline shows after the rule's
title (`subject`, the binding an `unusedBindings` report is about); related places, each with what it is; and its fixes,
each a list of text edits, which the editor offers as quick fixes; an edit may be in another file, which the quick fix
edits too. A linter doesn't choose a severity or a code:
the host makes the report a diagnostic with the rule's code, `<name>/<rule>`, and the severity the project sets, or the
rule's default.

## Values cross as data

The tree, each query's answer, and the reports cross the boundary as one small binary format of data (`LintData`):
ints, floats, text, booleans, lists, records of named fields and tags with a payload. `nanyx.analysis.host` turns data
into `nanyx.analysis`'s types, and its reports into data, through their type descriptions
([Inspecting a type](../language-guide/type-arguments#inspecting-a-type)), matching fields and tags by name. So the compiler's encoder
and the package's types agree on names alone, and nothing hand-writes a decoder for each kind of node.

## Versioning

The contract is `nanyx.analysis`'s public API, and its version is the compiler's, as every shipped package's is. A
linter depends on it at the version it targets, and the compiler runs a linter built against its own `nanyx.analysis`
only: one that requires another is reported at its `linters` entry, as a package whose `nanyx` doesn't accept the
compiler is (`NYX0052`). Below 1.0.0 a minor release may change the contract, and the package index's API check says
when it does.

# The linter host

The compiler's half of the host is `Linters.fs`, with the types it works on in `LinterModel.fs`. It holds no rule of any
linter. A linter, to it, is a `Linter`: a name, the package it came from, the rules it declares, and a function from a
module's `SemanticModel` to reports. `LintBuilds.make` makes one from a linter package's lint build ([Lint builds](lint-builds)),
and the compiler's tests make some from F# functions, to test the host.

## Which linters run

A manifest's `linters` lists the packages to run, `[(package = "nanyx.lint")]`, and a script's `::linter nanyx.lint`
directives the same; with none, no linter runs. `Manifest.check` reads each entry into a `LinterEntry`: a package found
by its path, `from = #path(...)`, one from the index at a version, `from = #version(...)`, or one the compiler ships,
as the official linter is, at the compiler's version, whose entry needs no `from`. Nothing about the official linter is special past that: it is read
from its seeded copy, offline, as any shipped package is.

`Package.linterOptions` makes the `LinterOptions` a build runs: a `Linter` for each linter package, in the order the
manifest lists them, made by a function the caller gives, and the severities each entry's `settings` and the manifest's
`lint` set, by code. The compiler's core (`NanyxCompiler`) doesn't reference the WebAssembly backend or the runtime, so
it can't run a lint build: the CLI makes linters with its runner (`LintRunners.MakerFor`) and gives the same runner to
the language server it starts (`ServerSettings.LintRunner`), and the compiler built for the browser makes them with a
runner of its own, which runs a lint build on the browser's WebAssembly engine
([Lint builds](lint-builds#in-the-browser)). A compile that has no runner, as `Script.compileSourceIn` and a language
server started without one, runs no linter.

## Running them

`Library.compileChecked` runs `Linters.run` over each module that type-checked, with its `SemanticModel`: the module's
syntax, types, symbols and the answers its queries need. It leaves out of the model the defs the compiler adds to run
tests, a test build's `__tests` and the helpers of `@test(#cases(...))` (`Attributes.isAddedForTests`), which no source
writes, so no rule reports them. It runs them through `Linters.runKept`, which keeps what they said with the module's
check: a build that reuses the check, as a [compile server](command-line#the-compile-server)'s does for each file an
edit didn't reach, reports the same again without running a linter, when the linters and their severities are the ones
that ran. A linter found by a `path` is made afresh for each build, so it always runs.

`nanyx test --watch` has its tests' results to show first, so it builds with its linters put off
(`Package.testBuildLintingLater`, `Linters.puttingOff`): `Linters.runKeptOrLater` then adds each module's run to the
build's list in place of running it, and reports nothing. The command starts the list on another thread as it starts
the tests (`LaterLints.cs`) and writes what it gives after their results. Such a build compiles a module whatever its
linters would say, so a rule set as an error fails the run without stopping its tests. A compile kept from an earlier
build is kept with the runs it put off (`KeptCompiles.fs`), which the next build that puts its linters off is given
again, and each gives what it kept; a build that runs its linters as it compiles makes no use of a compile kept
without them.

For each linter, `Linters.run`:

- runs it, and makes each report a diagnostic with its rule's code and title, at the severity `LinterOptions.Severities`
  gives that code, or the rule's default; a rule set to `#off` reports nothing;
- reports the linter as one `<name>/linterFailed` warning, and leaves out its other reports for the module, when it
  throws, traps or runs out of fuel, when it reports a rule it doesn't declare, or when it couldn't be made, as when its
  lint build doesn't compile. `linterFailed` is every linter's rule, so a broken one can be turned off by its code, and
  the module compiles all the same;
- applies `@allow`, below, to every linter's diagnostics together.

Diagnostics come out linter by linter, in the order they run, and each linter's in the order it reported them. The
official linter reports rule by rule in the order its manifest declares them (`lint` in `lint.nyx`).

## `@allow`

`@allow(default/unusedBindings)` before a def, a local one too, or a top-level type, suppresses the diagnostics of the
rules it names within it (`Linters.Allows`). Only the host sees every linter's diagnostics, so it is the host, not a
linter, that reports an `@allow` that suppresses nothing, or names a linter that doesn't run or a rule it doesn't have.
It does so whenever any linter runs, under a code of its own, `lint/unusedAllows` (`Linters.host`), with a fix that
removes the attribute when it names one rule. A manifest sets its severity in its `lint`, `lint = (unusedAllows = #off)`,
apart from any linter's rules, and a script with `::lint lint/unusedAllows #off`; a linter package can't be named
`lint`.

# The official linter

`nanyx.lint`'s root module, `lint`, calls each rule in turn, each a function of the module written in a module of its
own by topic: `lint.unused`, `lint.unreachable`, `lint.results`, `lint.style`, `lint.types`, `lint.pulls` and
`lint.recursion`. They walk the tree with `lint.tree` and make their fixes' edits with `lint.edits`. The compiler's
tests in `Features/Linters` run it as a project does, through its package (`TestSupport.officialLinter`), and assert
each rule's codes, messages, spans and fixes; its lint build ships with the compiler, so a first lint loads it rather
than building it ([Lint builds](lint-builds#built-once)).
