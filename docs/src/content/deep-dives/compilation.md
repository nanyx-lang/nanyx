---
title: "Compilation"
description: "What the backend compiles, how constraints are solved and errors deferred, the binary format, how the docs examples are tested, and how the docs draw diagrams"
order: 1
---

This section says how the compiler and its tools work today. What is still open, undecided or planned is in
[Work in progress](../work-in-progress/workstreams), where each workstream has a page. This page covers what the
WebAssembly backend compiles, how the type checker solves constraints and defers errors, the binary format the backend
writes, how the docs' examples are tested, and how the docs draw diagrams; the compilation
workstream's own page is [Compilation](../work-in-progress/compilation).

# What the backend compiles

The parser, type checker, WebAssembly backend and runtime are libraries; the `nanyx` CLI is the only executable
(see [The `nanyx` command](../standard-tools/command-line)). The backend lowers a typed module to the core IR (see
[Memory management](./memory-management#core-ir)), writes WebAssembly text from it, and `WasmBinary.fs` assembles the
text to the binary format for `nanyx build` and `nanyx wasm` (below). The main steps, with the module or function that
takes each:

```mermaid
flowchart TD
  source([A module's source]) --> parse["Parse: lexer, layout, parser<br/>(Nanyx.Parser)"]
  parse --> imports["Check the modules it imports"]
  imports --> desugar["Desugar: workflows, patterns, defaults"]
  desugar --> infer["Type-check, solving constraints<br/>(InferModule)"]
  infer --> link["Inline the imports' definitions<br/>(ModuleLinking)"]
  link --> lint["Run the linters, if it has no errors<br/>(Linters.run)"]
  lint --> lift["Lift lambdas out<br/>(LambdaLifting)"]
  lift --> lower["Lower to the core IR<br/>(CoreIrLowerModule)"]
  lower --> inline["Inline calls<br/>(CoreIrInline)"]
  inline --> reach["Keep what the start or exports reach<br/>(CoreIrReach)"]
  reach --> count["Count references<br/>(CoreIrCounting, CoreIrReuse)"]
  count --> emit["Write WebAssembly text, which nanyx run runs<br/>(CoreIrEmit)"]
  emit --> wasm(["Assemble the .wasm of nanyx build and nanyx wasm<br/>(WasmBinary)"])
```

The compile ends with the linters (`Compiler.compileChecked`), which read the type-checked module and report what they
find, but change nothing in it. The backend reads that module, a `TypedModule`, from **Lift lambdas out** on
(`CodeGen.transpileTypedModuleWithOptions`). A caller that stops at errors, as `nanyx run` does, stops before the
backend when a linter's rule is configured as an error.

- Top-level `def` values are exported as wasm functions, except one that declares contexts (see
  [Context calls](./context-calls)). Top-level expressions (and the `@entry` definition) run from a WebAssembly start
  function. A module with a start function emits only the functions the start reaches, through calls and closures,
  and binds no static closure that nothing reads (`CoreIrReach.fs`); so does a library component, from its exports;
  any other module without one emits every definition.
  With `WasmOptions.ExportStart` the start function is exported as `__nanyx_start` instead of run when the module is
  instantiated, so that an embedder such as a page can reach the module's memory first and call it itself
  ([#2150](https://github.com/nanyx-lang/nanyx/issues/2150)); `WasmOptions.CheckMemory` exports it too.
- `dbg(...)` of a value of any type writes the value through a printer function generated for its type
  (`CoreIrLowerDbg.fs`), a measured value as its `toString` does, in the units the root module sees
  ([Units](./units#printing)), after where it was called: the line, and the file's path in its package or a script's name
  (`WasmOptions.SourceRoot`). A release build (`WasmOptions.Release`) lowers `dbg(x)` to `x`. The host decides where
  it goes: a module the runtime runs gives each `dbg` to `nanyx:debug` `dbg` first, with the file, line, column and
  text, and writes it to stderr itself, through WASI `fd_write` (`$dbg_str`), when the runtime leaves it to the program,
  as the console runner does; a module written to a file, which another runtime may run, has no such import and always
  writes it itself (`EmitContext.DbgToRuntime`, `Probing.defineDbg`). `WasmOptions.DbgToEmbedder` gives the import
  without the probes, for an embedder such as a page that keeps `dbg` apart from what the program writes.
- A module's imports are inlined into it, so the backend compiles one module: the definitions of every module it
  reaches through its imports, gathered from the modules themselves (`ProgramGathering.items`). Each module says
  what its own definitions are for a program (`ModuleLinking.ownProgramItems`), once, whoever imports it, and records
  the modules it imports (`CheckedModule.Imports`); the root walks those, taking each module's definitions after
  those of the modules it imports, in the order it imports them, and each module's once. So what a program holds,
  and in what order, is the program's alone to say: it doesn't depend on which module was checked first or on how
  one was imported. The root then keeps what it reaches (`ModuleLinking.reachedItems`). What the backend needs to
  know of those definitions is gathered the same way, from what each module says of its own: their types and the
  contexts they declare, by name, and the instances their calls find, the contexts their `use`s load and their
  associated-type arguments, by node (`ProgramGathering.byName`, `byNode`). Its tests and what its component
  exports are gathered too, the root's own first and then each module's before those of the modules it imports
  (`ProgramGathering.modulesFromTheRoot`), and so are the names its definitions are written by, which a crash's
  stack shows. A program is its root's: a module
  checked for an import gathers none, keeps no definitions of the modules it reaches, and holds only what is its
  own. A definition is inlined under
  its one name, its package, module and definition (`app/helpers:helper`, `nanyx/math:sign`, see `DefinitionNames`
  and [The compiler's architecture](../work-in-progress/compiler-architecture#names)), whether it is exported or
  private and however it is imported, under an alias, whole or selected. The importer's references to it are written
  so, each by the symbol the type checker resolved it to (`InferState.ImportedNames`, `writeBlockAliases`); an
  expression read as a part of it that never returns, as `println(crash("no"))` is read as the `crash`, is that part
  under its own id, so the part's symbol is the one looked for. A definition attached to a type is named so too
  (`nanyx/prelude:list.length`, `shop/money:Money.show`), under an alias or not. What names one with no symbol to go
  by is written through the names the module writes its imports' definitions by (`InferState.ImportedNamesAsWritten`):
  an instance the checker builds of attached definitions, the definition a pipe or a bare name is found to call, and
  a call the compiler writes, as `xs.length` is written `list.length(xs)`. The few the backend calls unasked, a
  map's and a set's `toList` and the conversions `dbg` writes a measured value with, it calls by their names in the
  prelude (`StandardLibrary.known`). So a definition two modules import in two ways is in the
  program once, a host that imports `within` from another module doesn't carry it into the program beside or in
  place of a `within` of the program's own ([#2995](https://github.com/nanyx-lang/nanyx/issues/2995)), and a
  program's own `import utils` doesn't bring its `ignore` in beside the prelude's
  ([#3221](https://github.com/nanyx-lang/nanyx/issues/3221)). So are the definitions of the import of its host that
  the compiler writes for a module with an entry point: the module calls the host's `run` as `__host.run`, by the
  alias the compiler gave the import, and the call is written `nanyx.cli.host/cli.host:run`. A crash's stack leaves
  the host's `run` and `provide` out as it did, since they are written by that alias, which no source writes
  (`ModuleLinking.ownProgramWrittenNames`). Not yet named so, and still named as they were: the standard library's
  definitions whose
  names start `__`, which the compiler and the backend call by those names (`__interpolate`, `__less`). A module's own
  top-level definition named like one of those inlined into it is named after the module in the backend
  (`main.__less`, `CheckedModule.OwnRenames`), and its references to it are written so: the other definition is kept,
  so the code that calls it still reaches it. A module's own `ignore` needs no such name, now that the prelude's is
  `nanyx/prelude:ignore`. Its importers read the module by the names it writes.
- The module a program is compiled from has its own definitions under their names too, `app/main:total`, but only
  where the backend takes it. The checked module the tools read, the editor, the linters and the debugger's views
  among them, keeps the names it writes, and carries what names them for a program (`TypedModule.Root`, a
  `RootNames`). The backend asks for the program (`RootProgram.ofModule`), which is the module with its own
  definitions renamed, each reference the checker resolved to one written as its name, and what the module knows of
  them by name, their types, tests, exports and defaults, under those names (`ModuleLinking.rootProgram`). A text
  compiled with no file is the module `main` of the package `script`, so its `total` is `script/main:total`. Still
  named as written there: a definition whose name starts `__`, which the compiler made and calls by that name, as a
  script's `__script`. A module's own definitions are exported from its WebAssembly under the names it writes
  (`RootNames.Written`), since those are what whatever loads the module calls them by, and a message that names a
  definition names it as its module writes it (`Backend.lowerFailureDiagnostic`).
- An import written in a block, a function's body say, is merged with the module's own imports, ahead of them so that
  none replaces theirs (`ImportMerging.mergeLocal`), and its module is inlined with theirs. The names it brings in are
  noted with the span from the import to the end of its block (`InferState.LocalImport`), and the block declares them
  again where the import is written, so that there they mean its definitions whatever another import of those names
  brings in. Anywhere else, a name only such imports bring in is `NYX0121` (`Visibility.blockIsolationAt`). The backend
  lowers the statement to nothing.
- A definition the compiler derives for a type, as a record's `toString` or a union's `==`, is numbered by how many its
  module has derived before it, `__toString_2`, and a standard library module's after the module too,
  `__toString_prelude_2`, since those keep their names where they are inlined (`StructuralInstances.derive`). So one
  program compiles to the same WebAssembly however many times it is compiled, and whether its packages were read from
  their source or from the package cache ([#3291](https://github.com/nanyx-lang/nanyx/issues/3291)).
- Types are inlined under their own names, and so is a context, which the backend knows by its name. A context an
  imported module names that the program gives its name to another context, its own or one it imports, is renamed
  where the program meets it ([#3415](https://github.com/nanyx-lang/nanyx/issues/3415)): the host's `Clock`, beside a
  program's own `Clock`, is `Clock@nanyx/clock`, a name no source can write (`ShadowedContextNames`). The types of the
  definitions the program imports name it so (`ShadowedContexts.ofImports`), and so do the definitions it inlines,
  their nodes' types, their `use`s and their calls' instances, by the module each is from
  (`ShadowedContexts.ofInlined`). A reader sees it qualified by its module, `nanyx/clock.Clock`, in a type and in a
  diagnostic.
- How values are laid out and freed is in [Memory management](./memory-management), and how context members are
  passed in [Context calls](./context-calls).

Every compiler error has a code and a title from one table, `DiagnosticCodes` in `Diagnostics.fs`, and the span of
the node it is about; [Compiler errors](../standard-tools/errors) lists them. A construct the backend cannot lower yet
is reported as an `UnsupportedByBackend` error (`NYX0301`) where it is
written (see [Memory management](./memory-management#core-ir)); one in a function the backend makes with no place of
its own, such as the printer a `dbg` calls, is reported where it was first asked for. A broken invariant of the backend, such as a context
member the type checker found but the backend cannot, is a bug in the compiler, not a missing feature. It is reported
as a `BackendInternalError` (`NYX0302`) that asks for a bug report. The backend raises one with
`CoreIr.internalError`, never a bare `failwith`.

# Solving constraints

The type checker holds one list of constraints for the whole module, adding new ones at its front, and solves it again
as it goes (`Solving.unifyDetailed`). A list that ends in one solved lately, and that agreed, is solved on top of what
that one solved to: only the constraints in front of it are solved. Once it has generalised a top-level def, the type
checker marks the list it holds as a checkpoint (`Solving.checkpoint`); a later list whose newer constraints name none
of the checkpoint's variables is solved on top of it, since the two share nothing and the order they are solved in
can't show. Otherwise the whole list is solved afresh, newest first, so that the failure reported, and the order in
which a union's tags are added, are what solving it afresh gives.

Which of two constraints on the same variable is solved first can still show. A type given where a variable is expected
binds the variable with each closed tag union in its records' fields and its tags' payloads open to more, through a rest
made up for it (`JoinRests`, a `TyVar` of the kind `JoinRest`). A record given for the variable later then widens the
field to the join of the two, rather than having to fit what the first fixed: `(subject: #some(string))` and then
`(subject: #some(string) | #none)` given for one variable make its field `#some(string) | #none` in either order, where
solving them newest first once failed and solving them on top of a cached list passed
([#4038](https://github.com/nanyx-lang/nanyx/issues/4038)). A union given for the variable itself is put off to the end
instead (`AssignableLater`), as it was. A match closes such a rest where it reads the union
(`ScrutineeRests.resolve`), so it asks for no catch-all arm, and a tag given for the union after it is a mismatch,
whichever is solved first. Other ways the order shows, such as which of two functions' contexts fix a variable's, are
not caught yet: a list solved on top of a cached one can give other context rows than it would solved afresh
([#3974](https://github.com/nanyx-lang/nanyx/issues/3974), [#3975](https://github.com/nanyx-lang/nanyx/issues/3975)).

The types the type checker looks up as it goes come from the list solved past its failures (`Solving.solve`): the
constraints from where one failed are set aside and the rest solved again, until they agree. It remembers what agreed
for each list it solved lately, and solves the constraints in front of one with those, rather than the whole list again
(`Solving.agreeing`). A failure in the module would otherwise have each type looked up after it solve the whole module
again, twice, and a package with an error in it take minutes to check
([#2449](https://github.com/nanyx-lang/nanyx/issues/2449)). What agreed is a copy of the list, with no checkpoint in it,
so a checkpoint reached first counts ahead of it: a constraint set aside while a def was being checked, as one is in the
prelude's `proc`, no longer is once the def agrees, and the defs after it are solved on top of their checkpoints rather
than from the start ([#2709](https://github.com/nanyx-lang/nanyx/issues/2709)). A def's list that still has a failure
in it when the def is checked, after a type error, is no checkpoint; the constraints of it that agree are, instead
(`Solving.checkpoint`), and the lists after it reach them through what `solvedSoFar` kept, so a type error doesn't have
each later def solved from the start ([#2848](https://github.com/nanyx-lang/nanyx/issues/2848)).

Solved on top of an earlier solution, a variable can stand for another that stands for another in turn: an else-if
joins each branch to the next, so each branch's variable stands for the one before it. `Unifier.unifyFrom` follows such
a chain of the earlier solution once and remembers where it ends for each variable on it, so a long else-if checks in
time that grows with its length. A type read against a solution once it is found, such as the type of each node of the
module, is resolved with `Unifier.applySolved`, which keeps what each variable resolves to with the solution. Applying a
solution to a type gives back the type itself, the same object, when it changes nothing in it, and a part of the type it
changes nothing in is kept rather than copied (`Ty.map`, `Ty.mapList`): most of the types the checker reads hold no
variable the solution has solved, and copying each of them was about a twentieth of what a warm check allocates.

All that merging an import takes from the module imported is what the module shows (`Shown`, in `ModuleShows.fs`):
its exports and their types, the types and units it sees, what its exports require and what it re-exports, worked out
once for each checked module. It holds nothing of a body. Written as bytes it has no place in a file and none of the
numbers a check hands out, so two checks of a module that differ only in a body are written alike, and have one
fingerprint (`ModuleShows.fingerprint`). Nothing reads the fingerprint yet; it is what a kept check of an importer
will stand on ([The compiler's architecture](../work-in-progress/compiler-architecture#step-25-in-steps)).

Merging an import adds the tables it brings in, the names its definitions are written by and the instances of its
contexts' calls among them, to the importer's (`ImportMerging.addEntries`). The smaller table is added to the larger,
which is kept as it is, and an entry the importer has already is left alone: every module of the standard library
gives again the names the prelude's definitions are written by. Added entry by entry the other way, these tables were
about a fourteenth of what a warm check of `examples/thaw` allocates after an edit.

Each local def is generalised against what is in scope, and in a function that writes no type, each of its parameters'
variables and each of its locals' is in scope. `TypeEnv.UnquantifiedVars` counts how many names have each such
variable, so the def looks at each variable once, not once for each local that has it. The number literals nothing has
settled yet, such as the `1` of `x + 1` on a parameter `x` of a type still open, are settled as a local def is
generalised when they are of a variable it is generic in. `NumericLiterals.settle` remembers which variables the literals
it left were of, and while the constraints since agree, looks at those variables and the literals added since, not at
every literal again. A function of thousands of such lines checks in time that grows with its length
([#2407](https://github.com/nanyx-lang/nanyx/issues/2407)).

The backend lowers a generic local def apart for each type it is used at only where its value is a lambda
(`CoreIrLowerLocals`); any other value, such as a record or a tuple of functions, is built once. So a local def whose
value is not a lambda is not generalised over the type variables of a function it holds (`FunctionsInValues.restrict`):
`def r = (f = { x -> [x, x] })` is used at one type, and a use at another is a type mismatch, where it once ran the
function compiled for `()` on an `int` ([#4003](https://github.com/nanyx-lang/nanyx/issues/4003)). A top-level def is
lowered apart for each type it is used at whatever its value, so it stays generic.

# Deferred errors

What deferred errors are for users is in [Deferred errors](../tour/error-handling#deferred-errors). The approach is the
one GHC takes with `-fdefer-type-errors`, and a pragmatic cousin of Hazel's marked holes: the error becomes a node in
the typed program, with a type that fits anywhere (`???`, `Unifier.errorType`), and evaluating it fails. The deferral
pass is `DeferredErrors.deferErrors`, and the backend lowers what it leaves to a `crash` (see
[Memory management](./memory-management#core-ir)).

- **A failed call keeps its callee's declared result.** A call that fails for a reason outside its callee's type (a
  missing context, a callee a module block doesn't export, an argument passed by position for a named parameter) is
  recorded as failed (`FailedCalls`) and checked on with the callee's type. One given an argument of the wrong type, or
  the wrong number of them, is checked against the callee's type as any call is. Only what a failed argument would have
  decided is `???`: `list.map(xs, 5)` is a `list(???)`. A call whose callee is unknown, ambiguous or a context instance
  is `???` whole.
- **`???` is typed `undefined`, not the error type.** The placeholder is recorded as failed at its node, so it is
  deferred as any error is, but its type is the bottom type, as `crash(...)`'s is, so it fixes no type variable of an
  annotation. An expression with a part that never gives a value, and only names or literals worked out before it, as
  in `x.name`, `x + 1` or `x(1)` after `def x = ???` or `def x = crash("no")`, reports nothing more and is read as
  that part (`Unreached`); if the part is a `???`, its error moves to the whole, which the deferral pass replaces.
- **A `???` says what goes in its place.** Since the hole is `undefined`, its own type says nothing, so once the
  module is inferred and solved, `TypedHoles` reads the type from what the hole is in, with the substitution applied:
  the callee's parameter at a call or a pipe (`CalleeTypes`), the type a def writes, of its value or its lambda's
  result, the other branches of an `if` or the other arms of a `match`, the other elements of a list or the element of
  the list expected, the other operand of an operator, and the field of the record type, or the payload of the tag, a
  literal is expected to be. A record, a tuple or a tag takes what is expected of it before its own type, which has
  `undefined` where the hole is. A hole whose type is still a variable, or `undefined`, is left as it was. Then the
  names in scope at the hole whose types fit it are offered, at most five: the locals, nearest first, then the module's
  defs and then its imports, by name, then calls of the module's functions that give the type, `f(???, ???)`. A top-level
  def's type variables stand for any type; a local's are the ones it was given. The def the hole is in isn't offered.
  NYX0111 gains the type and the names, each as a fix, in `state.FailedExprs` too, so the deferral pass, which finds
  the diagnostics it places there, defers the message that was reported. Hover reads the same from the typed module
  (`Hover.holeAt`).
- **A lambda whose body failed gives back what its caller expects.** Its result is a variable, constrained to the
  error type before the call it is passed to constrains it, so that call, whose constraint is solved first, decides it:
  `apply { v -> v + 10 }`, `apply` taking a `string -> int`, is a `string -> int`. The backend lowers it at the
  signature the callee calls it at, so the call reaches its trap ([#3462](https://github.com/nanyx-lang/nanyx/issues/3462)).
  Where nothing else says, its result is the error type.
- **A branch that failed leaves the type to the others.** Where an `if`'s or a `match`'s branches are joined
  (`BranchJoin.joinBranchTypes`), one of the error type is neither the type the others are made, nor made it: `{ x, flag
  -> if flag then x else missing(x) }` is an `(a, bool) -> a`, so each use of it is of a known type, and only one that
  takes the failing branch stops there. A generic def with an error is lowered at each type it is used at, as any is,
  each with the trap ([#2771](https://github.com/nanyx-lang/nanyx/issues/2771)).
- **A number literal the code around it made no number keeps its default type.** In `mut n = 0` and then `n := "x"`, or
  `if x == 0 then 1 else "s"`, the literal's own variable is made `string` by the code around it. Generalising the def
  gives the literal its default type at the literal (`NumericLiterals.settle`), as the check once the module is solved
  does, so that both blame the code around it, and the def's type and its uses' types agree
  ([#3471](https://github.com/nanyx-lang/nanyx/issues/3471)).
- **A trap stays a trap.** A rewrite after the deferral pass that inference found for the expression a trap replaced,
  such as the definition a pipe calls, is dropped, so `"abc" \replace("b", "XX")` stops at its error rather than calling
  `string.replace` ([#3915](https://github.com/nanyx-lang/nanyx/issues/3915)). A `mut` outside a `memory` block is
  still a cell of its value's type, and the trap that replaces it is boxed as the cell would be when a lambda captures
  it.
- **A call given a value of the error type is never made.** The value is a deferred error, which stops the program
  before the call, so a context the callee requires at that type, which the type checker found no instance of, is
  passed a stand-in (`CoreIrLowerInstances.neverCalled`): `format(nope, "x")` reports `nope` where the program reaches
  it ([#3463](https://github.com/nanyx-lang/nanyx/issues/3463)).
- **Conflicts among constraints.** Once the module is checked, its constraints are solved past each failure: the
  constraints from where it failed are set aside and the rest solved again, until they agree. The variables of a
  failed constraint's expected side that nothing else fixes are bound to the error type, solved after everything else
  (`Solving.solveLeavingUnknown`). The expressions where a conflict was found are otherwise typed by their other
  constraints, and the deferral pass replaces the outermost expression at the conflict's span.

- **An imported module's errors.** Every module is compiled with its errors deferred, and a module whose errors were
  all placed (`CheckedModule.Undeferred` is empty) is imported as a clean one is: its definitions, traps included, are
  inlined into its importer ([#2967](https://github.com/nanyx-lang/nanyx/issues/2967)). Its errors come with it
  (`CheckedModule.ImportedErrors`), through the import that brings them in, each once however many modules import it,
  and the compiled module reports them at that import, as before, but deferred: it isn't type-checked, so `nanyx check`
  and a release build fail, while a debug build runs. A module with an error that can't be placed fails each of its
  importers, as it always did (`Library.checkImportItem`). The editor shows an imported module's errors at the import,
  as it did when the importer failed with them.

What is still open is in issues: whether to defer errors in type definitions, imports that can't be found, and syntax
([#2766](https://github.com/nanyx-lang/nanyx/issues/2766)), and whether blame should follow annotations
([#2768](https://github.com/nanyx-lang/nanyx/issues/2768)).

# The binary format

`nanyx build` and `nanyx wasm` write `.wasm`; `--wat` writes the text instead, and `nanyx run` runs the text on
Wasmtime. `WasmBinary.assemble` is an assembler of
the compiler's own, so a browser build of the compiler, which has no Wasmtime, writes `.wasm` too. `WatSyntax.fs` reads
the text as s-expressions, and `WasmBinary.fs` numbers the module's definitions (imports first in each index space,
the types a type use or a block writes inline added after the declared ones) and writes the sections. It reads what the
backend writes, flat or folded: WebAssembly 2.0's numeric, variable, memory and control instructions, with
`return_call` and `return_call_indirect`, and no passive segments, SIMD or reference instructions. Functions keep their
names in the `name` section, so a trap's backtrace, and the runner's out-of-memory check, see them as they do for the
text. A form it doesn't read is a `WasmAssemblyError`, which the CLI reports as a compiler bug.
`WatSyntax.read` keeps the lists it is in on a stack of its own, and `assemble` runs on a large stack
(`Nanyx.LargeStack.run`), as writing a folded instruction recurses once per level it nests: an `else if` chain of
thousands of branches nests its `if`s thousands deep.

A process that keeps its builds, the compile server or `--watch` (see
[The command line](./command-line#the-compile-server)), assembles a program again after each edit, and most of its
functions are written as they were. `WatSyntax.readKeeping` finds where each field of the module ends without reading
it, and gives the field it read for the same text of the module before, the same object. `assemble` keeps each
function's body, its locals and code with the place markers and probes in it, by that object, with what the code read
of its module: the index of each global, function, table and type it names, and of each type it writes out (`Body`). A
body is given again when its code reads the same of the new module, and written again when it doesn't, as a caller is
when a function added ahead of its callee moves it one further on; so the module is the one assembling the text afresh
gives, byte for byte (`Features/Binary/KeptAssemblyTests.fs`). Only the module before is kept. On a program of 10,000
lines this takes assembling from about 350 ms to about 120 ms for an edit.

### Writing the functions on many threads

A process that keeps nothing between builds writes a module's functions several at once (`ParallelEmit.render`), on as
many threads as the machine has processors, where the module has 64 or more. A function's text is made from the
function, the module's settings and what the module answers the questions its emit asks. Three kinds of question
number something the first time they are asked: a record layout, a function's slot in the table and the type of an
indirect call. What they number follows from the order the functions are written in, but no function's text does:
it names a layout and a slot by token ([Memory management](./memory-management#allocator)) and a type by its name.

So each function is written with a context that numbers nothing and writes down the questions that would have, in
order. Then, on one thread, those questions are asked of the module in the order the functions come in, which
numbers everything as writing them one after another does, and the tokens are put in their places with the data's.
The text is the one the functions have written one after another (`Features/Core/ParallelEmitTests.fs`). A module
with probes is written on one thread, since a probe's number is the next in the module and is written into the text
as it is; so is a build in a process that keeps each function's text, which writes the few an edit changed. On the
program of 10,000 lines, writing its 1,308 functions took 1.38 s and takes about 0.4 s.

The text is read and assembled the same way. Such a process reads a module by its pieces and never joins them: each
function's text is read on a thread (`WatSyntax.readPiecesApart`), and the rest on one. The assembler then numbers
the module's definitions, which needs no body, and writes the bodies several at once (`WasmBinary.bodiesApart`).
While it does, nothing is added to the module: a body whose code writes out a type the module has none like, as a
block with a type of its own does, is left, and written in its turn afterwards, where the type is added as it is
when the bodies are written one after another. The binary is the same, byte for byte. On that program reading and
assembling took 0.28 s and take 0.05 to 0.15 s, depending on whether the collector runs meanwhile.

### Lowering functions ahead of their turn

Lowering goes through a program's functions in an order, and the order decides things: which of two functions that
ask for a specialisation at types written alike has it lowered its way, which of two names made alike has a number
after it, which specialisations of a definition are past the cap, and the numbers of the types `Type` values stand
for. So the order is kept, and a build that keeps nothing lowers ahead of it (`CoreIrLowerModule.lowering`,
`lowerAhead`): on as many threads as the machine has processors, the definitions of the program's own modules, then
whatever those ask for or name, each as whichever function asked first there asked for it, under the name its key
gives it, with each function it asks for written down. Then the functions are gone through in their order, and a
function's turn takes what was lowered ahead where it was lowered at the types, in the way and under the name the
turn has, and each function it asked for is given the name it took it to have (`takenAhead`); those are asked for
in its turn, in the order it asked, which is all its lowering does to the build beyond the function it gives. Any
other is lowered in its turn, as before. A function that needs a type numbered is not lowered ahead
(`TypeIds.Settled`), nor is the start function, which reads every type numbered so far. What every lowering reads
of the module as a whole is read by one thread at a time (`ModuleLowering`), and the place expressions are made at
is each thread's own (`CoreIr.Places`). The functions are those lowered one after another
(`Features/Core/ParallelEmitTests.fs`). On the program of 10,000 lines lowering takes 0.24 s where it took 0.73 s.

### Inlining ahead of a function's turn

Inlining goes through the functions callees first, and reads the module as it goes: a callee as it is by then,
whether a function is in a cycle of calls, is called once, or was inlined somewhere already, which it also marks.
That last is what the order decides. So, as with lowering, the order is kept and the work done ahead of it
(`CoreIrInline.inlineCalls`, `inlineAhead`): the functions are taken a depth of the call graph at a time, those that
call nothing not yet inlined into, several at once, each reading the module as the depths before left it, with
nothing placed but what it places itself, and each read written down as the cache of the inlining writes them
(`InlineCache.Read`). A function in a cycle is never inlined, so none waits for one. Then the functions are gone
through as before, and a function's turn takes what was made ahead where the module answers each read as it was
answered then (`InlineCache.readsAgain`), which is how a process that keeps its builds tells that a function kept
from another build still stands; otherwise it is inlined into in its turn. On the program of 10,000 lines 2,323 of
2,431 functions are taken, and inlining takes about 0.33 s where it took 0.49 s. A process that keeps its builds
does this for its first build, and keeps what it takes.

### The first build of a process that keeps its builds

A process that keeps its builds, `--watch` and the compile server, has nothing kept for its first build of a
program, nor for one an edit changed too much of, and takes the same paths then. A function lowered ahead is
lowered into the cache of the lowering (`LowerCache.recording`), with what it read, the functions it asked for
among it; its turn finds it there and reads that again, as it does a function kept from another build, so nothing
of its turn is new. The functions' text is written by `ParallelEmit` whether or not each text is kept
(`EmitCache`), which is by the function and thread-safe. The assembler writes the bodies several at once with what
each read of the module, which it keeps a body by, where the module before left it none; and each function's text
is read on a thread and kept with the text (`WatSyntax.readPieces`). The first build under `nanyx test --watch` of
the program of 10,000 lines took 6.3 s and takes about 5.2 s; it is slower than a process that keeps nothing, 4.5 s,
because such a process starts with its code compiled quickly rather than well (see `LongLived`).

That program's text is 18 million characters, nearly all of it its functions, so even finding where each field ends
went through all of it for every edit, as pruning it and placing its data's addresses had before. The backend keeps
the text in pieces instead (`ModulePieces.fs`): the text of each of the program's functions, and the rest, with a
field that stands where the functions go. A function's text is the object it was at the build before where the
function is unchanged (`EmitCache`), so what is made of it is kept with it: the drop and dup functions it refers
to, which the rest is pruned by (`WatUnreferenced.referencesIn`, `pruneWith`); its text with its data's addresses,
for as long as each is where it was (`DataAddresses.resolveKept`); and the fields it reads as
(`WatSyntax.readPieces`). The pieces are joined into the text once, which is what the backend gives, and `assemble`
finds the pieces a text was joined from by the text itself, where builds are kept, and reads only the rest
(`Features/Binary/ModulePiecesTests.fs`). For an edit to one file of that program, pruning, placing and reading
went from 0.11 s to 0.04 s, the joining with them. A test build is never joined in such a process: the backend gives
its pieces (`CodeGen.tryTranspilePiecesWith`) and the assembler reads them (`WasmBinary.assembleEditedPieces`), which
spares the 10 ms and the 74 MB that making one text of 18 million characters took at every edit. A cached value's
text, the function that builds it and then its getter, is kept by the first's text for the same reason
(`cachedValueText` in `CodeGenModule.fs`): made anew at every build, it was 290 functions read again each time.

## Writing only what changed

A build after an edit has nearly all the functions the build before had, the same objects, and writing the module
still went through every one of them: to gather the module's tags and strings, to ask each function's kept text
its questions again so that the tables were numbered as before, to gather the types that need a drop function, and
to prune the text and place its data. A process that keeps its builds now keeps what a build wrote as well
(`KeptTail.fs`): the tables as the build left them, each function's text, the rest of the module's text, and what
the module was given besides its functions (`Given`: the options, the names definitions are written and exported
by, the definitions that require contexts, the specialisations, the cached values, the owning entries, the
functions as they were lowered and the start function). The next build, given the same, with functions of the
names the last had, writes those that are other objects against the tables as they stand, and takes everything
else as it was written (`KeptTail.fast`).

That is the module a build from nothing writes only while the rest of the text is what it was, and the rest is made
from more than the functions' code. So each function that changed must show the module what the one before it
showed (`showsTheSame`), each thing asked of the one function as the module asks it of all:

- its name, its parameters' types and its result;
- the tags, strings, static closures, imports and static data it names, in their order (`CoreIrFacts`);
- the types it needs a drop, promote, equality, ordering or hash function for, and the arrays it converts;
- the closures it makes, the calls it makes of an owning entry, and whether it calls a handler's intrinsic;
- whether it waits, and the functions it calls by name, from which the state machines follow
  (`CoreIrSplitPoints.waitsOf`);
- the files of the standard library its code is from.

It is then written, and no table may have grown for it: a table slot, a record layout, the type of an indirect
call. The runtime's helpers and the drop functions it calls may be others than it called, since what the rest is
made from is which of them the module's functions call between them: each is kept with how many functions call it
(`Users`), and the rest stands while none gains its first user or loses its last. Where any of this fails the whole
module is written, as it always was. A release build, whose functions' use of their parameters follows from who
calls them, a component, and a build with debug probes, which are numbered as they are written, are written whole
every time.

On the program of 10,000 lines this takes writing the module after an edit from about 50 ms to 2 ms. Of a corpus of
68 edits to it, 56 were written so. The 12 that were not added a function, or changed a string: an edit that moves
a test down a line changes the string its name and place are written in, and a top-level value that another
function's message is made from changed the message. `Features/Core/KeptTailTests.fs` holds a build after an edit to
writing one function, and each kind of edit, written either way, to the module a build from nothing writes.

## A module split in two

`WasmBinary.assembleSplit` writes a module as two that are linked when they are instantiated: the **hot module**, the
functions it is told are hot, and the **rest**. It is for a watching command, which compiles for the machine only
the functions of the files being edited
([Compiler architecture](../work-in-progress/compiler-architecture#what-was-lately-edited-apart-taken-first)).
A test build made by a process that keeps its builds is split so (`assembleEdited`, below); nothing else is.

`HotModule.split` makes the two from the module's fields as they are read. The rest is the whole module but for the
bodies of the hot functions. Each has a stub in its place, under its name and with its exports, that passes its
arguments on through a table of the rest's, `$__nanyx_hot_table`, with a `return_call_indirect`. A stub has no
marker of where its function is defined, which the hot module's table of places has: with one, an edit that moved
the function down a line would change the rest. So whatever in the rest names a hot function, a call, the function table's `elem` or an
export, names the stub and is written as it was, and the stub, which a tail call leaves, is on no stack. The rest
exports what the hot functions name of it: its functions, its globals, its tables, its memory, and its start function
in place of its start directive.

The hot module imports those under `nanyx:rest`, defines the hot functions as they were written, which call each
other directly, and puts them in the rest's table with an `elem` of its own. It has the start directive, on the
start function it imports. So instantiating it after the rest links the two and runs the program. Its name section
names it `nanyx.hot`, and it has its own table of places.

The rest holds the hot module's binary in a custom section, `nanyx.hot`, so a split module is one file, as a whole
one is. The runner and the test runner (`WasmRunner.linkHot`) compile the section, if it is there, and instantiate
it after the rest, with the rest's exports defined in the linker. `SpanTable.read` reads both modules' tables as
one, and gives a frame's place by the module the frame names (`SpanTable.placeIn`), so a stack through both reads as
it does for the module whole. The served programs' runner, the linters' and the profiler don't link a hot module
yet, and are never given one.

**Which functions are hot** is the assembler's to say, for a test build of `nanyx test --watch` or the compile
server (`WasmBinary.assembleEdited`, which `TestBuild.assemble` calls). It keeps each function of the last module
by name, and a file that has had a function written differently since the process started is hot, by the marker of
each function's definition: that is a file being edited, or one that holds an inlined copy of what is. The first
build of a process has no hot file and is assembled whole. The build after a file's first edit is split, and its
rest written with a stub for each of the file's functions. A build after that, which changes those functions
alone, finds the rest it would write the one it wrote before, field for field (`HotModule.sameAll`), and gives that
binary again with the new hot module beside it, so only the hot module is assembled. The rest carries a stamp,
16 bytes in a custom section, `nanyx.rest`, made when it is assembled; the test runner keeps the rest it last
compiled for the machine by its stamp (`WasmTester`'s `keptRest`), and compiles only the hot module. An edit that
changes anything else of the module changes the rest, which is assembled and compiled again, and makes its file
hot for the edits after. A module few of whose functions the last one had is another program's, and starts with no
hot file. The hot files only grow while the process lives.

On the program of 10,000 lines, an edit to a file edited before assembles in 3 ms where the whole module takes
40 ms, with 9 ms to find what changed and compare the rest, and compiles for the machine in 2 ms where it takes
55 ms (`Features/Binary/EditedAssemblyTests.fs`). Finding what changed reads only what each function opens with,
its exports, type and locals, and not its body.

A test build is given to the assembler in its pieces, and the backend gives a function it didn't write again as the
text it was, the same object ([Writing only what changed](#writing-only-what-changed)). So where the rest of the
text is the object it was, the functions that changed are those whose texts are other objects, and nothing else is
read (`changedAlone`): those texts are read, put in their places in the hot module that was kept
(`HotModule.withChanged`), and that module is assembled, with the rest's binary as it was. It is done where each
function that changed is hot, has the exports and the type it had, which its stub in the rest is written from, and
names nothing of the rest that the hot module doesn't import yet. Anything else is the module read whole, as above.
Reading the text and finding what changed went from 15 ms to under 1 ms for an edit to a hot file.

A module is assembled whole when no function is hot, when it imports a table or a memory, or when a hot function
names something of the module that the split does not find. The tests run programs
whole and split, with their own functions hot and with all the others, and compare what they print and how they
stop, a crash's stack with it (`Features/Binary/HotModuleTests.fs`).
The tests run programs that print, trap, make a million tail calls, and use closures, records and tags from the binary
and the text and compare what they do (`Features/Binary/WasmBinaryTests.fs`), assemble every end-to-end test's module
and validate it, and run the memory-checked examples from both. Every module a test compiles with `transpileWatWith` is
assembled too.

# Docs examples

Every ` ```nanyx ` block on every page of the docs, the [language tour](../tour/variables)'s and every other section's,
is a test case: `RunDocExampleTests.fs` in `Nanyx.Compiler.Wasm.Tests` reads the pages under `docs/src/content`, and
compiles and runs each block in the test process, as `nanyx run` would run it as a script. Packages from the index that a block names, such as `::install nanyx.json 0.1.0`, are read
from an index on disk that the tests make (`testStore` in `TestHelpers.fs`), from the `.nyxpkg` files of their releases
in `Nanyx.Compiler.Wasm.Tests/Packages`, so no example needs the network. A standard-library page's generated reference is left out (see
[Standard library implementation](./standard-library-implementation#its-pages-on-the-docs-site)), and so is the
[error reference](../standard-tools/errors), whose examples each report their section's error and are checked by
`ErrorReferenceTests.fs`. The words after
`nanyx` on a block's opening fence say what kind of example it is:

| Fence | What the test does |
|-------|--------------------|
| ` ```nanyx ` | The block is a whole program. It must compile with no errors, and run with exit code 0 and nothing on standard error. |
| ` ```nanyx fragment ` | The block is part of a program: it uses names defined elsewhere, stands for code with `...`, or is one file of several. It is not compiled. |
| ` ```nanyx skip=#123 ` | The block is a program the compiler gets wrong, until issue #123 is fixed. It is not compiled. When the issue is fixed, remove the tag. |
| ` ```nanyx unformatted ` | The block is code shown as it was before formatting, on the [Formatter](../standard-tools/formatter) page. It is not compiled. |
| ` ```nanyx test ` | The block is a [test in a doc comment](../tour/testing#tests-in-doc-comments), shown inside the doc comment it is part of, in a block fenced with four backticks. It is not compiled on its own. |

A block fenced ` ```nanyx ` must also be formatted, here and on every other docs page: a formatter test checks each one
that parses and has no `-- error` comment ([Formatter](./formatter#the-repositorys-nanyx)), which leaves
` ```nanyx unformatted ` blocks alone.

A whole program is checked further by what its comments say:

- **Errors.** A block with a comment that names an error, such as `-- error NYX0201: ...` or `-- Error NYX0227: ...`,
  shows that error. It is compiled and not run, and the errors it reports must have exactly the codes its comments
  name.
- **Output.** A block that prints something and ends with comment lines prints those lines, without their `--`.
  Comments that give a value, such as `def result = add5(10)  -- 15`, are not checked.

The examples print with the console host's prelude, which every program sees, and use strings without
importing `nanyx/string`, so the test adds that import to every block that doesn't have it, after its module's doc comment
and declaration if it has them, but for a block that turns a linter on with `::linter`, which would report the import
unused. Anything else a block uses, such as `nanyx/math`, it imports itself.

The examples on the docs site's home page are files of their own, `docs/src/home/*.nyx`, which the page reads and
highlights as the docs' code blocks are highlighted. The same test runs each as it is, with no import added, since the
page's **Run in the playground** link opens it so, and checks it prints what its last comments say.

The repository's `README.md` follows the same rules as a page: its ` ```nanyx ` blocks are compiled, run and checked
for formatting as the pages' are.

# Diagrams

A block fenced ` ```mermaid ` on a docs page is a [Mermaid](https://mermaid.js.org) diagram, as the one at the top of
this page is. The build leaves its source on the page as a code block (`docs/site/diagrams.mjs`), and the browser draws
it there in the site's colours, light or dark as the page is (`docs/src/lib/diagrams.ts`). Mermaid, whose version
`docs/package.json` pins, is loaded only on a page that has a diagram, once the page has loaded; without scripts, the
reader sees the source. It lays a diagram out with dagre (`docs/site/diagram-config.mjs`): its default, ELK, would load
1.5 MB more script. The tests of the docs' examples, the formatter's and the parser's corpus read only
` ```nanyx ` blocks, so they leave a diagram alone.

A diagram shows how something works today, so draw it from the code it is about, not from the prose around it, and
change it with that code. Name the module or function that takes each step, in brackets on its own line
(`<br/>`), as the prose does. Keep it small enough to read on a phone: a `flowchart TD` of a dozen nodes or fewer,
labels of a few words, and no more than two or three nodes side by side.

`docs/site/diagrams-test.mjs` draws every diagram on every page with that Mermaid, in headless Chromium, and lists any
that doesn't parse or draw by its page and line. From `docs/`, with the site's dependencies installed:

```bash
node site/diagrams-test.mjs
```

It needs no build of the site. The Compiler workflow's Browser test job runs it.
