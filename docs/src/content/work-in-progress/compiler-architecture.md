---
title: "The compiler's architecture"
description: "The design the compiler is being rebuilt to: definitions with one name, questions with fingerprints, a store on disk and a linker, and modules as scope alone"
order: 20
---

> **Status: accepted design, 21 December 2026.** This page describes the compiler being built, not the one that runs
> today, which [Compilation](../deep-dives/compilation) describes. [Built so far](#built-so-far) says what of it exists.
> As each stage lands, its part moves to the Deep dives section and leaves this page.

# Why

The compiler grew a feature at a time and was never designed as a whole. It works, and its tests are thorough, but its
shape makes it slow in ways no local fix removes. Measured on a 10,000-line package of 77 files with 495 tests:

| What happens | Cost | Cause |
|---|---|---|
| `nanyx hello` takes 0.98 s | 0.32 s loading the library, 0.29 s checking, 0.21 s generating code | It inlines 211 library definitions and compiles them to print one string |
| An edit to a widely used function rechecks 62 of 77 files | 3.0 s of work | A checked module holds copies of what it imports, so no importer's check can be kept |
| Half of that recheck is not checking | 1.14 s merging imports, 0.34 s writing modules out | Every module copies its imports' tables in and out |
| A one-function edit recompiles the program for the machine | 0.24 s | The program is one WebAssembly module |
| A cold command starts from nothing | 1.3 s to check, 8.6 s to test | Nothing but the checked library outlives a process |

The cause is one design decision that was never made on purpose: **the unit of compilation is the whole program**. A
module is checked into a copy of the program beneath it, the backend is given that copy, and every stage after the
checker starts again each time. Seven caches in the backend, each with its own rule for when it still holds, are
patches over that default.

# Goals

- `nanyx hello` in 0.2 s.
- `nanyx test --watch` on a large package, after an edit to one function, in 0.2 s.
- A cold `nanyx check` of a package nothing has changed in, in 0.1 s.
- One mechanism that keeps work, with one rule for when it still holds.
- A compiler whose stages can be read, tested and replaced one at a time.

It is not a goal to keep the generated WebAssembly's names, the checked library's format, or any internal interface
as they are: they are free to change until 1.0. Development and release builds may differ in how they are linked,
how they are optimised and what they write.

# The principle

Where two goods pull apart, one rule decides:

> **A development build favours how fast it compiles. A release build favours how fast the program runs.**

A development build is what `run`, `test`, `--watch` and the editor make, again and again, for a person who is
waiting. A release build is made once, for a program that will run many times. Neither gives up correctness: the two
run the same program to the same result.

The rule settles what would otherwise be argued each time:

| Question | Development build | Release build |
|---|---|---|
| Inline a function into its callers? | Seldom: it makes the caller's code depend on the callee's body | Wherever it pays |
| Optimise across the whole program? | Never | Yes, however long it takes |
| Link as one module or several? | Several, so that little is linked again after an edit, though a call between them costs more | One |
| Leave out code nothing reaches? | Not from what is shared and already compiled | Yes |
| An analysis that needs a function's callers and callees together? | The cheap form, a function at a time | The thorough form |

A change that makes development builds slower to make programs faster is for release builds alone, and one that makes
release builds' programs slower to compile them sooner is not made.

# Terms

| Term | Meaning |
|---|---|
| Definition | A top-level `def`, type, context or unit of a module, or a definition attached to a type. The unit every stage works on. |
| Name | A definition's one identity: its package, its module and its own name. See [Names](#names). |
| Instance | A generic definition at particular type arguments. Its name is the definition's with those arguments. |
| Module | A unit of encapsulation and of naming, and nothing more: which names a file can see, which it shows, and the first part of its definitions' names. Not a unit of checking, of code generation or of linking. |
| Signature | What code outside a definition can depend on: its type, and the contexts it requires. Nothing of its body. |
| Question | A function from a key to an answer, which reads other questions' answers and nothing else. Each stage is one. |
| Fingerprint | A hash that stands for a value: two values with one fingerprint are the same value. |
| Store | Where answers are kept, in memory and on disk, by question and key. |
| Root | A definition a command starts from: an `@entry`, a test, a component's export. |
| Program | The definitions the roots reach. It exists only at the link. |

# The shape

```mermaid
flowchart TD
  text([A file's text]) --> parsed["Parsed<br/>(file)"]
  parsed --> declared["Declared<br/>(module)"]
  declared --> checked["Checked<br/>(definition)"]
  checked --> signature["Signature<br/>(definition)"]
  signature --> checked
  checked --> lowered["Lowered<br/>(instance)"]
  lowered --> summary["Summary<br/>(function)"]
  summary --> optimised["Optimised<br/>(function)"]
  optimised --> emitted["Emitted<br/>(function)"]
  emitted --> linked["Linked<br/>(roots)"]
  linked --> ran([Run, or tests' outcomes])
```

Every box is a question. An arrow is a read. Nothing reads backwards but `Checked`, which reads the `Signature` of the
definitions a definition names, never its own.

# Modules

A module is how a program's author draws boundaries: what is private, what is exported, and what a name means in a
file. The compiler needs it for exactly that, and it is one question, `Declared`, answered from syntax before any
type is known: the names a module defines, which of them it exports, what it imports and under what names, and the
keywords and instances those imports put in scope.

After `Declared` has turned the names a definition writes into the definitions they mean, no stage has a module in
it. A definition is checked against the signatures of the definitions it names, whichever modules they are in. Code is
generated for a function and linked by name. An importer does not depend on a module, only on the definitions of it
that it uses, so a change to one export reaches the code that names that export and no other.

The one thing a module still decides after that is order: a module's top-level values are built, and a script's
statements run, in the order the module writes them and after those of the modules it imports. `Declared` gives that
order, and the linker writes the start function from it.

Nothing in the design needs modules' imports to be free of cycles: a group of definitions that call each other is
checked together wherever they are written. The language reports an import cycle today, and whether it should is a
question about the language, not about this design.

# Names

A name is written `package/module.path:definition`: the package and module as an import writes them, then the
definition.

| Part | What it is | Example |
|---|---|---|
| Package | The package's name from its manifest. The standard library's is `nanyx`. A loose script's is `script`. | `warehouse` |
| Module | The module's declared name, or its file's path in the package's source directory when it declares none. | `core.money` |
| Definition | The name as its module writes it. One attached to a type has the type's name before it, and an operator is in backticks. | ``Money.`+` `` |
| Type arguments | For an instance, the types it is used at, in brackets after it as a type has its arguments. | `Deque.pushBack(int)` |
| Made-up part | For a function the compiler made up, what it was made as, after a `$`. | `total$lambda2` |

So ``warehouse/core.money:Money.`+` ``, `nanyx/deque:Deque.pushBack(int)`, `warehouse/core.money:total$lambda2`.

A function the compiler makes up belongs to the definition it was made for: a lifted lambda is its definition's name
and its place among that definition's lambdas, in source order; a specialisation, an owning entry and a second
version of a function that returns a tag each add a fixed part. A function made from a made-up one has both parts,
the outer last.

What is written is read back as the same name: an operator's backticks keep a bracket or a `$` in it from being
taken for arguments or a made-up part. That matters because a name is a question's key, and the store keeps keys as
text.

The rules:

1. A name is a function of the source alone. It does not depend on who imports the module, under what alias, in what
   order files are checked, on the machine's paths, or on the process.
2. A name is never changed to avoid a clash. Two definitions cannot have one name, because a package has one module
   of a name and a module has one definition of a name.
3. Everything that refers to a definition refers to it by name: a call in another module, a symbol in the editor, a
   function in the WebAssembly, a frame in a crash stack.

Syntax nodes are named within their definition: the definition's name and the node's place in it. An edit to one
definition then moves no node of another.

Tags, record layouts and function types are structural and are named by their structure: a tag by its name, a
layout by its fields in order, a function type by its parameters and result.

# Fingerprints

A fingerprint is the first 128 bits of the SHA-256 of a value's canonical bytes. A file's is of its text. An answer's
is of the answer as the store writes it. Every fingerprint is made with the compiler's build mixed in, so an answer of
another build is never taken.

An answer that holds types writes them canonically: type variables numbered in the order they first appear, records'
fields in name order where order means nothing. Two checks of one definition then give one fingerprint, whatever
numbers inference happened to hand out.

# Questions

A question has a kind and a key, and gives an answer. To answer it, the compiler may read files and other questions'
answers, through the engine, and nothing else: no global table, no cache of its own, no clock.

| Question | Key | Answer | Reads |
|---|---|---|---|
| `Parsed` | file | Its syntax tree and syntax errors | The file's text |
| `Declared` | module | The names it defines, exports and imports; what its imports put in scope; the order of its top-level values | `Parsed` of its files, and `Declared` of the modules it imports |
| `Checked` | definition, or a group that call each other | Its typed body and its diagnostics | `Parsed`, `Declared` of its module, and `Signature` of each definition it names |
| `Signature` | definition | Its type and the contexts it requires, as written or, where it writes none, as its check finds them | `Declared`, and for a definition with no written type, `Checked` |
| `Lowered` | instance | Its function in the core IR; the instances it calls | `Checked` of the definition; the layouts of the types it uses |
| `Summary` | function | What a caller must know: which parameters it owns, whether it can wait, what it gives back | `Lowered`; `Summary` of what it calls |
| `Optimised` | function | Its core IR after inlining, reference counting and reuse | `Lowered`; the `Summary`, and where it inlines the `Lowered`, of what it calls |
| `Emitted` | function | Its WebAssembly bytes, with what it names left as names | `Optimised` |
| `Linked` | roots and build kind | The WebAssembly module or modules | `Emitted` of everything the roots reach |
| `Outcome` | test | Whether it passed, and what it wrote | `Linked` for that test's reach |

What a signature leaves out matters as much as what it holds. It has no body and **no source positions**: a position
changes when any line above it does, and a signature that held one would change with every edit. A diagnostic that
points at another definition asks for its file's `Parsed` when it is written, not when the code that names it is
checked. A definition with a written type has a signature that needs no check at all.

## The engine

The engine answers questions. It is the only thing that keeps work, and it keeps all of it the same way.

With each answer it keeps the answer's fingerprint and the list of what answering it read: each question read and the
fingerprint its answer had. To answer a question it already has an answer for:

1. For each thing the answer read, in the order it was read, find that question's answer now, by this same procedure.
2. If every one has the fingerprint it had, the kept answer stands. Nothing is worked out.
3. Otherwise work the answer out again, recording what it reads. If its fingerprint comes out as before, everything
   that read it still stands.

The third step is what makes an edit cheap. Changing a function's body changes its `Checked` answer, so its
`Signature` is worked out again; the body's type is the same, so the signature's fingerprint is the same; so the
kept `Checked` answer of everything that names it stands, having been asked nothing more than one comparison. And
when a type does change, only the definitions that name that definition are checked again, not everything that
imports its module.

Questions are pure, so any number are answered at once, on as many threads as the machine has. One question is
answered once at a time: a second asker waits for the first. A cycle of questions is an error in the compiler, but
for the two the language allows, which are answered as groups: definitions whose types depend on each other
([Groups](#groups)), and functions whose summaries do.

## The store

Answers are kept in memory for the process, and on disk for every process.

On disk the store is a directory under the package cache, one per build of the compiler. It holds two things:

- **Answers**: for each question and key, the answer's fingerprint and the list of what it read.
- **Bytes**: each answer as its question writes it, by fingerprint. Two questions with one answer share its bytes.

To find that an answer stands takes its fingerprint and what it read, and none of its bytes. An answer's bytes are
read when the answer itself is asked for: a command that finds everything standing reads the bytes of what it prints
and of nothing else.

The directory is a few large files and not many small ones. A program of 10,000 lines has tens of thousands of
answers, and finding the top one to stand looks at most of them. Read as a file each, 20,000 files of 600 bytes took
15 s on the machine these measurements are from; read as one file, 26 ms.

So the store is **segments**. A segment is one file: answers' bytes, then an index of where each is and of the
answers. A process reads each segment's index when it opens the store, and writes what it worked out as one new
segment when it is done. A segment is written whole beside its place and renamed into it, and is never changed
after, so a reader never sees half of one and writers need no lock: two processes that finish at once each write
their own. When there are more than 16, a process writes them again as one, with the last answer to each question
and the bytes those name, and deletes the ones it read. Bytes no answer names any longer are left behind then.

A store of 50,000 answers that each read ten others is one segment of 14 MB. Opening it takes 59 ms and reading 2,000
answers' bytes from it 10 ms, in a debug build. The 59 ms is all index, read whole; it is the first thing to look at
if a cold command's time is the store's.

The standard library and the packages the compiler ships are published as a store that is already full, built with
the compiler and read after the user's own. It replaces `checked-library.bin`: where that holds every module's syntax
trees to be compiled again, this holds answers, the library's `Emitted` functions among them.

# Checking

`Checked` works on one definition. Its type variables are cells that unification fills in place, kept in an array
for the length of that one check and thrown away after; what it gives back is immutable and canonical. It does not
build a list of constraints to be solved again as it grows.

Definitions are checked in dependency order. A definition with no written type gets its type from its check, which is
why `Signature` reads `Checked`.

## Groups

Two definitions may each need the other's type: `isEven` calls `isOdd`, which calls `isEven`. Neither can be checked
first, so they are checked together, as a group.

A group is a cycle among `Checked` and `Signature`: the check of one definition asks for the signature of another,
whose signature needs its check, which asks for the first's. So:

- **A written type breaks the cycle.** The signature of a definition that writes its type needs no check. If either
  of two functions that call each other writes its type, each is checked alone against the other's signature. A group
  forms only among definitions whose types are all inferred.
- **Most groups are found before checking.** `Declared` turns the names a body writes into definitions, so which
  definitions name which is known from syntax, and the cycles among those with no written type are the groups.
- **The rest are found as they happen.** A piped call such as `shape \ area` is resolved by the type of `shape`, so
  what it names is not known until the check is under way. When the check of one definition asks, through any chain
  of questions, for its own signature, the engine stops it, makes one group of every definition on the chain, and
  checks that.

A group is checked as one problem: each member starts as a type variable of its own, every body is checked against
those, and the members' types are generalised together at the end, so within its group a definition has one type,
not one for each use. The answer is the group's, kept under its members' names in order, and `Checked` and
`Signature` of each member give its part of it. An edit to one member checks the group again.

The engine knows nothing of definitions. A question may say how a group of its answers is worked out together, and
`Checked` does. A cycle whose answers on the way round are of such a question is then a group: the engine gives up
the checks it had begun, of which nothing is kept, and asks for the group's answers at once. Each is kept with what
the group read, so all of a group stand or fall together. A group met while another is worked out joins it. A group
known from syntax is asked for as one from the start, and nothing is begun and given up.

A group is of definitions, wherever they are written. One across two modules needs those modules to import each
other, which the language reports as an error today.

Values that need each other to be built, `def a = b + 1` beside `def b = a + 1`, are not a group but an error
(`NYX0115`): the question there is which is built first, not what type each has, and `Declared`, which gives the
order top-level values are built in, is what finds it.

Importing a module puts names in scope, and that is all it does. Nothing of the module is copied into the importer:
not its definitions, not their types, not its instances. A call to ``warehouse/core.money:Money.`+` `` is a reference to that name,
and the check of the caller reads that one definition's signature.

Diagnostics are part of an answer. A kept answer gives the diagnostics it gave. A command sorts what it reports by
file and position, so the order definitions were checked in never shows.

# Generating code

`Lowered` is asked for an instance: a definition at type arguments. A generic definition used at three types is three
instances, each lowered once, whichever module's code asked first. An instance belongs to no module.

`Summary` is the small answer through which one function's code depends on another's: which parameters it takes
over, whether it can stop and be resumed, the shape of what it gives back. `Optimised` reads the summaries of what a
function calls, not their bodies, except where it inlines one, and then it records that it read the body. A change to
a function's body reaches its callers only if its summary changed. Functions that call each other have summaries that
depend on each other, and are summarised as a group, each starting from the most a summary can promise and losing
what its body or its callees don't bear out, until nothing changes. A function is not inlined into a group it is in.

`Emitted` is a function's WebAssembly with every number that depends on the rest of the program left as a name: the
functions it calls, the types it uses, tags, record layouts, table slots, the addresses of its static data. Its bytes
are then a function of the function alone, which is what lets the library's be shipped.

# Linking

The linker is where a program first exists. It starts from the roots, follows the names each emitted function refers
to, and takes each function it reaches once. It numbers functions, types, tags, layouts and table slots, lays out
static data, writes those numbers into the places left for them, and writes the module's sections. It writes binary.
The text format is written only for a person to read, by `--wat`.

| | Development build | Release build |
|---|---|---|
| Used by | `run`, `test`, `--watch`, the compile server | `build --release` |
| Modules | The runtime and standard library as one module, compiled for the machine once and kept; the program as another, which imports it | One |
| Inlining | Small functions, within a package | Across the whole program |
| Unused code | Left in the library's module, which is shared | Left out |
| After an edit | The program's module is linked again from kept functions | Everything is linked again |

A test is a root. Its `Outcome` is kept by the fingerprint of the functions it reaches, so a test no changed function
reaches is not run, and a test marked `#io` is always run.

# The rules

These are what keep the design from eroding. A change that needs to break one changes this page first.

1. **One way to keep work.** Nothing but the engine remembers an answer. No stage has a cache of its own.
2. **Stages meet only through questions.** A stage does not read another's data structures, only its answers.
3. **A module is scope and nothing else.** After `Declared`, no question has a module for its key, and no answer is
   a module's.
4. **A question reads through the engine.** What it didn't read through the engine, the engine can't know it
   depends on, and its answer will be kept when it shouldn't be.
5. **An answer is immutable and canonical.** Mutable state lives inside the answering of one question.
6. **One name.** Nothing is renamed, and nothing is identified by a number handed out at run time.
7. **No whole-program pass in a development build.** If a pass needs to see every function, it is a `Summary`.
8. **A stage that moves is deleted where it was.** The old path and the new do not both stay.

# Guards

The compiler is being rebuilt for speed, and speed is lost a little at a time, by changes that each look harmless.
Three guards are in place from the first stage, because they are far harder to add to a compiler that has already
slipped.

**Budgets.** For a fixed set of scenarios, what the compiler may work out is written down, and a test fails when it
works out anything else. Work is counted, not timed: how many answers of each kind the engine worked out
(`Engine.Measure`). A count is exact, so a budget test fails on any machine, every time, or never. The budgets are in
files of their own (`*.budgets`, read by `Budget.read`), a scenario and the kinds of answer it may work out:

```text
[an edit to one function's body]
Parsed 1
Checked 1
Signature 1
Lowered 1
Optimised 1
Emitted 1
```

A kind a scenario doesn't list may not be worked out at all, and working out less than the budget fails too, so the
file always says what happens. A change that makes an edit reach further, or less far, changes the file in the same
pull request, where the reviewer sees it. Each stage adds its scenarios as it lands: hello world, a cold check, an
edit to a body, an edit to a signature, an edit to a file nothing imports, a test run after each.

**The rules, checked.** What can be checked of [the rules](#the-rules) is, by tests:

- What an engine keeps through a run of changes has the fingerprints an engine that starts from the last of them
  works out: a kept answer is never different from a fresh one.
- The same questions of the same inputs give the same fingerprints in two processes: no answer depends on the order
  things were asked in, on a number handed out as it ran, or on the machine.
- A build from the store is the bytes a build from nothing is.
- No stage holds a table of its own that outlives the answering of a question: the sources of the stages built on
  the engine are searched for the ways of making one.

**Time, on one machine.** A count doesn't see a stage that does the same work more slowly. After each merge to `main`,
a job builds the commit before and the commit after, runs both by turns on one runner, and says where a command got
slower by more than the run's own noise. It reports and blocks nothing: a time is never exact, and a guard that fails
by chance is soon ignored. The release timing ([Release timing](../deep-dives/releases#release-timing)) charts each
release, with the goals at the top of this page as lines to be under.

Budgets and the rules' tests are ordinary tests: they fail the suite. The timing never does.

These guard the first half of [the principle](#the-principle), how fast a development build compiles. Nothing yet
guards the second, how fast a release build's program runs: that wants programs that are run and timed for each
release, beside the compile times, and is not built.

# What it replaces

| Today | In the design |
|---|---|
| `ImportMerging`, `MergedImports`, a module's `Inlined` items and types | `Declared` for what is in scope; `Signature` for each definition named; references by name |
| `CheckedModule`, `TypedModule`: a module as the unit that is checked, kept and handed to the backend | `Checked` answers, a definition each |
| `ModuleLinking.inlinedRenames`, `ownRenames`, `ShadowedContexts` | One name for each definition |
| `ModuleLinking.reachedItems`, once per module | Reachability at the link, once |
| Node and symbol ids from process-wide counters | Names, and places within a definition |
| `checked-library.bin`, `CheckedPackages` | The shipped store, and the store |
| `checkedSourceFiles`, `KeptCompiles`, `LowerCache`, `InlineCache`, `EmitCache`, `FunctionMemo`, `LastBuild`, the assembler's kept fields and bodies | The engine |
| The compile server, as the only way to be warm | The store on disk; a server only saves the process's start |
| `Solving`, a module's constraints solved again as they grow | `Checked`, a definition at a time, with cells filled in place |
| Text joined, pruned, parsed and assembled | The linker |

The lexer, the layout pass, the parser, the type system's rules, the desugaring, the core IR and its passes, the
runtime and the tests stay.

# The order of work

Each stage is done when what it replaces is gone and the tests pass. Where a stage replaces a computation, the old
and the new run side by side across the whole test suite first, and must agree.

| Stage | What is built | Done when |
|---|---|---|
| 0. The spine | Names, fingerprints, the engine and the store, as new code with its own tests. Nothing uses them yet. | The engine answers, keeps, checks and cuts off as this page says, in memory and from disk, on questions made up for its tests. |
| 1. Names | Every definition has its name, and the backend uses it. | `inlinedRenames`, `ownRenames` and renaming by import are gone. |
| 2. Imports are scope | `Declared`, `Checked` and `Signature` as questions, `Checked` a module's definitions at a time for now, around today's checker. An import puts names in scope and copies nothing. | `ImportMerging` and `Inlined` are gone; the root gathers the program. |
| 3. Cut-off and the store | Answers are kept on disk and stand while their reads do. | `checkedSourceFiles`, `KeptCompiles` and the checked library's modules are gone. An edit that changes no type rechecks the definitions of one file. |
| 4. Functions as answers | `Lowered`, `Summary`, `Optimised` and `Emitted` as questions; emit leaves names in. | The backend's caches are gone. The library's functions are shipped. |
| 5. The linker | Linking, binary out, the two kinds of build. | The text is no longer the route to a binary. `nanyx hello` compiles its own line. |
| 6. Checking by definition | `Checked` on one definition, with cells filled in place. | `Solving`, `CheckedModule` and `TypedModule` are gone. An edit to one body checks one definition. |

## Stages 1 and 2, in steps

Stage 1 was to give every definition its name and have the backend use it, before stage 2 changed what an import
does. Its first part is done: a definition's name is found from its file, and an imported definition goes to the
backend under it ([Built so far](#built-so-far)). The rest of it is done with stage 2, not before it, for this
reason.

Today a definition is renamed at every level of import. A module holds a copy of everything it imports, under the
names its own imports gave them, and its importer copies that and renames it again. Naming the root's own
definitions, the standard library's and those attached to types within that scheme means changing each of those
renamings, and their tables. Tried for the root's own definitions alone, it failed 1,435 tests from six causes, each
a fix to code that stage 2 deletes. Stage 2 has the root gather the program once, which is one place to name it.

What an import brings in today is two things, and stage 2 separates them:

- **Scope**: the names it puts in reach, with their symbols and types, and its types, contexts and units. The check
  of the importer needs these.
- **Program**: the imported definitions themselves, their types by node, the instances their calls found, their
  tests and component exports. Only the backend needs these, and only for the root. They are what is copied and
  renamed at every level.

| Step | What is done | Done when |
|---|---|---|
| 2.1 Made-up functions | The functions the backend makes for a definition are named from the definition's name and a made-up part, `total$lambda0`, not by putting text around it, `__lambda_total_0`. What reads such a name back, as a crash's stack does, reads the parts. | A definition's name can be any text without `$`, and stacks, coverage and `dbg` show it as written. |
| 2.2 A module's own program | For each checked module, its own definitions as the backend takes them: each under its name, each reference written as the name of what the checker resolved it to, and a reference the compiler made up, such as `__less`, by a table of the library's names. Worked out from the module alone, whoever imports it. | It exists beside what there is, and for each program of the suite, gathered over the modules the root reaches, it has the definitions the root has today, one for one. |
| 2.3 The root gathers | The backend is given the gathered program. The standard library's definitions, the root's own and those attached to types have their names by it, and an instance finds an attached definition by its type's name, which is its module's too. | The suite passes on the gathered program. |
| 2.4 Imports are scope | The program half of an import is deleted: `Inlined`, the renames, `OwnRenames`, `WrittenNames`, the block-name tables, and their merging. | `ImportMerging` holds scope alone. This is the rest of stage 1. |
| 2.5 Questions | `Declared`, `Signature` and `Checked` are asked through the engine, `Checked` a module's definitions at a time, with budgets for an edit to a body and to a type. | `ImportMerging` is gone. This is the rest of stage 2. |

Steps 2.1 to 2.3 change no one's check and are each compared with what they replace across the suite. Step 2.5 is
where the engine first answers the compiler's questions.
# Built so far

- **The engine, in memory** (`compiler/Nanyx.Engine`, the first half of stage 0): `Fingerprint`, `Question`, `Input`
  and `Engine`, which answers a question, keeps the answer with what it read, finds a kept answer to stand or works
  it out again, cuts off where an answer comes out as it was, answers one question once however many ask at once, and
  reports a question that asks for itself, in one asker or between two, as a cycle. A question is handed the `Asker`
  it asks through, so work that moves to another thread still asks through it. Nothing in the compiler uses it yet.
- **Groups** (in the engine): a question may give a way to work a group of its answers out together. A cycle among
  such answers, through whatever other questions, is worked out that way and not reported; the group grows if it
  meets more of itself; a question that knows its group from the start asks for it as one. Two tasks that each begin
  one of a group both get its answers. `groups.budgets` holds what a group may work out as it forms, stands, changes
  and breaks. With this, stage 0 is built.
- **Names** (`Nanyx.Name`, in `compiler/Nanyx.Parser`): the type, how it is written and how it is read back. Nothing
  makes one from a program yet; that is stage 1.
- **A name for each definition** (`DefinitionNames`, the first step of stage 1): the name of a definition, found
  from its file alone: the package from its manifest, `nanyx` for the standard library's or `script` for a file in
  none; the module it declares, or a block's; the definition with its operators in backticks.
  Naming every definition of every program the test suite compiles found no two given one name.
- **Imported definitions under their names** (stage 1): a definition of a module that isn't the standard library's
  goes to the backend under its name, however it is imported, so it is in a program once
  ([Compilation](../deep-dives/compilation)). Still named as before: each module's own definitions where it is the
  program's root, the standard library's, those attached to a type, and those of the imports the compiler writes
  itself. They are named with stage 2 ([Stages 1 and 2, in steps](#stages-1-and-2-in-steps)).
- **Made-up functions** (`Nanyx.MadeFunctions`): the functions the backend makes for a definition are named by the
  definition's name and what each was made as, `total$lambda0`, `count$rec0_go`, `double$fn`, `total$lambda0$owned`,
  `half$parts`, and a specialisation by the types it is at, each after a `#`, `id#int`. A crash's stack, coverage and
  `dbg` read the parts back, and no longer take a name apart at its underscores. The types of a specialisation
  are the backend's, written as it writes a type into a name, not yet the type arguments of a definition's name.
- **The store on disk** (`Store`, in the same project): segments, as [The store](#the-store) describes them. A
  question says how its answer is written as bytes (`Form`) and its key as text (`Key`); an answer's fingerprint is
  of those bytes. An engine given a store keeps each answer it works out there, and takes from it an answer it
  doesn't have: what it read first, and its bytes only if it is asked for. A second process over a saved store has
  budgets of its own (`store.budgets`). Not built yet: the store of the standard library that ships with the
  compiler, choosing the directory by the compiler's build, and forgetting the answers of definitions that are gone.
- **Budgets** (`Budget`, in the same project, and `engine.budgets` beside its tests): the file's format, the check
  that says what differs and what the budget would be, and the first budgets, over the engine's own made-up
  questions. The test that a kept answer is what a fresh engine works out is there too. The timing job after each
  merge is not built yet.
- `--timings` names each step of each phase, which is how every stage here is measured
  ([Timings](../standard-tools/command-line#timings)).
- The checked library says where each module's nodes and contexts are without the module being read, and the
  backend's passes hand a function on as the object they were given
  ([Standard library implementation](../deep-dives/standard-library-implementation),
  [The command line](../deep-dives/command-line)). Both are steps towards answers that stand alone, made inside
  today's shape, and both go when stages 3 and 4 land.

# Open questions

- **A loose script's module.** A script has no package and often no module name. Its name must be the same each
  time it is compiled, so it can't be made up afresh, and must not hold the machine's paths, which would be written
  into what is built from it. The proposal is its file's path from the script that is run, `script/lib.util:helper`,
  with the store keeping a script's answers by the folder it is in. What the path is taken from is not settled.
- **Contexts.** Ambient contexts and a context's members are woven through import merging today. With one name
  each, the renaming of a context another shadows should not be needed, but that code has not been read closely
  enough to be sure.
- **Inlining in development builds.** How small a function must be to be inlined across functions, and whether
  across modules of one package at all, is to be measured, not decided here.
- **The program's module.** One module for the program beside the library's is the first cut. Whether a large
  program should be one module per package, so that Wasmtime compiles less after an edit, depends on what stage 5
  measures.
- **The language server.** It keeps its own view of checked modules today. It should ask the same questions; when
  it moves is not placed in the order above.
- **The implementation language.** The design does not depend on F#. Its stages are functions from keys to answers,
  which is what would let one be ported. That is a question for after stage 5.
