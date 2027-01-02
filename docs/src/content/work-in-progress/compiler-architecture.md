---
title: "The compiler's architecture"
description: "The design the compiler is being rebuilt to: definitions with one name, questions with fingerprints, a store on disk and a linker, and modules as scope alone"
order: 20
---

> **Status: accepted design, 21 December 2026; revised after two reviews, 22 December 2026.** This page describes the
> compiler being built, not the one that runs today, which [Compilation](../deep-dives/compilation) describes.
> [Built so far](#built-so-far) says what of it exists. As each stage lands, its part moves to the Deep dives section
> and leaves this page.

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

The third is met today, by another road. A command that finds every file its last run read unchanged uses what that
run kept (`KeptRun`), and takes 57 ms for a one-line script and 64 ms for a package of 10,000 lines on the machine the
releases are timed on ([Release timing](../deep-dives/releases#release-timing)). The design keeps that road, as the
engine's own ([The short way](#the-short-way)), and is not to make it slower.

It is not a goal to keep the generated WebAssembly's names, the checked library's format, or any internal interface
as they are: they are free to change until 1.0. Development and release builds may differ in how they are linked,
how they are optimised and what they write.

# The principle

This design is for the feedback loop: the time from an edit to seeing what it did, in the editor, in a test's
result or in the program running. That loop is what a person writing Nanyx spends their day in, and the first two
[goals](#goals) are measures of it. Where two goods pull apart, one rule decides:

> **A development build favours how fast it compiles. A release build favours how fast the program runs.**

A development build, the debug build of other languages, is what `run`, `test`, `--watch` and the editor make, again
and again, for a person who is waiting: it is the feedback loop's build, and how long it takes to make is what it is
judged by. A release build is made once, with `nanyx build --release`, for a program that will run many times, and
is judged by how fast that program runs. Neither gives up correctness: the two run the same program to the same
result.

The two are measured as they are judged. A development build's time to compile is what the [guards](#guards) hold,
by counting what an edit works out and by timing each merge. A release build's programs are to be timed as they run,
which nothing does yet; the guards say what that wants.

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
| Module | A unit of encapsulation and of naming, and nothing more: which names a file can see, which it shows, and the first part of its definitions' names. Not a unit of checking, of code generation or of linking. A development build generated code a module at a time from 27 December 2026; since 1 January 2027 what it works out is a definition's, and a module's answers are only stored and linked together ([N5 by definition](#n5-by-definition-agreed-on-1-january-2027)). |
| Output module | A WebAssembly module the link writes. A unit of linking and of compiling for the machine, and nothing more. Which functions' code it holds is the link's choice, and need not follow any module of the source: the two share a word and nothing else. |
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
  parsed --> syntax["Syntax<br/>(definition)"]
  parsed --> start["Start<br/>(definition)"]
  parsed --> declared["Declared<br/>(module)"]
  syntax --> resolved["Resolved<br/>(definition)"]
  declared --> resolved
  syntax --> checked["Checked<br/>(definition)"]
  resolved --> checked
  checked --> signature["Signature<br/>(definition)"]
  signature --> checked
  checked --> lowered["Lowered<br/>(instance)"]
  lowered --> summary["Summary<br/>(function)"]
  summary --> optimised["Optimised<br/>(function)"]
  optimised --> emitted["Emitted<br/>(function)"]
  emitted --> reach["Reach<br/>(function)"]
  emitted --> linked["Linked<br/>(roots)"]
  emitted --> places["Places<br/>(roots)"]
  start --> places
  linked --> compiled["Compiled<br/>(linked module)"]
  compiled --> ran([Run, or tests' outcomes])
  reach --> ran
  places --> ran
```

Every box is a question. An arrow is a read. Nothing reads backwards but `Checked`, which reads the `Signature` of the
definitions a definition names, never its own. `Parsed` is a file's and `Declared` a module's: between them and the
questions that check and generate code stand the questions that cut them down to one definition
([Narrow reads](#narrow-reads)).

# Modules

A module is how a program's author draws boundaries: what is private, what is exported, and what a name means in a
file. The compiler needs it for exactly that, and it is one question, `Declared`, answered from syntax before any
type is known: the names a module defines, which of them it exports, what it imports and under what names, and the
keywords and instances those imports put in scope.

`Resolved` then turns the names one definition writes into the definitions they mean, from its module's `Declared`,
and after it no stage has a module in it. A definition is checked against the signatures of the definitions it
names, whichever modules they are in. Code is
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
and its place among that definition's lambdas, in source order; a specialisation, an owning entry and the wrapper that
lets a function be called as a value each add a fixed part. A function made from a made-up one has both parts, the
outer last.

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
| `Syntax` | definition | Its own part of its file's tree, each place counted from where the definition starts | `Declared` of its module, for which file it is in, and `Parsed` of that file |
| `Start` | definition | Where it begins in its file: the line and the column | `Declared` of its module, and `Parsed` of its file |
| `Declared` | module | The names it defines, exports and imports; what its imports put in scope; the order of its top-level values | `Parsed` of its files, and `Declared` of the modules it imports |
| `Resolved` | definition | For each name its syntax writes, the definitions it could mean, and nothing of a name it doesn't write | `Syntax`, and `Declared` of its module |
| `Checked` | definition, or a group that call each other | Its typed body and its diagnostics | `Syntax`, `Resolved`, and `Signature` of each definition it names |
| `Signature` | definition | Its type and the contexts it requires, as written or, where it writes none, as its check finds them | `Syntax` and `Resolved`, and for a definition with no written type, `Checked` |
| `Lowered` | instance | Its function in the core IR; the instances it calls | `Checked` of the definition; the layouts of the types it uses; `Start`, for a function that writes its own line |
| `Summary` | function | What a caller must know: which parameters it owns, whether it can wait, what it gives back and [in which form](#giving-back-a-tag) | `Lowered`; `Summary` of what it calls |
| `Optimised` | function | Its core IR after inlining, reference counting and reuse | `Lowered`; the `Summary`, and where it inlines the `Lowered`, of what it calls |
| `Emitted` | function | Its WebAssembly bytes, with what it names left as names | `Optimised` |
| `Reach` | function | One fingerprint, of its `Emitted` bytes and of everything it reaches | `Emitted`; `Reach` of what it names |
| `Places` | roots | The table a crash's stack, the debugger and coverage read: for each stretch of code, its file, line and column | What `Emitted` marks of each function the roots reach, and `Start` of its definition |
| `Linked` | roots and build kind | The WebAssembly module or modules | `Emitted` of everything the roots reach; `Declared` of their modules, for the order top-level values are built in; in a release build, `Places` |
| `Compiled` | a linked module, the machine, and which of Wasmtime's compilers | Its code for the machine, as Wasmtime writes it out | `Linked` |
| `Outcome` | test | Whether it passed, and what it wrote | `Reach` of the test, and of what runs around the tests ([Linking](#linking)) |

What a signature leaves out matters as much as what it holds. It has no body and **no source positions**: a position
changes when any line above it does, and a signature that held one would change with every edit. A diagnostic that
points at another definition asks where that definition is, its `Start`, when it is written, not when the code that
names it is checked. A definition with a written type has a signature that needs no check at all.

## Narrow reads

A question reads no more than it uses. The engine compares whole answers, so a question that read a file's `Parsed`
would be worked out again after any edit to that file, and one that read a module's `Declared` after a definition
was added to that module or to any module it imports. Read by `Checked`, those two would have an edit to one body
check every definition of its file, and a new export of a widely imported module check every definition of every
module that imports it, which is the recheck of 62 files in 77 that this design is to end.

So two questions stand between them and everything after:

- **`Syntax`** gives one definition's part of the tree, with each place counted from the definition's start. An
  edit above a definition, or to another definition of its file, leaves its `Syntax` as it was.
- **`Resolved`** gives what the names one definition writes mean. A definition added to a module, an export or an
  import that this definition doesn't name, leaves its `Resolved` as it was.

Both are cheap. Both are worked out again after most edits, for every definition of the file or module, and nearly
all come out as they were, so everything after them stands. `Checked`, `Signature` and every question after them up
to the link read neither `Parsed` nor `Declared`. Besides these two, `Parsed` is read by `Declared` and `Start`, and
`Declared` by `Start`, by the `Declared` of a module that imports it, and by `Linked`, for the order top-level values
are built in.

What a check finds by a type it has only just worked out is narrow too, and needs no question with a module in its
key. A piped call `shape \ area` writes the name `area`, so `Resolved` holds what `area` could be: each definition
of that name that a module in scope attaches to a type. The check chooses among them by the type of `shape`. A
type's own definitions are in scope wherever its values are, whatever is imported, and their names follow from the
type's (`warehouse/shapes:Shape.area`), so the check asks for the `Signature` of that name. That there is no such
definition is an answer like any other, kept and compared like any other: when one is added, the check that asked
and found none is worked out again. A context's instance is found in the definition's own scope, a `use` around the
call or a context its type declares, or is built from attached definitions found the same way. So a definition
attached to a type reaches the checks that write its name or asked for it, and no others.

The same holds after checking. **No answer holds a place in a file unless it asked `Start` for it.** A diagnostic, a
function's code and what it marks for a crash's stack hold a definition's name and a place within it. `Start` gives
where a definition begins in its file, and changes for every definition below an added line, so few things may read
it:

- A command that shows a diagnostic asks it for that diagnostic's definition.
- `Places`, the table a crash's stack, the debugger and coverage read, asks it for each definition the roots reach.
  In a development build the table is an answer of its own, asked for when a stack is shown, a breakpoint is set or
  coverage is written, and it is no part of the module: a module that held it would be compiled for the machine
  again for a blank line. The tests' table, which says where each test is, is beside the module in the same way. A
  release build runs where the source is not, so its link writes both into the module, as today.
- A function that writes its own file and line, as one with a `dbg` in it does, asks it when it is lowered, and is
  lowered again when the lines above it move. No other function is.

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

A fingerprint is of the answer written out, and writing an answer out may cost as much as working it out. So it is
worked out the first time it is needed and not before: when the answer is worked out again and something that read
it is looked at, which is the third step, or when the answer is kept in the store. What read an answer writes down
the fingerprint it had without having it worked out, and an answer that is the same object then and now has the
fingerprint it had. An answer nothing works out again, in a process that keeps no store, is never written out
(`Features/Engine/LazyFingerprintTests.fs`).
Looking costs something too. The first step, followed from a command's question, reaches most of what the store
holds, and each look is a comparison whatever it finds. Four things keep that small:

- **The short way.** A command that finds its inputs as they were looks at nothing else, and doesn't open the
  store ([The short way](#the-short-way)).
- **Shipped answers stand.** An answer of the store the compiler ships ([The store](#the-store)) was made from the
  library that build of the compiler has, and is right for it. It is taken without what it read being looked at, so
  no command reads or fingerprints the standard library's source. The one process where that is wrong is one that
  has been given other text for a library file, as the editor has while a library file is open and unsaved. There,
  the shipped answers are looked at like any others, as today's checked library is used for a module only with the
  source it was checked from.
- **A process that goes on asks forward.** A watching command, the compile server and the editor are told which
  inputs changed. The engine keeps, with each answer, the answers that read it, and after a change looks again only
  at what the changed inputs reach that way. What they don't reach stands unlooked at, so an edit costs by what it
  touches and not by the size of the program. A command in a process of its own has no such list to start from, and
  looks from its question down, as above.
- **A key is a handle within a process.** A key is written out as text once, when the engine first meets it. After
  that the engine knows it by a number of its own, and what an asker read is a list of those. The numbers never
  leave the process: an answer, a fingerprint and the store hold names ([rule 6](#the-rules)).

An asking can be given up. When an input changes while a command's question is being answered, as it does at each
keystroke in the editor, the engine stops that work at the next thing it asks, and gives the command nothing. An
answer finished by then may have read some inputs as they were before the change and some as they are after. It is
kept all the same, because it is kept with the fingerprint of each thing as it read it: the next asking finds a read
that no longer matches, and works the answer out again. Without this the editor waits out a check of text that is no
longer there.

Questions are pure, so any number are answered at once, on as many threads as the machine has. One question is
answered once at a time: a second asker waits for the first. A cycle of questions is an error in the compiler, but
for the two the language allows, which are answered as groups: definitions whose types depend on each other
([Groups](#groups)), and functions whose summaries do.

The threads are a command's, not a question's. The engine tells two askers that wait for each other from a cycle
only where each is a task of its own, and a question is answered on the thread that asked it: one that asked through
several threads of its own would, on a cycle, wait for itself for ever where it should report one or make a group.
So a command that needs many answers asks for them together, each as a task (`Engine.AskAll`). A question that reads
many is asked after the command has asked for those: `Linked` reads every function's `Emitted`, the link before says
which functions those are likely to be, and the command asks for them together and then for `Linked`, which finds
them standing. Without that, a build from nothing emits on one thread.

### The short way

A command's own question is kept apart from the rest: in a small file of its own, with every input its answer
reached, through whatever questions, each with its fingerprint. The inputs are the files read, which files each
package has, its manifest and lockfile, any manifest above it, and the command's options. The list is made when the
command is done, by walking once down what its answer read.

A command reads that file first, and then those inputs. If each is as it was, the answer stands, and the store is
not opened. This is sound for the reason every kept answer is: questions are pure, so an answer whose every input is
unchanged is unchanged. It is the first step of the engine's procedure asked of the leaves alone, and it costs by the
number of files, not of answers.

It is `KeptRun` made the engine's own, which is why it is no second way to keep work. Two things change. A kept
answer holds its diagnostics, so a build that warned is kept too, and says its warnings again. And when an input has
changed, the command goes on through the engine and finds most answers standing, where today it starts from nothing.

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

**A store can say that it has not kept a thing, and nothing worse.** No file in it can fail a command. A file that
is no sound segment, cut short or with an index that doesn't hold together, is passed over and removed. Bytes that
can't be read, or that are not the bytes their fingerprint is of, are bytes the store doesn't have, and the answer
is worked out again. A file left by a process that stopped while writing is removed once it is an hour old.

A store of 50,000 answers that each read ten others is one segment of 14 MB. Opening it takes 59 ms and reading 2,000
answers' bytes from it 10 ms, in a debug build. The 59 ms is all index, read whole; it is the first thing to look at
if a cold command's time is the store's. A command with nothing changed never pays it
([The short way](#the-short-way)); a command after an edit does, and it is more than a quarter of what that command
is given.

Two answers are large, and every edit replaces them: `Linked`, a whole module, and `Compiled`, its machine code,
which is several times the module's size. Written into segments they would be megabytes at each edit, written out
again whenever the segments are made one. So they are kept apart: a file each for each root's, written beside its
place and renamed into it, with only the fingerprint in a segment. A process that goes on uses what it has in memory
and writes them when it falls idle or ends, not at each edit.

The standard library and the packages the compiler ships are published as a store that is already full, built with
the compiler and read after the user's own. It replaces `checked-library.bin`: where that holds every module's syntax
trees to be compiled again, this holds answers, the library's `Emitted` functions among them. Its answers stand
without being looked at ([The engine](#the-engine)): what they read is kept for the tests that build it, not for a
command to follow.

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
- **Most groups are found before checking.** `Resolved` turns the names a body writes into definitions, so which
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
over, whether it can stop and be resumed, the shape of what it gives back and, for a tag,
[the form it gives it in](#giving-back-a-tag). `Optimised` reads the summaries of what a
function calls, not their bodies, except where it inlines one, and then it records that it read the body. A change to
a function's body reaches its callers only if its summary changed. Functions that call each other have summaries that
depend on each other, and are summarised as a group, each starting from the most a summary can promise and losing
what its body or its callees don't bear out, until nothing changes. A function is not inlined into a group it is in.

`Emitted` is a function's WebAssembly with every number that depends on the rest of the program left as a name: the
functions it calls, the types it uses, tags, record layouts, table slots, the addresses of its static data. Its bytes
are then a function of the function alone, which is what lets the library's be shipped.

## Giving back a tag

A tag with a payload is a cell on the heap, and a caller usually takes it apart at once. Today a function whose tag
some caller takes apart is compiled as two: one that gives the tag's parts, its code and its payload, and one that
calls that and builds the cell
([Returning a tag without its cell](../deep-dives/memory-management#returning-a-tag-without-its-cell)). Whether there
are two depends on every caller in the program, which no `Summary` can read.

Here **a function has one form**. It gives its tag as parts or whole, its `Summary` says which, and every direct
caller adapts. The parts travel as they do today: the code is the result, and the payload is left in a global for the
caller to read before it does anything else. In a development build the library's module and the program's share those
globals.

A function gives **parts** when, at each place its body ends, it does one of these:

- makes the tag there;
- gives a tag that has no payload;
- never returns, as a `crash` doesn't;
- tail-calls a function that gives parts, whose payloads are held as its own are.

Otherwise it gives the tag **whole**. So these do:

- a function that passes on a tag it was given, or read from a record or a list, which taking apart would only have
  a caller that keeps it build again;
- one that tail-calls a function value, or a function that gives its tag whole;
- one that can wait, since its caller reads the result only when it carries on, and another call may have written
  over the global by then;
- one that reads a cached value.

A function whose tags are never on the heap, because their payloads are packed or they have none, has nothing to
choose.

A caller that matches on the parts allocates nothing. One that keeps the tag, or passes it on, builds the cell
itself, where it needs it. A caller given a whole tag uses it as it is.

**Where the caller can't see the function**, the tag is whole. All function values of one type are called alike, and
so are a context's members passed as values, and the host knows nothing of parts. So a function that gives parts and is
used as a value, or exported to the host, has a wrapper that calls it and builds the cell, made only for that use. A
function used as a value has a wrapper today, `half$fn`; here that wrapper builds the cell too.

**Tail calls keep their guarantee**, that a call in tail position uses no stack
([Tail calls](../deep-dives/tail-calls)). A caller that has to turn one form into the other does it after the call, so
that call is not a tail call and keeps a frame. By the rule above, a function that gives parts tail-calls only
functions that give parts, so the only such frame is where a whole-giving function, or a wrapper, calls a parts-giving
one. From there no chain of tail calls leads back to a function that gives its tag whole, so a chain keeps one such
frame at most, however long it runs. Today's second versions follow the same rule: a function that breaks it has none
([Returning a tag without its cell](../deep-dives/memory-management#returning-a-tag-without-its-cell)).

Functions that tail-call each other are summarised as a group. Each starts as giving parts, the most a summary can
promise, and one that ends in a way the rule doesn't allow gives its tag whole, and so does each that tail-calls it.

**The form is no part of the `Signature`**, which holds nothing of a body, so a change of form checks nothing again.
It is in the `Summary`, so an edit that changes it has the function's direct callers optimised and emitted again, and
goes further only where a caller tail-calls it and changes form too. Both kinds of build choose by the same rule.
Choosing by the type alone would spare a development build even that, but a function that tail-calls a function value
would then have to give parts, and would lose its tail call.

# Linking

The linker is where a program first exists. It starts from the roots, follows the names each emitted function refers
to, and takes each function it reaches once. It numbers functions, types, tags, layouts and table slots, lays out
static data, writes those numbers into the places left for them, and writes the module's sections. It writes binary.
The text format is written only for a person to read, by `--wat`.

| | Development build | Release build |
|---|---|---|
| Used by | `run`, `test`, `--watch`, the compile server | `build --release` |
| Modules | The runtime and standard library as one module, compiled for the machine once and kept; the program as another, which imports it | One |
| Inlining | Within a source module; a specialisation into the module that asked for it; a function of a few instructions wherever it is called | Across the whole program |
| Unused code | Left in the library's module, which is shared | Left out |
| Numbers | The library's are fixed; the program's come after them | Given together, as tightly as they fit |
| What the program sees of them | Nothing | Nothing |
| Compiled for the machine by | Winch, Wasmtime's one-pass compiler, where it can be used; Cranelift without its optimisations elsewhere | Cranelift, optimising, wherever the compiler compiles it itself |
| The table of places | An answer beside the module, asked for when it is needed | A section of the module |
| After an edit | The program's module is linked again from kept functions | Everything is linked again |

**Output modules are the link's own, and need not follow the source's.** Which output module a function's code is
written into is decided at the link, by a rule that is the link's and a question of its own. Nothing before the link
knows it: an `Emitted` function names what it calls, and never where that is. Whatever the rule starts as, one output
module for the whole program or one for each module of the source, it is free to become another without a stage
before the link changing: a module's tests apart from the code they test, a package's dependencies apart from the
package, what was lately edited apart from what was not. Three things hold whatever the rule is:

- Imports between output modules make no cycle. A call that would close one goes through the shared table.
- Where a function is written follows from the function and the rule, not from the rest of the program, so an
  edit moves no function it didn't touch. A rule that goes by what was lately edited is a watching process's alone.
- The program can't tell. It prints the same however it is split, as it does under either kind of build
  ([rule 10](#the-rules)).

`Linked` and `Compiled` are then answers for an output module, not for a program, and an edit links and compiles
again only the output modules whose functions it changed.

**Numbers in a development build only grow.** The library's module is compiled for the machine before any program
is known, so nothing in it can wait for a program's link. Its functions, types, tags, layouts, table slots and
static data have the numbers the library's own link gave them, the same under every program. A program's link gives
numbers to what the program adds, after those: its table slots after the library's, its static data above the
library's, and where the heap begins as a global the library's module imports. A tag or a layout the library has
too keeps the library's number. A release build is one module and numbers everything together.

**No number the link hands out can be seen by the program.** The two kinds of build number differently, and one
build numbers differently after an edit somewhere else, so a number a program could see would be a way for the two
to differ, and for a test to change with nothing it reaches changed. Today one can be seen. Tags are numbered from
1, in name order, over the whole program; a tag's hash and its place in the compiler's own order are its number;
and a map's walk follows its keys' hashes ([Maps and sets](../deep-dives/maps-and-sets)). Under this page a map with
tags for keys would walk in one order in a development build and another in a release build, and a tag added in one
file, which moves the number of every tag that sorts after it, could change what a test of another file prints. So a
tag's hash comes from its name, not its number, and so does its place in that order
([Open questions](#open-questions) has how). Layouts, table slots and addresses are not known to be seen by a
program; the guard that a development build and a release build print the same ([Guards](#guards)) is what says so.

**`Compiled`** is a linked module as Wasmtime writes its machine code out, for one machine, one version of Wasmtime
and one of its compilers. It is an answer like any other, so a `run` of a program nothing has changed in compiles
nothing for the machine, and the library's module is compiled once for each build of the compiler.

A development build is compiled by Winch, which writes machine code in one pass over the WebAssembly and optimises
nothing. On WebAssembly of the backend's own shape it compiled five to seven times faster than Cranelift, and its
code ran small loops 1.15 to 1.5 times slower. Cranelift without its optimisations compiled 1.3 to 1.4 times faster
than with them, which is not enough: the 0.24 s an edit costs here today would still be most of what an edit is
given. One Wasmtime engine has one compiler, so the library's module is Winch's too. Where Winch can't be used, on a
machine it has no code for or under a command that needs what it lacks, the build is Cranelift's without its
optimisations. [Open questions](#open-questions) has the measurements and what is still to be confirmed.

A test is a root. Its `Outcome` reads two fingerprints. One is its own `Reach`, of every function the test reaches;
a test of rows reaches what calls it with each row's values too. The other is the `Reach` of what runs around the
tests: everything the start function reaches that is no test's, which is the test host's code and the building of
every top-level value. So a test is run again when a function it reaches changes, and every test is when the code
around them does. The start function itself and the dispatchers that choose a test by its index are in neither,
since the compiler writes them from the list of tests: a test added or taken away runs no other. This is what
`TestChanges` works out today, in memory, for a watching command. As answers, it holds in a new process too.

Not every outcome is kept. A test that failed is run again, as today, and so is one marked `#io`. Functions that
call each other have a `Reach` that depends on each other's, and are answered as a group, as their summaries are.

`Outcome` does not read `Linked` or `Compiled` as a question reads. Both change with every edit, and a test that
read either would run after every edit. The test's run uses the compiled module through an asking that is not
written down among what the answer read (`Asker.Use`), the one place work is used without being read
([rule 4](#the-rules)), and the only place the rules' test lets that asking be written. It is sound because the two
`Reach`es stand for everything of that module a test can see; a thing a test could see that they left out would be
a bug in `Reach`, and the test that a kept answer is what a fresh engine works out is what finds it.

# The rules

These are what keep the design from eroding. A change that needs to break one changes this page first.

1. **One way to keep work.** Nothing but the engine remembers an answer. No stage has a cache of its own.
2. **Stages meet only through questions.** A stage does not read another's data structures, only its answers.
3. **A module is scope and nothing else.** After `Declared`, no question has a module for its key, and no answer is
   a module's. An output module is the link's, and is no module of the source ([Linking](#linking)). Two things
   break this for now, each named where it is made and each to go: what a module shows
   ([Step 2.5, in steps](#step-25-in-steps)), and, in the backend, what is still kept a module at a time while
   its answers are made a definition's: a module checked again is lowered again whole, and the kept lowering
   goes by the modules an edit reaches, until a function is an answer
   ([N5 by definition](#n5-by-definition-agreed-on-1-january-2027), D3).
4. **A question reads through the engine.** What it didn't read through the engine, the engine can't know it
   depends on, and its answer will be kept when it shouldn't be. A test's run, which uses its module through an
   asking that isn't written down, is the one exception ([Linking](#linking)).
5. **An answer is immutable and canonical.** Mutable state lives inside the answering of one question.
6. **One name.** Nothing is renamed, and no answer, fingerprint or stored key holds a number handed out at run time.
   The engine may know a key by a handle of its own, inside one process. Two of the backend's inputs break this
   until its answers are stored (D6), and are in no store meanwhile: a module's check and the program's layouts
   are each known by a number of the process's.
7. **No whole-program pass in a development build.** If a pass needs to see every function, it is a `Summary`.
8. **A stage that moves is deleted where it was.** The old path and the new do not both stay. One pair stays
   until a function is an answer (D3): what a definition shows is the engine's answer where another module's
   function reads it, and the program's table where one of its own module does.
9. **A question reads no more than it uses.** Between a file's `Parsed` or a module's `Declared` and the questions
   that check and generate code stand the questions that cut them down to one definition. No answer holds a place
   in a file unless it asked `Start` for it.
10. **The link's numbers are its own.** A program can't see a number the link hands out, so the two kinds of build,
    which number differently, print the same.

# Guards

The compiler is being rebuilt for speed, and speed is lost a little at a time, by changes that each look harmless.
Three guards are in place from the first stage, because they are far harder to add to a compiler that has already
slipped.

**Budgets.** For a fixed set of scenarios, what the compiler may work out is written down, and a test fails when it
works out anything else. Work is counted, not timed: how many answers of each kind the engine worked out
(`Engine.Measure`). A count is exact, so a budget test fails on any machine, every time, or never. The budgets are in
files of their own (`*.budgets`, read by `Budget.read`), a scenario and the kinds of answer it may work out:

```text
[an edit to the body of one function in a file of twelve, which one function calls and doesn't inline, which one test calls]
Parsed 1
Syntax 12
Declared 1
Resolved 1
Checked 1
Signature 1
Lowered 1
Summary 1
Optimised 1
Emitted 1
Reach 3
Linked 1
Compiled 1
Outcome 1
```

`Syntax` is 12 because each definition of the file is cut out of the new tree. Eleven come out as they were, which
is why nothing after it is more than 1. `Declared` is worked out again and comes out as it was. `Reach` is 3: the
function, its caller and the test. A caller that inlined the function would be optimised and emitted again too.
`Start` and `Places` are not there: the test passed, so no stack was shown and nothing asked where anything is.

A kind a scenario doesn't list may not be worked out at all, and working out less than the budget fails too, so the
file always says what happens. A change that makes an edit reach further, or less far, changes the file in the same
pull request, where the reviewer sees it. Each stage adds its scenarios as it lands: hello world, a cold check, an
edit to a body, an edit to a signature, an edit to a file nothing imports, a test run after each. A command run
again with nothing changed has one, which may work nothing out and may not open the store
([The short way](#the-short-way)). The edits that find a read that is too wide ([Narrow reads](#narrow-reads)) each
have one too:

- a definition added to a module many import, and an export added to one;
- a definition attached to a type, under a name no other definition writes;
- a blank line added at the top of a file;
- a comment that is no definition's, edited.

Each of those may check no definition but one that was added, emit nothing, and compile nothing for the machine. A
comment edited inside a body moves the places within that one definition, and may check it and no other.

**The rules, checked.** What can be checked of [the rules](#the-rules) is, by tests:

- What an engine keeps through a run of changes has the fingerprints an engine that starts from the last of them
  works out: a kept answer is never different from a fresh one.
- The same questions of the same inputs give the same fingerprints in two processes: no answer depends on the order
  things were asked in, on a number handed out as it ran, or on the machine.
- A build from the store is the bytes a build from nothing is.
- No stage holds a table of its own that outlives the answering of a question: the sources of the stages built on
  the engine are searched for the ways of making one, and for an asking that isn't written down outside a test's
  run.
- A development build and a release build of each program the suite runs print the same: no number the link hands
  out, and nothing else the two do differently, is seen by a program.

**Time, on one machine.** A count doesn't see a stage that does the same work more slowly. After each merge to `main`,
a job builds the commit before and the commit after, runs both by turns on one runner, and says where a command got
slower by more than the run's own noise. It reports and blocks nothing: a time is never exact, and a guard that fails
by chance is soon ignored. The release timing ([Release timing](../deep-dives/releases#release-timing)) charts each
release, with the goals at the top of this page as lines to be under.

Budgets and the rules' tests are ordinary tests: they fail the suite. The timing never does.

Of the three, the budgets cover what is built on the engine, and the timing job is not built. What the backend keeps
outside the engine ([Step 4.3, in steps](#step-43-in-steps)) has a budget of its own kind meanwhile: the passes
count each time they make something of a function they hadn't kept (`FunctionMemo.Work`), and
`Features/Core/EditWorkTests.fs` holds what a build after an edit may make, to the number.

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
| What step 4.3 keeps by definition and by function until its units are answers ([Step 4.3, in steps](#step-43-in-steps)): `InlinedTypes.gathered`, `LambdaLifting`'s `liftedBefore` and `wrapperItems`, `KeptFacts`, the type definitions and the closures found in a definition's value (`SyntaxTree.typeDefinitions`, `closuresWithin`), each pass's `FunctionMemo.Memo` of what it reads of a function, the functions it names among them (`CoreIrReach.namesOf`), `ModulePieces`, and what is kept with a function's text (`WatUnreferenced.referencesIn`, `DataAddresses.resolveKept`, `WatSyntax.readPieces`) | The engine: each is an answer of a unit's, or of the link's |
| What the hot module keeps of the last build until units are answers ([The backend's part of step 2, in steps](#the-backends-part-of-step-2-in-steps)): `CoreIrLowerModule.Kept`, the functions a build's lowering was asked for; `KeptTail`, the tables and text a build wrote; `CoreIrCounting`'s address results of the last build's functions; the kept check of a build's root and `programsOf`; the assembler's `Edited`, the files that are hot, the rest's fields and binary and the hot module's; the runner's `keptRest`; `Package.findIn`'s package found before | The engine and the link: a unit's text is its answer, numbers are the link's, and what is hot is a rule of the link's |
| `KeptRun`: what a command made, kept with the text of every file its build read | [The short way](#the-short-way): a command's answer, kept with the inputs it reached |
| `CoreIrTagReturns`: a second version of a function that gives a tag, where a caller takes it apart | One form for each function, in its `Summary` ([Giving back a tag](#giving-back-a-tag)) |
| `TestChanges`, `WatchedTests`: which tests an edit reaches, for a watching command, in memory | `Reach` and `Outcome` |
| The compile server, as the only way to be warm after an edit | The store on disk; a server only saves the process's start |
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
| 1. Names | Every definition has its name, and the backend uses it. | Renaming by import is gone. `ownRenames` goes in stage 4, with the names the compiler calls ([Where the steps stand](#where-the-steps-stand)). |
| 2. Imports are scope | `Declared`, `Syntax`, `Resolved`, `Checked` and `Signature` as questions, `Checked` a module's definitions at a time for now, around today's checker. An import puts names in scope and copies nothing. | `ImportMerging` and `Inlined` are gone; the root gathers the program. |
| 3. Cut-off and the store | Answers are kept on disk and stand while their reads do. Shipped answers stand unlooked at. The short way, for `check`. | `KeptCompiles` and the checked library's modules are gone; `checkedSourceFiles` goes before it, in step 2.5.3. An edit that changes no type rechecks the definitions of one file. A `check` with nothing changed is no slower than `KeptRun` made it. |
| 4. Functions as answers | `Lowered`, `Summary`, `Optimised`, `Emitted`, `Reach` and `Places` as questions; emit leaves names in, and holds no place in a file. A tag's hash comes from its name. A function gives a tag back in one form. First, a table of the definitions the compiler calls, which every pass asks in place of comparing a name with a constant; then those definitions take their names ([Where the steps stand](#where-the-steps-stand)). | The backend's caches are gone, and so are second versions that give a tag's parts. The library's functions are shipped. `OwnRenames` is gone. |
| 5. The linker | Linking, binary out, the two kinds of build, numbers that only grow, `Compiled`, `Outcome`, Winch for development builds. | The text is no longer the route to a binary. `nanyx hello` compiles its own line. A `run` with no edit compiles nothing for the machine. `KeptRun`, `TestChanges` and `WatchedTests` are gone. The two kinds of build print the same across the suite. |
| 6. Checking by definition | `Checked` on one definition, with cells filled in place. | `Solving`, `CheckedModule` and `TypedModule` are gone. An edit to one body checks one definition. |

Four things are added to the engine of stage 0 before step 2.5 first uses it: asking forward, handles for keys,
giving an asking up, and asking for many answers at once ([The engine](#the-engine)). Each changes the engine's
inside and none changes a question. The short way comes with stage 3 for `check` and with stage 5 for the commands
that build, and the asking that isn't written down comes with `Outcome`.

One thing is measured before its stage, because the design of stages 4 and 5 turns on it: how long Wasmtime takes to
compile the program's module. A one-function edit costs 0.24 s there today on 10,000 lines, for a module that holds
the library too, which is more than the whole of what an edit is given. A first measurement, on WebAssembly made by
copying one of the backend's fixtures, has Winch five to seven times faster than Cranelift
([Open questions](#open-questions)). What is left is the compiler's own output on the machines it is used on: the
module of a 10,000-line program under Winch, with Wasmtime as the compiler ships it, and how much longer the tests
themselves then take. If Winch holds there, the program stays one module until it is several times that size. If it
doesn't, the program is more than one module from the start of stage 5, and what `Emitted` leaves as names in stage
4 is designed for calls between them.

## The order, changed on 26 December 2026

The stages above are in the order the design depends on them. They are not being done in that order any more, and
this is why. Once a kept check stood on what its imports show (step 2.5.3's first part), checking stopped being
what an edit costs. On the 10,000-line program, on the machine these measurements are from:

| | From nothing | After an edit to a body 62 files reach |
|---|---|---|
| Checking | 1.95 s | 0.22 s |
| Generating WebAssembly | 5.67 s | 1.37 s |
| Running the tests | 2.07 s | 0.91 s |
| The whole run | 10.8 s | 2.6 s |

Roc runs the same program's tests from nothing in 0.3 s, and after such an edit in 0.26 s, in a new process each
time. It is fast at doing everything again, not at keeping what it did. Every step left before stage 4 works on
checking, a tenth of the loop.

So the rest of stage 2 and stage 3 are parked, and the parts of stages 4 and 5 that pay are taken first:

- **What an edit runs over the whole program again.** After an edit to one body, 1.37 s goes on passes that read
  every function: inlining 0.33 s, reference counting 0.17 s, working out who owns each parameter 0.11 s, lowering
  0.10 s, and a dozen smaller ones. [Rule 7](#the-rules) has none in a development build. Each becomes a function's
  own, kept while what it read of other functions is as it was.
- **The text.** From nothing, 1.8 s goes on writing each function as text, joining and pruning it, reading it back
  and assembling it. The binary is written from the functions.
- **One thread.** From nothing, lowering and inlining take 2.1 s on one thread of a machine with many.
- **Running.** Compiling the module for the machine is 0.27 s after any edit, and the tests an edit reaches 0.47 s.

Parked, and still what the design needs before its store: the module's check as a question, which takes in what a
module shows as one (steps 2.5.3.2 and 2.5.3.3), files checked together through the engine (2.5.3.4), narrow reads
(2.5.4) and stage 3. Until they are done `checkedSourceFiles`, `ParallelChecks` and `ImportMerging` stay, and
[rule 1](#the-rules) is not kept. What is built in the backend meanwhile is built to the design's shape, a
function at a time and by name, so that it becomes stage 4's questions and is not written twice.

## Stage 4, as it is taken

Stage 4 has each of the backend's passes as a question of one function. It is taken before the checker's own
questions are finished ([The order, changed](#the-order-changed-on-26-december-2026)), and it is not taken a
function at a time. A development build is compiled **a source module at a time**. This says why, what that
changes on this page, and in what steps.

**What an edit costs today, and why.** The backend already keeps what each pass made of each function, in a cache
of the pass's own: `LowerCache`, `InlineCache`, `FunctionMemo`, `EmitCache`. Measured after an edit to one leaf
function of the 10,000-line program, 2,372 of the 2,414 functions come out of lowering as the objects they were,
and 1,094 of the 1,096 that are emitted. Nothing is made again that needn't be. The second it takes goes on
proving that, a function at a time: lowering reads again everything each function read, inlining asks each
function's questions again, emit asks each one's again, and the passes between walk every function to find that
it is the same. Each proof is small, there are some 2,400 functions and twenty passes, and none of it is less for
an edit that touched one function than for one that touched a hundred.

**A function at a time was tried first** (26 December 2026, two spikes, not merged). Lowering was given a way to
skip the replay of a function no change reaches: each kept lowering filed under the nodes and names it read, and
a build saying which of those belonged to definitions that were not the ones the build before had.

- It was never wrong. On the 10,000-line program, over edits to a leaf body and to a core body, no lowering it
  would have skipped failed its replay, and every test passed with the replays skipped.
- Lifting lambdas made a third of the program anew at every build: 676 of 1,972 definitions had nodes with new
  ids after an edit to one function, 650 of them in modules nothing touched. With lifting giving the nodes it
  makes the ids they had (`NodeId.remembering`, on a branch), 42 did, and 2,131 of the 2,375 kept lowerings could
  be skipped.
- Skipping nine lowerings in ten took the step from 0.16 s to 0.11 s. A replay costs 67 microseconds a function;
  what is left is the bookkeeping that still meets every function, and the 244 an edit does reach.

So it works, and it is worth about a twentieth of a second a pass, for twenty passes, each of which needs its own
way to say what it read. That is the design as [Questions](#questions) has it, and it is weeks for a second.

**A module at a time was measured against it.** Two things were asked.

- *What does it cost the program?* Compiling a module by itself means nothing of another module is inlined into
  it. With inlining refused between two functions of different source modules, a specialisation left free since
  it belongs to the module that asked for it, the 10,000-line program's 495 tests pass and run in the time they
  did (1.32 to 1.47 s against 1.38 to 1.52 s), inlining takes 0.8 s from nothing where it took 1.0 s, and the
  program built is 456 KB where it was 486 KB. Those tests compute little; a loop that calls a small function of
  another module many times would show a cost they don't.
- *What does it save?* Every pass after lowering was run over one module's functions and a stand-in for each
  function of another module they name: 26 functions and 24 stand-ins in 2.5 to 5 ms for the module that was
  edited, 21 and 5 in about 1 ms for a core module, where the same passes take about 500 ms over the program. The
  stand-ins are not yet what they stand for, so this is a time and not a build.

For an edit to a leaf function that makes, with units all the way through: 0.1 s to check, about 0.03 s for the
module's own lowering, passes and emit, about 0.05 s to link what was kept, 0.08 s for Winch and 0.03 s for the
tests. Some 0.3 s, where it is 1.4 s today and Roc takes 0.26 s.

**What changes on this page.** [Terms](#terms) has a module as no unit of code generation or of linking, and
[rule 3](#the-rules) has no answer a module's after `Declared`. In a development build both now bend, by the
page's own [principle](#the-principle): a development build favours how fast it compiles, and a coarse unit that
is compiled whole is quicker to keep than a fine one that is proved unchanged. A release build is as the page has
it, one program optimised as a whole. What does not change: a definition has one name, everything refers to a
definition by name, and what one module's code reads of another's is a small answer a function at a time, which
is the page's `Summary`. Whether the units are linked into one output module or several is still the link's own
choice ([Linking](#linking)), made by what is quickest.

**A unit** is a source module's definitions as the backend takes them, with the specialisations and the functions
lifted from lambdas that its own code asked for. What is kept of a unit is the engine's to keep
([rule 1](#the-rules)): a unit's code is an answer whose key is the unit, which read the unit's definitions and
the summaries of the functions it calls, and stands while those do. The caches the passes have today go as the
unit takes their place, and none is made for it. A generic definition used at a type is the unit's that used it,
so two units may each hold one; the link keeps one of each name.

**What crosses units** is a summary of each function, kept with its unit and read by the units that call it:

| What | Read by | Today |
|---|---|---|
| Its parameters and result, as the core IR has them | Every caller's lowering and emit | Read from the function |
| Which parameters it owns | Reference counting in its callers | All of them, in a development build, so nothing crosses (step 4.2, below) |
| Whether it has a second version that gives a tag as parts | Its callers' lowering | Both forms, in a development build, each from the function and what it calls (step 4.2, below) |
| Whether it can wait | Its callers, which become state machines if it can | Worked out for the whole program at once |
| What it reaches, as one fingerprint | The tests that reach it ([Linking](#linking)) | `TestChanges`, over the whole program |

A unit whose summaries come out as they were leaves the units that call it as they were. Units that call each
other are summarised together, as functions that call each other are today.

| Step | What is done | Done when |
|---|---|---|
| 4.1 No inlining across modules | A development build inlines only within a source module, and a specialisation into the module that asked for it. A release build inlines as it does. | The suite passes built so, and programs that compute for long are timed both ways. |
| 4.2 Summaries | Each function's summary, worked out from its own unit and the summaries of what it calls: ownership, waiting and the form a tag is given in, in place of the whole program's fixed points. | Over the suite, the summaries give every function what the whole-program passes gave it, or the difference is one this page means. |
| 4.3 A unit through the passes | Lowering, the passes and emit run over one unit against the summaries of the rest, and a unit is kept while its definitions and the summaries it read are as they were. | An edit to a body runs the passes over its module's functions and no other. `LowerCache`, `InlineCache`, `FunctionMemo` and `EmitCache` are gone. A budget: one unit, and the units whose summaries it changed. |
| 4.4 The link | Kept units joined into the program: names turned to numbers, what nothing reaches left out, the binary written from the units' bytes. | The text is no longer joined, pruned, read and assembled. This is stage 5's linker, begun. |

Three things the steps have to settle, each where it is met:

- **What is prepared for the whole program before lowering.** Lifting, the layouts of contexts and the types of
  each node are worked out for the program at every build, about 0.25 s of an edit. They become a unit's own, but
  for what every unit reads of the program as a whole, as its contexts' layouts, which is one answer all units
  read.
- **Numbers given in order.** Emit asks the module for a tag's number, a function's table slot and a probe's
  number, each given the first time it is asked. A unit is emitted with names in their place, and the link gives
  the numbers ([Linking](#linking)).
- **Top-level values and the start function.** A module's top-level values are built in an order the whole
  program decides. That order is the link's, from each unit's own.

Step 4.1 is done ([Inlining](../deep-dives/inlining#where-it-runs)), with one thing the step's row did not have: a
function of at most 12 core IR nodes that calls nothing is still inlined across modules. Without it, a program
that leans on the library's one-instruction wrappers ran up to 1.75 times slower; with it, four programs that
compute for seconds ran in the time they did. Such a function's body is part of what its unit shows the others,
so step 4.2's summary holds it.

Step 4.2 is done for ownership, by taking it out of the summary: in a development build a function owns every
parameter, and nothing is worked out ([Memory management](../deep-dives/memory-management#inserting-counts)). The
row above had ownership follow from a function's own unit and the functions it calls. It can't: a tail call that
passes what the caller owns makes the callee own it, so what a function owns depends on who calls it. The first
rule tried counted only the tail calls of a function's own module, which gave 1,884 of the suite's 134,740
functions another answer and passed the suite, and ran out of stack on a loop whose continuation crosses two
modules, since the call from the other module was no longer a tail call. With every parameter owned a tail call
can always pass on what the caller has, the step that worked ownership out, 0.2 s of every build of a program of
10,000 lines, is 0.02 s, and that program's tests run in the time they did. A program that only walks a value it
shares runs up to 2.2 times slower. A release build infers what it did. Waiting is already worked out from the
functions a function calls.

The form a tag is given in is done too, another way than [Giving back a tag](#giving-back-a-tag) has it. One form
for each function, with a wrapper for the callers that want the other, made a caller that keeps the tag allocate a
cell where the function gave one that was static or packed: twice the blocks, in two of the suite's programs. So a
development build keeps both: the function as it is written, which gives the tag whole, and its second version,
which gives the parts, each made from the function and the functions it calls. A caller calls the one it wants,
and what nothing calls is left out, by the reach of today and by the link later; in step 4.3 a unit's second
version is an answer of its own, asked for when something reaches it. A function a closure is over has no second
version: an adapter's result can hold a tag its type doesn't name, which the second version would not match.
Nothing ran slower or compiled slower for it.

Each step is compared with what it replaces over the suite before that is deleted, and each has its budget, as
[Guards](#guards) has it.

### Step 4.3, in steps

Where an edit's time goes now, measured on 27 December 2026 with steps 4.1 and 4.2 in: `nanyx test --watch` on a
program of 10,000 lines, one function's body edited in a file few others import, 1.0 s from the save to the tests'
result. Each part is the median of its steps over twelve such edits, as `--timings` gives them:

| Part of an edit | Time | What it is doing |
|---|---|---|
| Checking | 0.12 s | Finding each file's kept check, and checking one |
| Preparing the program to lower | 0.14 s | The types of every node gathered into one table, lambdas lifted, contexts laid out, for the whole program |
| Lowering | 0.13 s | Asking of each of 2,400 functions whether what its lowering read is as it was; lowering three |
| The passes | 0.13 s | Each pass walking every function to find those an edit touched: what inlining read, which functions can wait, which a closure is over |
| The module's tables, functions' text and support functions | 0.09 s | Asking of each function whether what its text asked the module is as it was |
| Joining, reading and assembling the text | 0.14 s | The whole program's, [the link's](#linking) to replace in step 4.4 |
| Compiling for the machine and running 7 tests | 0.10 s | |
| Steps too short to be listed, and the time between them | 0.14 s | |

A first table here, from a sampling profile and one run, gave 0.19 s to the watching command's own work outside
the compiler's steps. Over twelve edits it is 0.05 s. Stopwatches inside the two largest parts say what they hold.
Of preparing, 0.04 to 0.06 s is gathering the types of every node of the program into one table, 0.015 s laying out
its contexts, and 0.013 s finding the context members nothing reads. Of lowering, 0.06 s is 2,375 replays, each
reading again what a lowering read, 0.02 s a loop that looks through every function asked for once for each
definition, and the rest is spread thin.
So the passes are an eighth of an edit, and nearly all of generation is the cost of asking, of every definition and
every function of the program, whether it is as it was. A unit answers that once for all it holds. Step 4.3 is
taken in the order of what each part costs:

| Step | What is done | Done when |
|---|---|---|
| 4.3.1 Units, and what touches one | The backend is told which source modules were checked again in this build. A unit is touched when its module was, or a module it imports, however far. Nothing is skipped yet. | Over the suite's builds that follow another, and over edits to the program of 10,000 lines, every definition of an untouched unit lowers to what it did and comes through every pass as the function it was. Where one doesn't, what it read from outside its unit's imports is found and named here. |
| 4.3.2 Preparing by unit | The types of a module's nodes, its lifted lambdas and what it inlines are the unit's, kept with it, and no table of the whole program is made. | Preparing an untouched unit does nothing. A budget: the units touched. |
| 4.3.3 Lowering by unit | An untouched unit's functions are taken whole, with the specialisations it asked for. `Lowered` is a question of the engine's whose key is the unit. | `LowerCache` and `LowerReads` are gone. A budget: the units touched. |
| 4.3.4 The passes by unit | The passes run over a touched unit's functions against the summaries of the rest, and an untouched unit whose summaries read are as they were is taken whole. | `InlineCache` and `FunctionMemo` are gone. A budget: the units touched, and the units whose summaries they changed. |
| 4.3.5 Text by unit | A unit's functions' text is kept with it, with names where the link gives numbers. | `EmitCache` is gone. |

A unit is touched by more than it need be to start with: an edit to a body in a module many import touches each
of them, though their checks stand ([Built so far](#built-so-far)), because lowering reads more of another module
than checking does, the body of a generic function it specialises and of a function it inlines. Step 4.3.1 finds
out what, and the steps after it narrow what touches a unit to that, a module's `Shown` and those bodies, where
the measurements say it pays.

Step 4.3.1 is done. A program's root tells the backend the modules it was gathered from
(`TypedModule.Sources`), each with the modules it imports, the names of its definitions, and its check by a
number that stays for as long as the check is kept. Nothing reads them yet. With them, each build's functions were
compared with those of the build before it in the same process, module by module, where neither the module nor one
it imports had been checked again:

- **Edits to the program of 10,000 lines.** An edit to a body in a file few import touches 2 of the program's 114
  modules. Of the other 112, all 2,092 functions lowered as they had, 2,053 of them the same object, and all 1,234
  that the passes keep came through as the same object. An edit to a body in a file many import touches 70, since
  a module is touched by any module it imports being checked again; none of the rest differed.
- **The suite, 4,274 builds in one process,** each of another program over the same library. Of 130,000 functions
  of modules not touched, 948 differed from the build before. Of the 40 names that differed most often, 37 were
  specialisations: of a generic function at the types the program used it at, or on the context members the
  program gave it, as the host's `provide` is made for each program's entry. Those are the unit's that asks for
  them, as [Stage 4, as it is taken](#stage-4-as-it-is-taken) has it. The other three were functions of a host that
  require a context or provide one, and their lambdas: a function is passed the members the program reads of a
  context, and a provider leaves out those it doesn't, so the layout of a program's contexts is read by every
  unit, as the same section says. The names beyond those 40 were not looked at one by one; step 4.3.3 compares
  again before it takes anything whole.
- **Functions that are no module's.** 284 of the program's functions are made for a type and not from a
  definition: the printers `dbg` uses, the adapters between function types, the boxes. They are the unit's that
  asks, as a specialisation is.

So an untouched unit can be taken whole, given three things beside its own module and its imports: the
specialisations and made functions it asked for, the layout of the program's contexts, and the build's options.

The first spike's finding, that lifting gives the nodes it makes new ids at every build, is met another way than
it was to be: lifting becomes the unit's own in step 4.3.2, so an untouched unit's lambdas are not lifted again,
and no ids need remembering.

Step 4.3.2 is begun with the types of nodes, the largest part of preparing. A program's root gathered the type of
every node of every definition it inlines into one table at each build, 35,000 nodes for the program of 10,000
lines. It now keeps the table it gathered for the program and adds the nodes of the definitions a build has that
the build before didn't, or whose module was checked again
([The compile server](../deep-dives/command-line#the-compile-server)): 240 nodes for an edit to one file. A
module's own nodes, as the row above has it, would be every node the module has, which for the library is about a
hundred times what hello world inlines, so the table stays the definitions a program keeps. The table is still
one for the program, kept for the process and not by the engine: it becomes an answer of the unit's with lowering,
in step 4.3.3. Over the suite, 3,727 compiles, it gave every node the type gathering afresh gave it. Preparing an
edit went from 0.10 s to 0.06 s. Lifting, the layout of contexts and the members nothing reads are still worked
out for the whole program.

Step 4.3.3 was measured before anything of it was built. After an edit to one file of the program of 10,000
lines, lowering reads again what 2,050 functions of untouched units read, 110,000 reads, to find each as it was:
65 ms of lowering's 140 ms. The definitions are 17 ms of that, where a call finds each context member 15 ms, the
types of nodes 8 ms, the functions asked for 7 ms and the lifted lambdas 7 ms. Asking for the functions stays,
since it is what names them and queues them. The rest can't be skipped for an untouched unit yet. With the cache
on for every build of the suite, 66 of 29,864 replays of a function of an untouched unit found a read that had
changed: a definition's, in a specialisation on another module's context members; where a definition is declared;
a node's type; a context's parameters; an ambient member. Each of those tables is made from the whole program
(the lifted lambdas and the wrappers lifting makes where something needs one, the types of nodes once the contexts
of the functions they name are carried into them), so what an untouched unit reads of them can change with an
edit elsewhere. The suite's builds are of other programs over one library, which an edit never is, so the count
overstates it, but it names what must be the unit's own first: the rest of step 4.3.2 comes before this step
takes a unit whole. Two things that needed nothing else are done. A table read by name is read by the name's
hash, not by comparing it with names that begin as it does, and the loop that looked through every function asked
for, once for each definition, to find the generic ones nothing specialised, is a lookup. Lowering an edit went
from 0.14 s to 0.11 s.

Lifting is the next part of step 4.3.2 done. It is kept by definition, not by unit: lifting a definition reads
little of the program, each read is written down, and a definition that is the same object as at the build before
is taken as it was lifted where each read has the answer it had
([The compile server](../deep-dives/command-line#the-compile-server)). A unit's lifting kept whole would need the
same reads checked, since what a definition's lifting reads is by name and not only of its unit's imports: whether
a local of some name requires contexts is asked of the whole program. An edit to one file of the program of 10,000
lines lifts 12 definitions and takes 1,295 as they were. Over the suite, 4,250 programs lifted both ways, none
differed. The definitions of an untouched module are now the same objects from build to build, lambdas and all,
which is what the first spike found missing, so the lowering cache no longer walks them to pair their ids: lowering
an edit went from 0.11 s to 0.07 s, lifting from 0.02 s to under 0.01 s, and a whole edit from 1.06 s to 1.00 s.
The kept definitions are held for the process, with their modules' checks, and not by the engine.

The layout of contexts and the members nothing reads were the rest of what preparing read the whole program for:
18 ms and 14 ms of an edit's 65 ms of preparing. Each is a fact of the whole program, a context has a member's
version that waits if any definition calls it with a function that can wait, and a member is unread if no
definition reads its name, but each is joined from what one definition says alone. That is now kept with the
definition, the first by its module's check since it reads its nodes' types, and a build reads through only the
definitions it didn't have before. Over the suite, 1,620,000 facts taken as kept were each worked out again
beside, and none differed. Preparing an edit went from 0.07 s to 0.03 s. What is left of it is the record types'
layouts, the contexts each definition's annotation requires, and the tables lowering reads, each a few
milliseconds, and each still made for the whole program: step 4.3.2's "preparing an untouched unit does nothing" is
not met, and whether those few milliseconds are worth the same treatment is for step 4.3.3 to say, since the tables
are what its question would replace.

Step 4.3.4 is begun in the same way, where it needed nothing else. The passes already keep what they make of each
function with the function, but several read the whole program first, by walking every function at each build:
which functions closures are over, asked three times a build, which are state machines, asked four times, and
inlining's graph of calls. Those two questions were 11 ms each time they were asked, for the program of 10,000
lines. Each function's part of the answer is now kept with it. The passes of an edit went from 0.16 s to about 0.09 s:
splitting tag returns from 0.03 s to 0.01 s, inlining from 0.05 s to 0.03 s, and three passes that were 0.01 s each
no longer show. A whole edit is 0.86 s, where it was 1.06 s before step 4.3.3 was begun.

The same was then done for what the text is made from, a first part of step 4.3.5: the module's tags, strings and
static data, the types it has a drop or a promote function for, the owning entries something calls, and whether
anything calls a handler's intrinsic were each a walk of every function, 37 ms of an edit together. Each
function's part is kept with it, and generation went from 0.42 s to 0.37 s. What is left of the text after it is
the cost of the text being one: joining it and pruning it 36 ms, writing each function's from the cache 21 ms,
placing data addresses 13 ms, and reading it again to assemble it 50 ms. Those are the link's, step 4.4 and stage
5: text kept by unit with numbers put in at the link, which no walk kept by function gets nearer.

The first of those is done without the link. The text is kept in pieces, each function's and the rest
([Compilation](../deep-dives/compilation)), and what was done to the whole of it for every edit, pruning it,
placing its data's addresses and reading it to assemble it, is done to the rest and to the functions an edit
changed: 0.11 s of an edit became 0.04 s. It is still text, written and read, and still joined once, 0.01 s of that, since
the text is what the backend gives: writing the binary from the functions, with numbers put in at the link, is
step 4.4's and stage 5's still. Over the suite, 4,200 modules written both ways were the same text, and read the
same.

**Where step 4.3 stands, 28 December 2026.** None of steps 4.3.2 to 4.3.5 is done by its row: the passes' caches
are not gone, an untouched unit is not skipped whole, and no unit is an answer of the engine's. What is done is the
part of each that could be had by keeping, with each definition or function, what was worked out of it alone, and
[rule 1](#the-rules) is further off for it: [What it replaces](#what-it-replaces) lists what was added, all of it
to go when a unit is an answer. An edit to one file of the program of 10,000 lines, on main, sixteen edits:

| Part of an edit | 27 December | 28 December |
|---|---|---|
| Checking | 0.12 s | 0.11 s |
| Preparing the program to lower | 0.14 s | 0.04 s |
| Lowering | 0.13 s | 0.07 s |
| The passes | 0.13 s | 0.08 s |
| The module's tables, functions' text and support functions | 0.09 s | 0.04 s |
| Joining, reading and assembling the text | 0.14 s | 0.07 s |
| Compiling for the machine and running 7 tests | 0.10 s | 0.08 s |
| Steps too short to be listed, and the time between them | 0.14 s | 0.2 s |
| The whole edit | 1.0 s | 0.7 s |

The two pull requests that kept the passes' and the text's whole-program reads by function were merged on the
suite's fixtures alone, without the comparison [The order of work](#the-order-of-work) asks for. It was run after:
with every kept value worked out again beside it, and the joined facts and drops worked out the old way over all
the functions, 2.3 million values over the suite and edits to the program of 10,000 lines, none differed.

The count of what an edit makes found two reads that were too wide, as [Narrow reads](#narrow-reads) has them, and
both are narrowed. Lowering a call read the callee's definition, body and all, to ask whether it is a function and
what it prints, so an edit to a body lowered each function that calls it again: it reads the definition's shape now,
a function with its parameters' names or a value, and what it prints by the answer
(`ModuleLowering.ShapeOf`, `PrintedVariables`). Inlining read the function a call names before asking whether it
could be inlined at all, so a caller of another module, which never inlines it, was gone over again: it reads only
what it may inline. `EditWorkTests.fs` holds the result: an edit to one body makes the passes go over that function,
and over a caller only where the caller inlines it. Every hit of the two caches was compared with the work done
afresh, over the suite with both caches on for every build and over edits to the program of 10,000 lines: 90,000
hits. None differed on the edits. On the suite, where tests build other programs at once, six lowerings in 65,000
differed in one run and none in the next, and as many differed without the change, in the same host functions; it
is not yet known whether that is the comparison or the cache.

The times of an edit move with the machine from one sitting to the next, by a tenth of a second and more, so each
figure here is against main measured in the same sitting, not against the figure before it.

### What is left of an edit

With the narrow reads in, every step of an edit was timed to a tenth of a millisecond, the same program and the
same edit, the median of each step over fourteen edits. No step hides a larger one: the steps too short to be
listed are thirty of a millisecond or two each. The edit is 0.66 s:

| Part of an edit | Time | What would take it away |
|---|---|---|
| Checking: finding each file's kept check, checking one, writing its check out | 0.10 s, and 0.07 s since a build reads each file once (below) | A check that is a definition's ([stage 6](#the-order-of-work)), and the parked steps of 2.5; 0.02 s of it is writing the checked module out, which a watching command needn't wait for |
| Lowering | 0.06 to 0.08 s | The unit as an answer, below |
| Preparing, the passes, the module's tables, each function's text, support functions | 0.11 s | The unit as an answer, a pass at a time after lowering |
| Pruning, joining, reading, assembling and writing the binary | 0.08 s | The link ([step 4.4](#stage-4-as-it-is-taken)): the binary written from the units' bytes |
| Compiling the module for the machine, with Winch | 0.05 s | More than one output module ([Linking](#linking)), so that only the one an edit reached is compiled |
| Running the tests an edit reaches | 0.02 s | |
| Reading manifests, and the watching command's own work | 0.07 s | Not looked at yet |
| Steps of a millisecond or two, and the time between steps | 0.15 s | Most go with the parts above |

One part of checking was had without waiting: of its 0.10 s, and of the 0.05 s no phase covered, most was the
package's files read again and again. A kept check stands while each file it read reads as it did, and each check
asked the file system, so one build of the 93 files of this program opened them 1,346 times, and the compile of the
root the tests run from another 617 times. A build reads each file once now
([The command line](../deep-dives/command-line#the-compile-server)): checking an edit went from 0.13 s to 0.07 s, and
the edit from 0.67 s to 0.63 s. `ReadOnceTests.fs` counts the opens of a build that keeps its checks: one for each
file.

The root's compile was 60 to 100 ms of every edit, for a module of one definition, and is about 40 ms with the
files read once: 2 ms finding the checks of the sixty modules it imports, 7 ms merging their scopes, 5 ms inferring
its one definition, 20 ms gathering the program and writing it out, and 5 ms compiling it. Of the gathering, 8 ms
was finding what the root reaches, by walking the body of each definition it reached for the names in it. What a
definition reaches is its module's to say, so it is kept with the module's check, as its program's items are
(`ModuleLinking.ownProgramReaches`), and gathering went from 22 ms to 14 ms. Over the two suites, 980,000
definitions' reach taken from their modules was each what the walk gave. The rest of the root's compile is the
program gathered into one, which goes when the backend takes each unit's own.

This table is the edit as it was on 28 December 2026. What it is since, and what each part is made of, is in
[Step 2, where it stands](#step-2-where-it-stands) and the steps after it.

Nothing else here is had by keeping one more thing with a function. Each part that is left is the whole program gone
through to find the little that changed, and goes only when what did not change is not gone through at all. In
the order of what each is worth for the work it takes: the unit as an answer in lowering, which the passes then
follow; the link; more than one output module. Together they are about a quarter of a second, which leaves an
edit near 0.4 s, and the 0.2 s this page set out for then waits on checking.

### The unit as an answer, in steps

Step 4.3.3's row has an untouched unit's functions taken whole. What stood in the way
([Step 4.3, in steps](#step-43-in-steps)) is that lowering reads tables made from the whole program, so nothing
short of reading them again shows that what a unit read is as it was. What lowering a function reads is of three
kinds, and each needs its own answer:

- **Its own unit's.** The definition, the types of its nodes, the instances its calls found, the lambdas lifted
  out of it. These are worked out from the unit's check and nothing else, or can be made so.
- **Another definition's, by name.** Whether it is a function, its parameters' names, its type, the contexts it
  requires, the type variables it names and prints, whether it has a wrapper: a line or two for each definition,
  which an edit to its body leaves as it was. For a generic definition and a small one that is shown, the body
  too, since the unit that uses it lowers it.
- **The program's.** The layout of its contexts, the ambient members, the build's options.

So the questions, each the engine's ([rule 1](#the-rules)):

| Question | Key | Reads | Answer |
|---|---|---|---|
| `Shown` for lowering | A unit | The unit's check | For each definition another unit may name: the second kind above, as one value with one fingerprint |
| `Prepared` | A unit | The unit's check, `Shown` of each unit it imports, the program's | The tables lowering reads, for this unit's definitions and nodes only |
| `Lowered` | A unit | `Prepared` of the unit; `Shown` of the units its functions name; `Prepared` of the unit a generic definition it specialises is from | The unit's functions, with the specialisations it asked for |

A unit whose check stands, whose imports show what they showed, in a program laid out as it was, is then lowered
by finding three answers to stand, and none of its functions is looked at. An edit to a body changes the unit's
own `Prepared` and `Lowered` and no `Shown`, unless the body is a generic's or a shown one.

It is taken in steps that each change nothing a build makes, compared with what is there before the next:

| Step | What is done | Done when |
|---|---|---|
| 4.3.3.1 Tables by unit | Each table lowering reads is held as one table for each unit, behind the reads it has today. The whole-program tables are still made, and cut. | Over the suite, every read finds in its unit's table what the whole table gave it. Which tables can't be cut so, because an entry is no one unit's, are named here. |
| 4.3.3.2 `Shown` for lowering | What each unit shows the others is worked out from the unit's check alone, and the reads of another definition go to it. | Over the suite, each such read has the answer the whole-program table gave. An edit to a body changes no unit's. |
| 4.3.3.3 `Prepared` | A unit's tables are made from its check and what its imports show, not cut from the program's. | Over the suite, they are the tables step 4.3.3.1 cut. Preparing an untouched unit does nothing: step 4.3.2's row is met. |
| 4.3.3.4 `Lowered` | The three are questions of the engine's, and a unit's functions are its answer. | `LowerCache`, `LowerReads`, `KeptFacts`, `InlinedTypes.gathered` and lifting's kept definitions are gone. A budget: an edit to a body lowers one unit. |

Step 4.3.3.1 was measured before any table was cut: lowering the program of 10,000 lines from nothing, each read
was counted by whose unit its key is, a node's being the unit of the definition it is in, against the unit of the
definition being lowered, a specialisation counted with the definition it is of.

- **Every read by a node is the unit's own.** 126,000 reads of the types of nodes, of calls' callees, instances
  and associated types, of the contexts names are members of, and none of another unit's node. So those tables cut
  by unit with nothing left over, and a unit's are made from its check.
- **What crosses units is read by name,** 88,000 reads of 1,300 of the program's 2,000 definitions: a
  definition's type (29,000 reads), its shape (17,500), the context members it takes (15,600), whether a lifted
  function or a wrapper has its name (9,100), the associated contexts its signature names (6,800), whether a call
  finds its contexts' members (5,700), whether it is foreign (2,900), and what it prints (800). That is what
  `Shown` for lowering holds, and all of it but the last is a definition's signature and not its body.
- **No unit's:** the start function; the definitions a test build's root makes to run the tests; the names the
  compiler calls ([Where the steps stand](#where-the-steps-stand)); and a wrapper, which is made where a function
  is first used as a value, by whichever unit does. A wrapper is the unit's that asks for it, as a specialisation
  is, and the link keeps one. The rest are the program's own unit, lowered at every build as the start function
  is today.

**A unit skipped half way was built, and does not pay** (28 December 2026, not merged). Without the questions, a
function was let stand unread where its unit's check, what each unit its unit imports shows, and what the program
shows that is no unit's were each as they were: what a unit shows was cut from the program's tables at each build,
and each of the three held as the object it was while it showed the same. After an edit to one file, 2,053 of 2,375
functions stood so, and read again only what they ask for and their own definitions. Lowering went from about 60 ms
to about 42 ms, and cutting and comparing what 114 units show cost 10 ms or more of that back. What is left of
lowering is not reading again: 16 ms is the functions an edit reached and what the rest ask for, and 25 ms is going
through every function at all, to name it, find it by its key, and build the tables of what was lowered. So no step
short of step 4.3.3.4 is worth having for itself. Steps 4.3.3.2 and 4.3.3.3 are built with it, and compared as the
table has them, but merged together: an untouched unit's functions are then not gone through.

So the tables need not be cut as a step of their own, and step 4.3.3.2 is next. Six things the design left open
were settled on 28 December 2026:

- **The most specialisations a definition has.** It is counted over the program, in the order calls are met, and a
  call past it goes through the boxed one. Units lowered apart have no such order. A development build
  counts within a unit, so a definition may have more specialisations than today and no unit fewer; a release
  build counts as it does.
- **A unit's fingerprint.** An answer is fingerprinted by writing it out ([The engine](#the-engine)), which for a
  unit's functions is the cost the engine's review left open. `Lowered` is fingerprinted from what it
  read. An edit that lowers to the functions there were then runs the passes over its unit again, and no further.
- **A specialisation's name.** It is made unlike the others by a count, in the order they are asked for
  ([rule 6](#the-rules)). It becomes a function of what it is a specialisation of, at what, so that two units that
  ask for one name it alike.
- **The members of a context nothing reads.** They are found over the whole program, so which lifted lambdas are
  traps is the program's and not a unit's. It is one answer of the program's that every unit reads, as the
  layout of its contexts is.
- **Numbers given in order.** The numbers `Type` values stand for, and the order functions are written in, follow
  the order lowering runs in. They are the link's ([Linking](#linking)); until there is one, a pass over the whole
  program gives them, after the units.
- **Where a unit's own data comes from.** The backend is given one program, merged. Step 4.3.3.3 first cuts it by
  unit, to show a unit's tables are what the program's were, and then has each module's own handed over, which is
  where preparing an untouched unit comes to nothing.

Not in the way yet: a module's check is known by a number of the process's, which a store on disk can't hold
([stage 3](#the-order-of-work)).
### What was lately edited, apart: taken first

The unit as an answer was weighed against [the goals](#goals) before it was built, on 29 December 2026, and it does
not reach them by itself. It stops the backend going through every function, about 0.15 s of an edit, and leaves
the whole program to be assembled and compiled for the machine after every edit, 0.13 s, with checking and the
watching command's own work beside it: an edit near 0.4 s, where 0.2 s is asked.

What reaches it is a rule of the link's that [Linking](#linking) already allows, taken before the linker and before
the unit is an answer: **what was lately edited is an output module of its own.** A watching command compiles the
source modules edited in its session, the hot ones, into a small WebAssembly module, and leaves the rest of the
program as the module its last whole build made, compiled for the machine once. The two are linked when they are
instantiated. The hot module imports the rest's memory, tables, globals and the functions it calls. The rest calls a
hot function through a slot of a table of its own, which the hot module fills as it is instantiated, since imports
make no cycle: the rest has a stub in place of each hot function, under its name, that passes the call on, so
nothing else of the rest is written differently
([A module split in two](../deep-dives/compilation#a-module-split-in-two)). So the rest is made again when a module
first becomes hot, and not for an edit after; and it is made from the text of the whole build by putting the stubs
in, which is assembling and compiling for the machine, with none of the backend's passes.

Two measurements say it holds, on the program of 10,000 lines:

- **In the compiler**, the 26 functions of the edited module alone went through every pass in 2 to 3.5 ms, and
  through the module's tables, their text and their support functions in 3 to 5 ms, where the whole program's
  2,400 take about 150 ms.
- **Outside it**, the program's text was cut by a script into a hot module of one source module's 19 functions and
  the rest, as above, and the two run under Wasmtime. They print the 210 lines the whole program prints. The hot
  module is compiled for the machine in 5 ms where the program takes 120 ms, and instantiating, linking and running
  the two takes 3.4 ms where the one takes 3.2 ms.

An edit to a hot module is then its check, 0.03 s, some 20 ms of generating, compiling and linking, and the tests
it reaches, 0.02 s, with what the front of the build does for the whole program as it is today: reading manifests,
finding each file's kept check, compiling the tests' root and preparing the program to lower, 0.1 s between them.
That is about 0.2 s, and less as those are no longer done for a build that changes nothing they read.

**When the fast way can't be taken,** the build is the whole build of today, and is right. That is when what the
hot module shows the rest has changed: a definition's type, a type, the body of a generic definition or of one
small enough to be shown, which the rest holds a copy of; and when the edit needs a number the rest has not given,
a tag, a record's layout, until step 3 below. It is the fingerprint of what a unit shows
([The unit as an answer, in steps](#the-unit-as-an-answer-in-steps)), put to this use first.

| Step | What is done | Done when |
|---|---|---|
| 1. The compiler writes both modules. **Done**, for the runner and the test runner | Given the functions that are hot, the assembler writes the hot module and the rest (`HotModule.split`, `WasmBinary.assembleSplit`), and the runner and the test runner instantiate the two. Nothing chooses a hot function yet but a test. | Each program the suite runs, built with one of its source modules hot, prints and exits as it does built whole: [rule 10](#the-rules)'s guard, for this split. Checked on 29 December 2026 by assembling every module the suite assembles split, three ways (see below). |
| 2. A watching command uses it. **Its first part done** | The modules edited in the session are hot. An edit that leaves what they show as it was writes, compiles and links the hot module alone. Done on 29 December 2026 for the assembler and the test runner: a test build finds the files being edited by which functions are written differently, and keeps the rest's binary and its compiled module from edit to edit ([A module split in two](../deep-dives/compilation#a-module-split-in-two)). The edit went from 0.65 s to 0.57 s (medians of 12, by turns), and to 0.39 s with what the profile of it then found ([Step 2, where it stands](#step-2-where-it-stands)). Left: the backend still goes through every function to write the text the assembler splits, 0.21 s of the edit. It is to lower, optimise and write the hot files' functions alone when the checked program differs in those files' bodies only, which needs what a unit shows as an answer first. | The edit to the program of 10,000 lines that these pages measure is 0.25 s or less. A budget: such an edit goes through the hot modules' functions and no other. |
| 3. New numbers and data in the hot module | A string, a tag, a layout or a top-level value an edit adds is the hot module's own, numbered after the rest's ([Linking](#linking), numbers that only grow). | An edit that adds each of those takes the fast way, and prints what a whole build prints. |

**Step 1's check.** The whole suite was run with every module it assembles split, on a branch that is not merged:
once with each program's own functions hot, once with the standard library's, and once with every other function
hot whatever it is, the runtime's helpers among them. The last split 3,542 of the 4,118 modules assembled, the
others being ones with no function to choose or that a split doesn't carry. Of the 4,440 tests in the project that
runs programs, 4,376, 4,380 and 4,359 passed. Every one that failed is of three kinds, none a program that ran differently: a program run by a runner
that does not link a hot module, the served programs', the browser host's page in the tests, the linters' and the
profiler; a test that counts what the assembler kept, or compares its bytes; and the test of a function of 8,000
locals, which fails as often whole. So the split is right for the programs `nanyx run` and `nanyx test` run, which
are the ones step 2 splits. The served programs' runner is taught to link when `nanyx serve` is to use it.

#### Step 2, where it stands

On 29 December 2026 the edit to the program of 10,000 lines went from 0.65 s to 0.39 s:

| What | Edit after |
|---|---|
| Test builds split off the files being edited, and keep the rest's binary and compiled module | 0.57 s |
| The garbage collector works between a watch's runs: each build allocated 420 MB and was stopped 90 to 145 ms for it, at a step that differed each time, which is why no step's time had shown it | 0.44 s |
| A test build is assembled from its pieces and not joined; a cached value's text is kept; the split reads headers | 0.39 s |

What an edit is made of now: generating 0.21 s, checking 0.06 s with the tests' root, running 0.04 s, reading
manifests 0.015 s, and 0.04 s between the phases. Within generating: lowering 65 ms, laying out the module to lower
31 ms, inlining 25 ms, each function's text 17 ms, reference counting 14 ms, the split 9 ms, and a dozen steps
under 10 ms. Each of those is a pass that still meets every function, to find that it is the one it was.

**A shorter way to the backend's part was looked for and is not there.** The split makes it tempting to compile
only part of the program after an edit: the hot files' functions, the functions that call them, and everything
those call, and to check each function of the rest that was compiled again against the text it had, which would
show any that had read something of a hot function. It is sound for whatever a function's own text shows. Its size
was measured on the program, from its text, for each of its 37 source files: the hot file's functions, their direct
callers and all they call are 6% of the program's text for 7 files, 11 to 23% for 9, and 54 to 78% for the other
21, since a caller of an edited function is often a function that reaches most of the program. So it would spare
little for most edits. Leaving the callers out is what makes the part small, and then nothing says a caller still
stands but what it read of the hot functions, by name: their types, what was inlined of them, who owns their
parameters, and the rest of what one function's compile reads of another. That is
[the unit as an answer](#the-unit-as-an-answer-in-steps), and it is what the backend's 0.21 s waits on.

#### The backend's part of step 2, in steps

Decided on 29 December 2026: no more is shaved from the passes as they are, and the backend's part is taken as
[step 4.3](#step-43-in-steps) has it, for the functions an edit changed first. After an edit the backend compiles
those functions **against the rest of the program as it was last compiled**, which it keeps: their definitions
lowered, the passes run over them, their text written, and the hot module assembled from it. The questions of the
engine, one for each unit, which make the whole build quick too, come after and are made of the same pieces: a
unit lowered alone, a pass that reads a summary where it read a function, text with numbers that stand.

**What holds it up** is one rule. Nothing kept of the rest may depend on a function that changed but through what
that function shows: its name, its type, and each summary a pass reads of it. A fast step checks that what the
changed functions show is what they showed, and that what they add to each fact asked of the whole program, the
tags it numbers, the functions closures are over, the functions that can wait, is what they added before. Where
either fails the whole build is done, which is always right. So a fast step is never trusted for what it wasn't
shown to keep: each is compared with the whole build, over the suite's builds that follow another and over edits to
the program of 10,000 lines, before it is merged, and the comparison is kept as a test where it can be.

| Step | What is done | Done when |
|---|---|---|
| 2.1 Text and tables for the functions that changed. **Done** | The backend keeps what the last build wrote: the tables it numbered tags, record layouts and table slots in, each function's text, and the rest of the module's. A build whose functions have the names they had writes the text of those that are other objects, against the tables as they stand, and the assembler puts those in the hot module it kept. A change to anything the rest of the text is made from, a new number, a string, a helper, a drop function, is the whole build. | An edit to a body in a hot file writes the functions it changed and no other, and assembles the hot module alone. The pieces are those the whole build writes. |
| 2.2 Names and an order that don't follow the order of lowering. **Put off** | A specialisation is named by what it is of and at, with no count, and a definition's specialisations are in the order of their names ([The unit as an answer, in steps](#the-unit-as-an-answer-in-steps), the third thing settled). Step 2.3 doesn't need it: it goes through the functions in the whole build's order, and lowers the whole program where the order would decide a name. It is needed once units are lowered apart. | Over the suite, a program lowered with its definitions in the opposite order has the same functions, in the same order. |
| 2.3 Lowering the definitions that changed. **Done by module; by what was read is left** | Lowering keeps each function it made with what it asked for, and a build lowers the definitions of the modules checked again, the specialisations of those definitions, and what they newly ask for. What nothing asks for any more is left out, as a whole build leaves it out. | An edit to a body lowers its module's definitions and no other. A budget: the definitions of the modules checked again. |
| 2.4 What lowering reads, by unit. **Begun** | The tables lowering reads are kept and those of the modules checked again made anew (steps 4.3.3.1 to 4.3.3.3), so the program is not prepared again. | Preparing after an edit reads the definitions of the modules checked again and no other. |
| 2.5 The passes over the functions that changed | Each pass takes what it reads of a function it is not given from the summary kept of it: its type, its body where it is shown, whether it can wait, whether a closure is over it, and what else the pass reads, which this step names pass by pass. The facts a pass works out for the whole program, as which functions are in a cycle of calls, are kept and changed by what the changed functions add and take away. | The passes go over the functions an edit changed and no other, and give what they give over the whole program. `InlineCache` and the walks `FunctionMemo` spares are not needed for it. |

With all five an edit is its check, the tests' root, and some tens of milliseconds of the backend: 0.25 s or less
on the program this page measures, which is step 2's "done when".

**Step 2.1 is done** ([Writing only what changed](../deep-dives/compilation#writing-only-what-changed)). The edit
this page measures went from 0.41 s to 0.33 s, generating from 0.25 s to 0.18 s: writing the module's text and
tables from about 50 ms to 2 ms, and reading it and finding what changed, in the assembler, from 15 ms to under
1 ms. It was compared with the whole build before it was merged, on a branch that writes the whole module beside
each one written this way: over the suite, 94 builds that followed another of the same functions on their thread
were written so, and over a corpus of 68 edits to the program of 10,000 lines, 56. Every one was the module the
whole build wrote, text for text, and each of the 48 hot modules assembled from the changed functions alone was the
one the split of the whole module gave. Three things it showed are for the steps after:

- **A string is the commonest reason for the whole build.** An edit that moves a test down a line changes the
  string its place is written in, and a module's strings are its data, which the rest holds. So an edit to a test
  file that adds a line is the whole build today. It is step 3 of
  [the hot module's own steps](#what-was-lately-edited-apart-taken-first), data that is the hot module's own, and
  is worth taking before the passes.
- **A function's text is the function and its exports**, and a cached value's is two functions: the assembler takes
  both.
- **What is counted and not compared.** The runtime's helpers and the drop functions a function calls are counted
  by how many functions call each, so that an edit which takes a subtraction out of a function is still written
  alone. The module's facts whose order matters, its strings among them, are compared function by function, since
  an earlier function that stops naming one moves it.

**Step 2.3 is done by module** ([The compile server](../deep-dives/command-line#the-compile-server),
`CoreIrLowerModule.Kept`). A build keeps every function its lowering was asked for, with what each asked for in
turn, and the next lowers again only what an edit can reach: the functions of the modules checked again, of the
modules that import them, however far, and of the root. Every other function is taken as it stood, with nothing it
read read again. The edit this page measures lowers 131 of the program's 2,415 functions, and lowering went from
about 65 ms to 8 ms, generating from 0.16 s to 0.11 s. It was compared with the whole program lowered from nothing,
with no cache, function for function, on a branch that lowers both: over the corpus of 68 edits every build was
lowered this way and every one was the same, and so were the 67 builds of the suite that followed another of the
same program; 25 more of the suite's followed another program, or one with a definition more or fewer or with a
definition past its cap of specialisations, and were lowered whole. What it showed:

- **Its "done when" is met for a module few import, and not for one many do.** An edit to the program's module of
  money, which most of its files import, still lowers 2,151 of the 2,415 again, from the cache as before, and one
  to its dates 1,661: a module that imports the one edited may have read something of it, and by module nothing
  says it didn't. What says so is what each function read of the definitions that changed: their types, whether
  each is a function, the type variables it names and prints. So the second half of this step is that a function
  of a module no build checked again stands where what it read by name is what it was, which is by function and
  not by module. The functions a build's root asks the host for at its own types, 60 for a test build, are lowered
  again at every build for the same reason, and stand by the same rule.
- **Step 2.2 is not needed for it.** Going through the functions in the whole build's order, a function that
  stands passing on what it asked for, gives them in that order, each lowered as the first to ask for it asks.
  Where the order decides more than that, the whole program is lowered: a definition added or taken away, a name
  made unlike another by a number, a definition past its cap of specialisations, a `Type` value's number.
- **A collection in the middle of a build is now most of what an edit's time varies by.** A build allocates
  217 MB, which is about what the runtime lets it allocate before it collects: none of the first dozen builds of a
  watch was collected in, and about half of those after were, once each, and each that was took 80 to 100 ms
  longer. So the edit is 0.25 s where no collection falls in it, which is what its phases add up to, and 0.36 s
  where one does, and the median of 40 edits is 0.31 s, where it was 0.32 s before this step. Each step after
  this one allocates less, and a build well under that amount is collected only between runs, as
  [step 2 found](#step-2-where-it-stands).

**Step 2.4 is begun.** A profile of laying out the module to lower, 31 ms of an edit, showed that over half of it
was two walks of every expression of the program: one for the type definitions its blocks declare, made twice a
build, for the record layouts and for the types that wrap a shape, and one for the closures over functions'
wrappers. Both are kept with each definition's value now
([The compile server](../deep-dives/command-line#the-compile-server)), so a build walks the definitions of the
modules an edit reached and no other, and laying out is 10 ms and allocates 8 MB where it allocated 32 MB. With
steps 2.1 and 2.3 the edit this page measures is 0.28 s at the median of 40, generating 0.095 s, and a build
allocates 194 MB: a collection fell in 8 of 38 builds, where it had fallen in half.

What is left of laying out is the tables themselves, each made anew from the whole program at every build, none of
which is more than a millisecond or two. The larger part of preparing the program is not the backend's. The
tests' root is checked again, and the program gathered for it, at every edit: that is most of the 37 ms an edit
spends outside its phases, and of the 50 MB or so it allocates there. It is the next piece of this step: the
root's check kept while what its imports show is what it was, and the program's tables changed by the modules
checked again and not gathered from every module.

**The tests' root, in steps.** A profile of 29 December 2026 has the root's compile at 42 ms of each edit, and no
part of it large: finding the package's modules again from its files 6 ms, though the build had just found them;
looking through every node's type in every module for a measured value 4 to 5 ms; merging the scopes of the
modules the root imports 4 ms; inferring its one definition 4 ms; finding the kept check of each module it reaches
again, in a compilation of its own, 2 to 4 ms; finding what it reaches 3 ms; and gathering the program's tables,
its names and its sources, and compiling it, the rest. The root's own check reads only what the modules it imports
show, and the program gathered for it reads each module's check. So it is taken in three steps, each compared with
the root compiled whole, table for table, over the suite and the corpus of edits before it is merged:

| Step | What is done | Done when |
|---|---|---|
| R1 What a module says of itself, kept with it. **Done** | The package's table of modules is the build's, not found again; whether a module holds a measured value is kept with its check. | An edit reads no file's declaration twice, and looks through the node types of the modules checked again and no other. |
| R2 The root checked in two parts. **Done** | The root is checked as a module that imports is, its scope merged and its definitions inferred, and that check is kept while what its imports show stands, as any module's is. The program is then gathered onto it: what is done for a program's root alone is a part of its own, given the check and the modules reached. | An edit to a body merges no scope and infers nothing for the root. |
| R3 The program's tables, changed and not gathered. **Put off** | Each table gathered from every module is kept with the modules it was gathered from, and a build takes out what the modules checked again gave it and puts in what they give now: no node and no name is two modules'. | Gathering after an edit reads the modules checked again and no other. |

**R1 and R2 are done** ([The compile server](../deep-dives/command-line#the-compile-server),
`Compiler.typecheckKeptRoot`). The end of a module's check, everything that reads another module's check and not
what it shows, is one function of the modules a build has, and a root is checked without it and then given it. The
root's own check is kept as a package file's is. It was compared with the root compiled whole, table for table, on
a branch that compiles both: over the corpus of 68 edits the root's own check stood every time and every program
was the same, and so were 150 roots of the suite. Six of the suite's differed, each in a package with a module
that has an error: no check of such a module is kept, so each compile of the root checks it again, and two compiles
of the root whole differ from each other in the same way. The root's compile went from 42 ms of an edit to about
25 ms, and what is left of it is R3's.

**R3 is put off.** With R1 and R2 in, a profile has what is left of the root's 24 ms thin: the gathering's own
time 3.5 ms, finding the root's kept check and reading the files it stands on 3.5 ms, the types of what it inlines
2 ms, what it reaches 1.5 ms, and the rest a millisecond or less each. Changing the tables for the gathering would
spare about 5 ms, less than the passes' facts below, which are taken first.

With all three the root is some 10 ms of an edit and allocates little. They are done where the root's compile is
today, in `Library.fs` and `Package.testResult`, and go with it when the backend takes each unit's own
([The unit as an answer, in steps](#the-unit-as-an-answer-in-steps)).
**Step 2.5 has its measure.** A profile of the passes after lowering, for each edit to this program: inlining
26 ms, of which 14 ms reads again what each function's inlining read, to find it the same (`InlineCache`), and
11 ms puts the functions in order, callees first, and finds the cycles of calls; reference counting 13 ms, of
which 11 ms is the fixed point over every function that finds which return an address made from their arguments;
what the program reaches 8 ms; the tests an edit reaches 6 ms; splitting tag returns 5 ms. One of these was a
walk, what each function names, which is now kept with the function (`CoreIrReach.namesOf`): finding what the
program reaches is 1 ms. The rest are facts of the whole program, worked out again from every function, and
shaving them pays little. Two shavings were tried, a table of each body's temporaries kept with the body and one
stack for all the walks of the call graph, and neither moved its step by a millisecond, so neither was kept. One
did pay: the inliner read what each function calls, and which are in a cycle, called once or shown, from tables
in the names' order, where names that begin alike, a package's and a module's, are slow to tell apart, and it put
a function's callees in order though all were inlined into already. Reading those by the names' hashes, and
asking first whether anything is left to order, takes inlining from about 24 ms to 18 ms. Those
facts go when each is kept by the strongly connected components of the call graph, callees first, and worked out
again only for a component with a function that changed, or one that read a summary that did. That is this step
as it is written, and a fact worked out afresh for a whole component is the one the whole pass gives, where one
carried on from the last build's answer could keep facts that only hold each other up.

**The first of those facts is kept**: which functions give back an address made from their arguments, the fixed
point reference counting ran over every function (`CoreIrCounting.addressResultsFrom`). A build that has the
functions the build before had works the results out again, from nothing, for the functions that are other
objects and those in a cycle of calls with one; where one comes out other than it was, for every function that
calls it, however far; and takes the rest as they were. Reference counting went from 13 ms of an edit to 4 to
5 ms. It was compared with the whole fixed point on a branch that runs both: the same for all 69 builds of the
corpus of edits, nearly all of which worked out one function's, and for the 4,407 builds of the backend's tests.

What this leaves as it was: the whole build, which is every first build and every build after an edit the fast way
can't take, is still 0.6 s for this program and still goes through every function. The unit as an answer is what
makes that build quick, and comes after. And nothing of this is kept on disk: a new process builds the whole
program.

### A build in a process that has kept nothing, in steps

Step 2 is about a process that keeps its builds: `--watch`, and the compile server, which a plain command from a
terminal runs in. On 30 December 2026 an edit to a body of the program of 10,000 lines is 0.20 to 0.22 s under
`nanyx test --watch`, and a plain `nanyx test` after one is 0.5 s through the server, which runs the tests the edit
reaches as a watch does. What is left is the build a process makes when it has kept nothing: the server's first of a
program, 11.8 s, and every build where no server is used, in CI, from a script, or with `--no-server`. It is the
same whether the program is new to the machine or one line of it changed, since nothing the compiler makes of the
user's own code is on disk but a command's last result. From nothing, `nanyx test` on that program is 10.6 s:

| Part | Time | Of which |
|---|---|---|
| Generating WebAssembly | 5.3 s | writing each function's text 1.5 s, lowering 1.1 s, inlining 0.8 s, reference counting 0.24 s, reading the text back 0.22 s, and a dozen steps of 0.1 to 0.15 s |
| Checking | 2.4 s | the package's 39 files, several at once, 1.5 s; inferring types 0.55 s |
| Running | 2.1 s | the 495 tests, one after another, 1.5 s |
| Manifests and packages, the library, starting, linting | 0.9 s | |

Generated code on disk is the store ([The store](#the-store)), and what it keeps is a unit's answers, which the
backend does not have yet: its functions are lowered in one order for the whole program, and what it keeps
between builds is kept by the objects of one process. So it is taken in steps that each pay alone, the cheapest
first, and the store is the last of them:

| Step | What is done | Worth, from nothing | Done when |
|---|---|---|---|
| N1 Tests on many threads | Each test runs in an instance of its own already. The tests that are not `@test(#io)` run on as many threads as the machine has, and are reported in their order. | about 1.2 s of 2.1 s | A run of every test takes the time of its longest thread, and reports as it did. |
| N2 The package's own checks on disk | A module's check is written beside the package in the format a cached package's is (`CheckedPackages`), and stands in a new process on what a kept check stands on in one: its own files' text and what its imports show. | about 2 s of 2.4 s, when little changed | A new process after an edit to a body checks one module. |
| N3 The binary from the functions | The text is not the way to the binary ([step 4.4](#stage-4-as-it-is-taken)): a function is written as bytes with names left in, on many threads, and the link numbers them. | about 1.5 s of 5.3 s | No build writes or reads a module's text but `--wat`. |
| N4 Units lowered apart | Names and an order that don't follow the order of lowering (step 2.2), a unit's specialisations its own, and the passes' facts as summaries: [the unit as an answer](#the-unit-as-an-answer-in-steps). Units are then lowered and optimised on many threads. | about 1.5 s of 5.3 s | Lowering and the passes use every thread, and give what they give on one. |
| N5 A unit's answers on disk | The store, with the library's answers shipped in it. A new process reads what stands and compiles the units an edit reaches. | the rest: a new process after an edit is the edited units' work | The server's first build of a program built before is under a second. |

N1 and N2 need nothing of the others. N3 is the link, which the order of work has already; N4 is what step 2 put
off by keeping one process's objects; N5 needs both. The worth of each is from the table above and is a guess
until it is measured.

N1 is done ([Test builds](../deep-dives/test-builds#the-runner)). Running that program's 495 tests took 1.5 s and takes
0.27 s, or 0.09 s with no traces kept. Threads alone gave half of the 1.5 s back: most of it was three temporary
files made, read and deleted for each test's standard streams, which a test that isn't `@test(#io)` no longer has.
Saving each test's trace is what is left, 0.2 s.

#### N2 as it is taken

Measured on that program, before any of it is built: the checks of the package's 77 files, written as a cached
package's are, are 21 MB, take 1.8 s to write on one thread and 0.3 s to read. They are that large because a module's check still holds a copy of what it imports
([step 2.4](#stages-1-and-2-in-steps)). So the step is worth about 1.9 s of the 2.4 s to a new process, less than
the 2 s guessed, and costs a build that checks from source the writing, which is done on the threads the checks
ran on, while the build goes on to generate.

- **A file for each module**, `.nanyx/checked/<hash of its path>-<build>.bin` under the package's root, written
  when the module is checked from source by a process that keeps nothing, and by a compile server's first build.
  A build under `--watch`, and a server's builds after its first, write none: what they keep is in memory.
- **Its ids are its own.** A cached package's file holds its ids in a range chosen by its path, and names the
  files of the modules it imports, which never change. A module of the user's own changes, so its file names no
  other: every id in it that is not the standard library's or a cached package's, an imported module's among them,
  is moved into the module's own range as it is written. A check kept in one process already holds the ids an
  import had before it was checked again, and nothing reads across them; on disk the same holds by construction,
  and two files can't hold one id for two things.
- **What it stands on** is what a kept check stands on (`keptCheck`): its own files' text, by hash, and the
  fingerprint of what each module it imports shows, which is written without ids or places and so is the same in
  another process. A module's file holds the fingerprint of what it shows itself, so a module read from disk is not
  fingerprinted again. It holds the package's modules too, by hash, as a kept check is kept for one package.
- **Side by side first.** With an environment variable set, every module a build checks is written, read back and
  used in place of the check it was written from, over the suite.

Done when: a new process after an edit to a body checks the one module, and reads the rest in under half a
second.

N2 is done ([The command line](../deep-dives/command-line#the-checks-of-a-packages-own-modules)), but for the
half second: a new process after an edit to a body checks the one module, and checking is 0.7 s where it was 2.1 s,
of which reading the 76 others is about 0.3 s and the root the build makes up for the tests, which no file holds,
0.2 s. The check written and read back was used in place of the check it was written from over the whole suite
first. A build that writes the files takes about 0.3 s longer than one that keeps none. Left for later: the tests'
root's own check on disk, and a compile server writing for each program it builds, not the first alone.

These files are a second way to keep work, which [the rules](#the-rules) allow none of: they are not the engine's
store, and what they stand on is told by code of their own (`Compiler.fromModuleFile`), as the checks kept in memory
are (`keptCheck`). They go with those: once `Checked` is asked through the engine (step 2.5), a module's check is
an answer of the store, and N5 deletes `CheckedModuleFiles`.

#### N3 as it is taken

The step's words are a function written as bytes with names left in, on many threads, and numbered by the link. The
emitter writes text, in some 4,000 lines and in the runtime's helpers, which are text themselves, so it is taken in
parts that each pay alone, and the text stays the form a function is written in until the last:

- **N3.1 The functions written on many threads**, done. What kept them from it was what the module numbers as they
  are written: a record layout and a table slot went into a function's text as numbers, which followed from the
  functions before it. A function's text now names both by token, as it names its data, and the numbers are given
  out afterwards in the order the functions come in
  ([Compilation](../deep-dives/compilation#writing-the-functions-on-many-threads)). Written both ways and compared
  over the whole suite first, text for text and table for table. On that program, writing each function's text is
  about 0.4 s where it was 1.38 s. A process that keeps each function's text still writes on one thread: its first
  build is the one that would gain, and is left for N3.3.
- **N3.2 Each function read and assembled on many threads**, done. The whole module's text was read back and
  assembled on one thread, 0.28 s. Each function's text is read on a thread, and its body written on one, once the
  module's definitions are numbered; a body that adds a type to the module is written in its turn. The text is no
  longer joined for a test build. Read and assembled both ways and compared over the whole suite first, field for
  field and byte for byte. It takes 0.05 to 0.15 s: what is left is the collector, which stops every thread when
  it runs. Each is not yet read and assembled on the thread that wrote it, which needs the module's names before
  the functions are written, and saves nothing more until the text itself goes (N3.4).
- **N3.3 The first build of a process that keeps its builds**, done: `--watch` and the compile server lowered,
  wrote and assembled their first build of a program on one thread, since each of those keeps what it makes, and
  that build is the one a person waits for after starting either. It takes the same paths now
  ([Compilation](../deep-dives/compilation#the-first-build-of-a-process-that-keeps-its-builds)): 6.3 s to about
  5.2 s under `nanyx test --watch`. The whole suite was run with every program taking them, whatever its size.
  What is left on one thread in any process: inlining (N4.2), reference counting, the support functions, the
  runtime's helpers and pruning.
- **N3.4 Bytes with no text between**, which is the step's own words, and what [the link](#linking) needs. It
  saves the writing and reading of the text on each thread, which by then is no longer what a build waits for, so
  it comes with N5, not before.

#### N4 as it is taken

The step's words are units lowered apart: names and an order that don't follow the order of lowering, a unit's
specialisations its own, the passes' facts as summaries. That is still what the store needs (N5). What a build that
keeps nothing needs first is its cores used, and for that the order need not go: it is enough that a function is
lowered before its turn, and that its turn can tell whether it was lowered as the turn has it.

- **N4.1 Functions lowered ahead of their turn**, done. Before the build goes through its functions in their order,
  the program's own definitions are lowered several at once, then whatever those ask for or name, and so on
  (`CoreIrLowerModule.lowering`). Each is lowered as the function that asked for it first there asked, under the
  name its key gives it, with what it asks for written down in order. The build then goes through the functions as
  it always did, and each one's turn takes what was lowered ahead if it was lowered at the types, in the way and
  under the name the turn has, and if each function it asked for has the name it took it to have; those are asked
  for then, in its order. Otherwise it is lowered in its turn: where another function asked first at other types, a
  name has a number after it, or a definition has as many specialisations as it may. So everything the order
  decides is decided as it was. No type is numbered for a `Type` value ahead of its turn: a function that needs one
  is lowered in it. Lowered both ways and compared over the whole suite, twice, function for function: the first
  run found a difference, the place a lowering that failed had left on its thread, which the next function's first
  expressions then took; a function's lowering now starts with no place, in its turn too. On that program lowering
  is 0.24 s where it was 0.73 s.
- **N4.2 Inlining ahead of a function's turn**, done, as N4.1 does lowering: a depth of the call graph at a time,
  each function's reads written down, and taken in its turn where the module answers them as it did
  ([Compilation](../deep-dives/compilation#inlining-ahead-of-a-functions-turn)). Inlined both ways and compared
  over the whole suite, twice, with no difference. It pays less than lowering did: 0.49 s to about 0.33 s on that
  program, where the functions of a depth are few and what is left on one thread, reading each function's reads
  again and the 4 in 100 that are not taken, is a third of it.
- **N4.2b The other passes**: reference counting, the reuse passes and splitting tag returns, 0.4 s between them,
  are a function at a time but for the facts of the whole program they read, which are worked out first.
- **N4.3 Units, names and summaries**, the step's own words, with N5.
#### Where it stands on 1 January 2027

N1 to N4.2 are done but for what each says it left. On the program of 10,000 lines, 24 processors, a build the
compiler's own build makes, which times as the released one does:

| | 30 December | 1 January |
|---|---|---|
| `nanyx test` in a new process, nothing of the program's on disk but its checks | 10.6 s | 4.5 s |
| the same with nothing changed since the last run | 2.0 s | 0.36 s, or 0.68 s with each test's trace kept |
| the first build under `nanyx test --watch` | about 6 s | 4.7 s |
| an edit to a body under `nanyx test --watch` | 0.20 to 0.22 s | 0.14 to 0.22 s |
| `nanyx check` in a new process | 2.0 s | 1.5 s |

Of the 4.5 s, generating WebAssembly is 3.0 s, checking 0.7 s, reading manifests and packages 0.4 s, and running
the tests 0.2 s. What a build still waits for on one thread, none of it more than 0.2 s: laying out the module to
lower, the types of inlined definitions, reference counting, the module's tables, the support functions, the
runtime's helpers, and the reads each function's turn makes again. The steps on many threads, writing each
function's text above all, take from 0.35 to 0.75 s from one run to the next, by whether the collector runs during
them.

What is left short of the store, each found by measuring and none yet built:

- **Each file's declaration on disk**, tried and not kept. Reading manifests and packages, 0.4 s, parses every file
  of the package for the module it declares and the defs it marks, though its check is read from disk. With the
  declarations kept beside the checks, that reading is 0.33 s, and parsing, which was nothing, is 0.1 s: a test
  build reads each file's syntax again for the tests it lists and the examples in its doc comments, and the parse
  the declarations made was the one it used. So nothing is gained until what a test build lists is kept too.
- **A program's root on disk**, looked at and left. The root of a program holds the bodies of what it reaches, so
  its check is made in every process: 0.5 s of a `nanyx check` of 1.5 s, and 0.2 s of a test build, whose root is
  made up. The tests' root is checked in two parts (step R2), and its own part could be a file; but the other
  part, gathering the program onto it, is the 240 lines at the end of the check that close over everything the
  check worked out, which a root read from a file has not got. Making it a function of the root's own check and
  the modules is step 2.5's work (`Checked` asked through the engine), and is not worth doing once apart from it.
- **The collector.** With the collector's adaptation off and a youngest generation of 64 MB, the build in a new
  process is 4.46 s where it is 4.85 s, and `nanyx check` 1.34 s where it is 1.54 s, for 400 MB more memory at its
  peak. Neither alone does it. The size can only be given in the environment, before the process starts, so it is
  not the compiler's to set for a command run from a terminal; it is for the compile server and `--watch`, which
  are started by the compiler, and there an edit gains nothing by it.
- **The first build of a process that keeps its builds** is still a second slower than it need be: such a process
  starts with its code compiled quickly, not well (`LongLived`).

None of these changes what a new process does after an edit, which is most of a build again: N5.

#### N5 as it is taken

The store is designed ([The store](#the-store)) and built (`Store`, in `Nanyx.Engine`). What it has nothing to
hold yet is the backend's work, which is kept by the objects of one process and told to stand by reading again what
each function read (`LowerCache`, `InlineCache`, `EmitCache`, the assembler's bodies). So N5 is the steps that were
put off while an edit in one process was made quick, in the order they were written in, and the store last:

| Step | What is done | Done when |
|---|---|---|
| N5.1 What a unit shows lowering | [Step 4.3.3.2](#the-unit-as-an-answer-in-steps): what each unit shows the others for lowering, a line or two for each definition, worked out from the unit's check alone. | Over the suite, each read of another unit's definition has the answer the program's table gave. An edit to a body changes no unit's. |
| N5.2 A unit's tables, and its functions as an answer | Steps 4.3.3.3 and 4.3.3.4, merged together as they were found to need to be: `Prepared` and `Lowered` are the engine's questions. A specialisation is named by what it is of and at what, which lowering ahead already takes it to be (N4.1), and the most a definition has is counted within a unit in a development build. | `LowerCache` and `LowerReads` are gone. An edit to a body lowers one unit. |
| N5.3 The passes and the text by unit | `Optimised` and `Emitted` for a unit, reading the summaries of the units it calls into: what inlining may take from another unit is what that unit shows. | `InlineCache` and `EmitCache` are gone. |
| N5.4 The link | [Step 4.4](#stage-4-as-it-is-taken): the units' functions numbered and joined, and bytes with no text between (N3.4). | No build reads again what a function read to tell that it stands. |
| N5.5 On disk | The engine's answers of a build written to the store as a segment, a module's check known by its fingerprint and not by a number of the process's, and `CheckedModuleFiles` deleted. | The first build of a program in a new process, after an edit to a body, checks, lowers, optimises and writes one unit. |

**N5.1 is measured, and is true as the code stands** (1 January 2027). What another unit reads of a definition by
name is its type, its shape, whether it is foreign, the contexts its annotation requires, the keys of their
members, the contexts the checker found it to declare, and the members it takes as parameters. The first three
are the definition's own. The rest are worked out by functions given every definition of the program, so each was
worked out again for each unit from that unit's definitions alone, with the types of that unit's definitions alone,
and compared: over the 3,102 programs of the suite that are made of modules, 596,074 definitions, none differed.
What they read beyond their unit is the program's and no other unit's: the layouts of its contexts and the
definitions of its types. So what a unit shows lowering is a function of the unit and those, and nothing has to be
cut from the program's tables to have it. It is built with N5.2, which is the first thing to use it: alone it
would be a table nothing reads.
N5.1 and N5.2 are each compared with what is there over the suite before they replace it, as every step of this
page is. They are the largest change to the backend since the core IR, and no step of them makes a build quicker
until N5.2 is whole, which was measured on 28 December ([above](#the-unit-as-an-answer-in-steps)).

#### N5 by definition: agreed on 1 January 2027

This was agreed on 1 January 2027, and takes the place of what N5.2 says below of the steps after the first part
of N5.2.2.

The backend's answers are keyed by the definition, as the checker's are to be
([stage 6](#the-order-of-work)), and not by the unit. A unit is then what is stored together and linked, and no
longer what is worked out together.

**Why it was the unit.** On 26 and 27 December, telling each function of a program to stand was built twice and
saved little: lowering after an edit went from 0.15 s to 0.11 s, with some twenty passes to pay the same each.
Running every pass over one module's functions took 2 to 5 ms, against about 500 ms over the program's
([Stage 4, as it is taken](#stage-4-as-it-is-taken)). So a coarse unit compiled whole was taken over a fine one
proved unchanged.

**What was measured on 1 January.** What that spike paid for was not the engine. It read again every key each
function had read, some 50,000 node ids a build, and lifting gave a third of the program's definitions new ids at
each build, which it no longer does. The engine was measured alone, with a model of the backend: 2,400 definitions,
twenty questions in a chain for each, every answer reading a summary of six other definitions, 50,400 answers.

| | Time | Answers worked out |
|---|---|---|
| A build with nothing kept | 150 ms over what the passes take, about 3 µs an answer | 48,000 |
| A build after no change | 0.3 ms | 0 |
| A build after an edit to one body | 0.3 ms | 20 |
| A build after an edit to one signature | 0.6 ms | 140 |

The engine tells 50,400 answers to stand in a third of a millisecond, because an answer that read nothing changed
is not looked at again. So the cost that chose the unit is not there when the engine keeps the answers.

**The two costs the model left out**, as they were then measured. The model is the engine's bookkeeping and no
real pass.

- **An answer's fingerprint.** An answer was fingerprinted by writing it out when it was worked out. With answers
  of 20 KB the build with nothing kept took 850 ms and not 150, all of it writing and hashing, and a function after
  each of twenty passes is such an answer. **Settled, and built:** the engine works a fingerprint out the first
  time it is needed, which is when an answer that was read is worked out again and what read it is looked at, or
  when the answer is kept in a store. What read an answer writes down the fingerprint it had without having it
  worked out, and one that is the same object then and now is the same. In the model a build with nothing kept
  writes out none of its 48,000 answers, and an edit to a body writes out the twenty it works out again, as they
  were and as they are.
- **A definition's own fingerprint.** A module checked again gives every one of its definitions new nodes, so a
  definition is known to be the one it was only by what it holds: its code and the types of its nodes, written
  without places or ids. **Measured** on the program of 10,000 lines: its 1,972 definitions are 2.5 MB of code
  and 4.6 MB of what is known of their nodes, and are written and hashed in 480 ms on one thread and 170 to 320 ms
  on all of them; the 12 of one module, 88 KB, in 5 ms. So it is paid for the module an edit checks again, about
  what lowering the module costs, and never for a program: a definition told to the engine for the first time has
  no fingerprint worked out (`Engine.SetUnread`), and one of a module no build checked again is not told again.
  Checking by definition removes what is left, since a definition not checked again is then the object it was.

**What it changes in N5.2.** What is merged stays: the backend's engine (N5.2.1) and a module lowered again when
it is checked again (N5.2.2's first part). The steps after are keyed otherwise:

| Step | What is done | Done when |
|---|---|---|
| D1 A definition as an input | A definition is told to the backend's engine with a fingerprint of what it holds. What a unit shows lowering (N5.2.1) is asked by definition. This is also where the second cost above is measured, before anything is built on it. | An edit to one body changes one definition's input, and what no definition shows. The cost of the fingerprints after an edit is written here. |
| D2 `Prepared` | The tables lowering reads by node are a definition's answer, for its own nodes and those of the lambdas lifted out of it. | Over the suite they hold what the program's held. The program's tables by node are no longer built. |
| D3 `Lowered` | A function is an answer, keyed by the definition it is of and the types it is at. It reads `Prepared` of its definition and what the definitions it names show. | `LowerCache`, `LowerReads`, the lowering kept between builds and the lowering ahead of a function's turn are gone. A budget: an edit to a body lowers that definition's functions. |
| D4 The passes and the text | `Optimised` and `Emitted` for a function. | `InlineCache`, `FunctionMemo` and `EmitCache` are gone. |
| D5 The link, and D6 on disk | As N5.4 and N5.5. Answers are stored a unit's together. | As N5.4 and N5.5. |

**What is still open, and is the same question at either grain.** The passes that read more than one function:
who owns each parameter is found over a cycle of calls, which the engine answers as a group
([Groups](#groups)); inlining reads a callee's body, so a function's `Optimised` reads another's; splitting tag
returns reads every caller. The numbers given in order, of types and table slots, stay the link's. Whether a
development build may again inline across modules, which step 4.1 stopped for the unit's sake, is asked again
once D4 is measured.

**D1 is done** (`BackendEngine.fs`, [Command line](../deep-dives/command-line)). A definition is an input of the
backend's engine, and what it shows is asked by definition, where it was asked by unit (N5.2.1). Three things were
found building it:

- **A definition changes with no check of its module.** What the program holds of one follows from the rest of
  the program too: its code from which functions are used as values, which lifting reads, and whether it is
  foreign from what the program is built as. A process that builds more than one program, as the compile server
  does, met both. So a definition is told again when it is made of other objects than the one last told, and not
  only when its module is checked again.
- **Reading every definition from the build costs** 60 to 150 ms on the program of 10,000 lines where it is done
  on one thread, nearly all of it the types of each body. They are read only for a definition that requires
  contexts, which is the only one they are read of, and each definition on a thread of its own. The question
  then takes 0.04 to 0.05 s in a build with nothing kept, as it did by unit, and about 0.01 s after an edit.
- **The comparison was made harder than the suite makes it.** Every read answered from what a definition shows was
  compared with what the program's table gave, with the engine kept for every build of each test process, so that
  each program was built on the answers of the programs before it: about 17.6 million reads, and none differed.
  Run so before the second fix above, 147 did.

After an edit to a body the engine works out what one definition shows. After an edit that adds a definition to a
module that two others import, it works out what the new one shows, where by unit it worked out three units.

**A fault in D1, found and mended on 2 January.** A definition's fingerprint was of the definition written with
its type variables numbered in the order they are met, so that two checks of one text write it alike. But what a
definition shows holds the numbers its check gave its variables, and the functions that call it bind its
variables by them. A module checked again may number a definition's variables otherwise, as it does when a
generic definition is written above it: the definition then had the fingerprint it had, what it showed stood with
the old numbers, and its callers were lowered against them. A build in a process that keeps its builds was not
the build made with nothing kept (`Backend engine - a generic definition whose module is checked again is read as
the check has it now`). A definition and its answers are now written with their variables under the check's
numbers (`Canonical.bytesWithVariables`). It was found by comparing what the program's own definitions show with
the program's tables, the engine kept across programs: two scripts had a definition of one name, numbered apart.
No comparison before it had a module checked again that numbered a definition otherwise.

**D2, as it is taken.** Before any table was cut, each read lowering makes by a node was counted over the
backend's tests by whose node it is: the definition's that is being lowered, another made from the same
definition (a lambda lifted out of it, or the definition a lambda was lifted out of), another definition's, or no
definition's, a node that is in no definition's code. 47 million reads:

| Whose node | Reads | What they are |
|---|---|---|
| The definition's own | 46.3 million | Among them 8,000 by a pattern of a match's arm, which has the type the arm narrows to. None is by a statement or by a written type. |
| Another made from the same definition | 320,000 | A lifted lambda and the definition it was lifted out of read each other's nodes. So what is prepared is a definition's with the functions made from it, and not each function's. |
| Another definition's | 371,000 | Two kinds. The start function reads the program's top-level code, which is the program's own (D3). And a function that calls a definition works out, from the callee's nodes, which type variables the callee's body names and which it prints (`ModuleLowering.NamedVariables`, `PrintedVariables`): they are the callee's to answer. |
| No definition's | 1,300 | A call that finds a derived instance reads the instances of its parts under numbers the checker made for them, which are no node's (`CoreIrLowerMembers.knownDerived`). They are reached from the call's own instance, and are prepared with it. |

So D2 has four parts, each compared over the suite with what the program's tables gave before the next:

| Part | What is done | Done when |
|---|---|---|
| D2.1 What else a definition shows | The type variables a definition's body names, and those of the values it prints, are asked of the definition, and no longer worked out by a caller from the callee's nodes. What it prints follows from what the definitions it calls print, round a cycle of calls too, so that is a group's answer ([Groups](#groups)). | No read by a node is of another definition's node but the start function's. `ModuleLowering`'s tables of them are gone. |
| D2.2 A definition's nodes from its module's check | The checker gives, for a definition, what it found of its nodes: their types, its calls' callees, instances with those of their parts, and associated types. It is read from the check of the module the definition is of, which already resolves the types of a program's definitions one definition at a time (`InlinedTypes`), and is held by that check and by no build. | Over the suite it is what the program's tables hold for the definition's nodes. A definition is told to the engine with it, unread until it is asked for. |
| D2.3 `Prepared` | What the backend makes of those before lowering reads them, the contexts a function value carries, a local function's contexts and the names that mean it, the contexts names are members of, is made for a definition and the functions made from it. Lowering's reads by a node go to the answer of the definition being lowered. | Every read by a node is answered so, and is what the program's table gave. |
| D2.4 The program's tables no longer built | What reads the program's tables before lowering, the coverage and shown-value wrappers, lifting, and the checks for what can't be compiled, reads a definition's. | The program's tables by node are not built, and `InlinedTypes`' own cache of them is gone. |

D2.2 is taken before D2.1, which needs it: the variables a definition's body names are asked of any definition a
call names, and the types of a body can't be read from a build for every definition, as D1 found, nor kept by a
definition that stands, which would keep the build. They are read from the module's check.

**D2.2, the types: done.** `ProgramSources.nodesOf` gives what the check of a program's source module found of
its nodes (`SourceNodes`): a node's type, the type of the function a call calls, and the associated types a call
passes on, each type resolved the first time it is asked for. Over the suite, 17.2 million of the nodes of the
definitions programs hold from their source modules were each compared with the program's tables: each type is
the object the program's table has, or for 1,125 an equal one, and for none another. Two things were found:

- **A program names a module's contexts.** A program with a context of its own named as one of a module's reads
  the module's under another name (`ShadowedContexts`), in the types of the module's nodes too. So a module's
  nodes are read as a program names them, which `nodesOf` is given the program for. Without it 24 types differed,
  all in a host's `run` and `provide`.
- **The coverage and shown-value wrappers make nodes** no check has: 211 of them had a type in the program's
  tables and none in a check. They are of D2.4.

A definition is told to the backend's engine with the types of its body unread (`DefinitionGiven.BodyTypes`),
where D1 read them from the build for each definition that requires contexts. What each definition shows was
compared again with the program's tables, the engine kept for every build of each test process: 17.6 million
reads, none differing. The instances a check found are handed over with what first reads them of a definition,
`Prepared` (D2.3). A check's references are the root's alone, and no source module's are in the program's tables.

**D2.1 is done for the definitions of source modules.** The type variables a definition names, and those of the
values it prints, are its own answers (`BackendEngine`'s `NamedVariables` and `PrintedVariables`), asked by
lowering when a call needs them and worked out from the definition: the types of its own nodes, read from its
module's check, and what its code prints (`Prints`). What a definition prints follows from what those it calls
print, so a round of definitions that call each other is answered together. Three things were found:

- **The variables a body names are those of its own nodes, before the backend adjusts their types.** Over the
  suite they were worked out three ways for each of 14,000 definitions asked: from the adjusted types, which is
  what was read; from the check's types of the definition's own nodes, which gave the same for every one; and
  with the nodes of the lambdas lifted out of it, which gave more for three.
- **The engine is the build's until lowering ends.** Lowering asks it from every thread, so a build keeps it for
  the next only then, where it kept it once what each definition shows was asked.
- **A definition is asked only of definitions the engine has been told.** A call may name a local function or a
  builtin, which prints nothing.

Each answer was compared with what the program's tables gave, the engine kept for every build of each test
process: 177,000 of what a definition names and 305,000 of what it prints, none differing. What is left of the
done-when is the program's own definitions, a script's or a test root's, which are told to no engine yet: theirs
are still worked out by the caller, in `ModuleLowering`'s tables, until they are told as the rest are (D3).

**D2.3 is done for the functions of source modules, and is not a question.** A function of a source module reads
by node from its module's check (`Table.OfUnit`, `SourceNodes`): the types of its nodes, its calls' callees, the
associated types they pass on, and their instances. The program's tables are read by the functions that are no
module's, the program's own. What was found building it changed what `Prepared` is:

- **What is prepared is nearly all the check's.** Of what the backend makes of the tables before lowering reads
  them, only one thing is made for a source module's nodes: the type of a closure over a function that requires
  contexts without parameters is given those contexts. The contexts of local functions, the names that mean them,
  the contexts names are members of and the references to top-level definitions are made from the root's own
  check, and hold nothing of a source module's nodes. So a module's nodes are read from its check, with that one
  adjustment and the nodes the wrappers made beside it.
- **An answer can't hold a node.** A module checked again has new nodes for the same code, and an answer that
  stands because its definition holds what it held would answer by the old ones. So what is read by node is not
  an answer of the engine's: it is read from the check the definition being lowered is of, which the definition
  is told with. What lowering makes of it, a function, holds no node, and is the answer (D3).
- **A function is not always lowered by reading its own nodes alone.** A function that is passed a definition of
  the program's own asks what that one names and prints, which is worked out from that one's nodes: they are read
  as its own functions read them, from the program's tables. Read from the asking function's module, as they
  first were here, 33 reads over the suite found no type where the program's table had one, and no test failed
  for it.

Every read by node of a function of a source module was compared with what the program's table gave, the engine
kept for every build of each test process: 41.3 million reads, none differing. Two things are left for D3: a
definition's fingerprint must cover all that lowering reads of its nodes, which it does not yet (it covers its
code and the types of its body), and the program's own definitions are still read from the program's tables.

**D3, as it is taken.** D3 is taken before D2.4: once a function is an answer, lowering reads none of the
program's tables, and what is left of D2.4 is the passes before lowering. What lowering reads was counted on the
program of 10,000 lines, a build with nothing kept, by the table it is read from:

| What is read | Reads | Of what | Where it comes from when a function is an answer |
|---|---|---|---|
| By a node: types, callees, associated types, instances and the rest | 134,000 | 58,000 nodes | The check of the definition being lowered (D2.3). |
| What a definition shows, across modules | 81,000 | 1,300 definitions | The definition's answer (D1). |
| The same within a module or of the program's own: type, shape, context parameters, foreign declaration | 51,000 | 1,300 to 1,500 definitions | The definition's answer, as across modules: one path where there are two ([rule 8](#the-rules)). |
| Whether a name is a lifted lambda or has a wrapper, is a record's constructor, a shape's wrapper, a member nothing reads, an ambient member, a `use`'s key | 33,000 | 2,000 names | What lifting and the layouts make of the whole program: an input of the program's, as its layouts are. |
| A definition's own code, and that of the generic one a specialisation is of | 7,400 | 2,000 definitions | The definition, which is the input. |
| Where a definition is written | 2,200 | 1,900 definitions | The definition. |
| What a definition names and prints | 1,400 | 100 definitions | The definition's answers (D2.1). |

Beside what it reads, lowering a function does three things that follow from the order functions are lowered
in, which an answer can't: it asks for the functions it calls and is given their names, it numbers the types its
`Type` values stand for, and it counts a definition's specialisations against a cap.

| Part | What is done | Done when |
|---|---|---|
| D3.1 The program's own definitions are told | A script's definitions and a test root's are told to the engine as a module's are, and read their nodes from the root's own check. What a definition shows is read of the engine by every function, its own module's too, and the program's tables of it go. | `ModuleLowering`'s tables and the program's tables by name are gone. The pair under [rule 8](#the-rules) is one path. |
| D3.2 What the program makes of a name | Whether a function has a wrapper, which members nothing reads, the ambient members, a `use`'s keys and the records' constructors are the program's, found over all of it. They are told to the engine as one input each, and read through it. | No read of lowering is of a table the engine was not told. |
| D3.3 A definition's fingerprint is of all lowering reads of it | Its code, and of each of its nodes the type, the callee's type, the associated types passed on and the instances, with those of their parts. | Over the suite, a definition whose fingerprint is as it was lowers to the functions it lowered to. |
| D3.4 Names and numbers that follow from no order | A function is named by what it is of and at what, always, as lowering ahead names it (N4.1). The number a type stands for is given after lowering, by a pass over the functions in the order they are written in. The cap on a definition's specialisations is counted for the definition that asks. | A program lowered in any order of its functions is the same program. Compared by what programs do: the names and the numbers change. |
| D3.5 `Lowered` | A function is the engine's answer, keyed by the definition it is of, the types it is at and how it is asked for. It reads its definition, what the definitions it names show, and the program's inputs, and gives the function with the functions it asks for. The functions of a build are asked for together. | `LowerCache`, `LowerReads`, the kept lowering (`CoreIrLowerModule.Kept`) and the lowering ahead of a function's turn are gone. A budget: an edit to a body lowers that definition's functions. |#### N5.2, as it is taken

On 1 January 2027 the store was chosen over stopping where the times stood, and for another reason than time: one
way to keep work, which a person can read and test, in place of the seven there are. So each part of it is merged
when it makes the code simpler or leaves it no worse, whether or not it makes a build quicker, and what it replaces
is deleted in the same change ([rule 8](#the-rules)).

What it is also for was measured that day. An edit to a one-line script, in a new process, takes 1.2 s in a
released compiler, and a third of that is the standard library read and gathered a whole module at a time: the
program's root reaches every module its imports reach, reads each one's check whole, and gathers them all, to use
a handful of functions. Answers a definition at a time, shipped with the compiler, are what mend that, and no
smaller change does without being a second mechanism.

N5.2 has four parts. Each leaves the compiler working, and each but the first deletes something.

| Part | What is done | Done when |
|---|---|---|
| N5.2.1 The backend's engine | The backend asks an engine of its own process. Its first input is a unit: a source module's definitions as the program holds them, known by its check. Its first question is what a unit shows lowering (N5.1), worked out from the unit and the program's layouts. Lowering's reads of another unit's definition, by name, are reads of that answer. | The reads by name of another unit's definition are gone from what a kept lowering reads again: it reads one answer for each unit it named. An edit to a body changes no unit's answer. |
| N5.2.2 `Prepared` | The tables lowering reads by node, the types of a unit's nodes, its calls' callees and instances, are a unit's answer, made from the unit and not cut from the program's. | Over the suite they hold what the program's held for the unit's nodes. The program's tables by node are no longer built. |
| N5.2.3 `Lowered` | A unit's functions are its answer: its definitions, and the specialisations, lifted functions and wrappers its own code asks for, each named by what it is of and at what. The most specialisations a definition has is counted within a unit in a development build. The numbers `Type` values stand for, and the order the functions are written in, are given by a pass over the units' answers, which keeps one function of each name. | `LowerCache`, `LowerReads`, the lowering kept between builds (`CoreIrLowerModule.Kept`) and the lowering ahead of a function's turn (N4.1) are gone: the units are asked for together (`Engine.AskAll`), which lowers them on every thread. A budget: an edit to a body lowers one unit. |
| N5.2.4 The program's own unit | The start function, the definitions a test build's root makes, and the names the compiler calls are a unit of the program's own, lowered at each build. | No function is lowered outside a unit. |

A unit is known by its check, and a check by a number of the process's until N5.5, where it is a fingerprint of the
text its files had and of what its imports showed. Until then the backend's engine keeps nothing on disk.

What a build makes changes at N5.2.3, so it is compared by what programs do and not by their bytes: the order of
the functions follows the units and not the order they were first asked for in, a definition may have more
specialisations than it had, and two units' copies of one specialisation are one at the link.

N5.2.1 is done ([Command line](../deep-dives/command-line), `UnitEngine.fs` then, `BackendEngine.fs` since D1). Each read it now answers was compared
over the suite with what the program's table gave, with `NANYX_SHOWN_CHECK` set on a branch that is not merged:
about 17.6 million reads in the backend's tests, and none differed. On the program of 10,000 lines the question
takes 0.04 to 0.06 s in a build with nothing kept, and about 0.01 s after an edit, where one unit is worked out.
What N5.2.1 does not yet do is lower fewer functions after an edit: a function's lowering still reads its own unit's
tables by node, which N5.2.2 makes an answer.

N5.2.2 is taken in three parts, which is a change to this plan made on 1 January 2027, with its first part:

- **A module checked again is lowered again. Done.** A kept lowering told a function of a module checked again to
  stand by pairing the ids its nodes had with those they have now, walking the old code and the new side by side,
  and reading again by the new ids: 170 lines, found by reflection over the keys of the reads. A unit is lowered
  whole when its check is another, so that is what an edit now does, and the pairing is deleted. What it lowers to
  is compared with what the cache had, and the object it had is given back where they are the same function at the
  same places, so the passes after lowering still go over the functions an edit changed and no other: their budgets
  (`Features/Core/EditWorkTests.fs`) are as they were. That every read by a node comes after a read of the code
  the node is in, which is what makes a read by an id of the old code harmless, was counted over the backend's
  tests: 46.7 million reads, and none came first but the start function's, which is lowered at every build. Under
  `nanyx test --watch` an edit to the program of 10,000 lines takes 0.17 s, as it did. On examples/thaw, after an
  edit to its module of 580 lines, the backend takes 0.05 to 0.06 s where it took 0.04 to 0.05 s, which is its 60
  functions lowered again, and the edit as a whole 0.17 to 0.25 s over five runs where it took 0.21 to 0.23 s over
  two, which the measure does not tell apart. A script of one large file is the case it costs: every function of the file is
  lowered after each edit to it, though the passes after are not run over them.
- **The tables by node, cut by unit.** `Prepared` is the engine's question, answered by cutting the program's tables
  to the unit's nodes. A function's reads by node are one read of its unit's answer.
- **The tables by node, made from the unit.** Each module's own are handed to the backend with its check, the passes
  that make them run over a unit, and the program's are no longer built.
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
| 2.3 The root gathers | The backend is given the gathered program. The standard library's definitions and the root's own have their names by it, but for those the compiler calls ([Where the steps stand](#where-the-steps-stand)). Those attached to types have theirs already, and an instance finds an attached definition by its type's name, which is its module's too. | The suite passes on the gathered program. |
| 2.4 Imports are scope | The program half of an import is deleted: `Inlined`, the renames by import, `WrittenNames`, and their merging. | An import carries nothing the backend needs. |
| 2.5 Questions | `Declared`, `Syntax`, `Resolved`, `Signature` and `Checked` are asked through the engine, `Checked` a module's definitions at a time, with budgets for an edit to a body and to a type, and for a definition and an export added to a module many import. | `ImportMerging` is gone. This is the rest of stage 2. |

Steps 2.1 to 2.3 change no one's check and are each compared with what they replace across the suite. Step 2.5 is
where the engine first answers the compiler's questions.

### Where the steps stand

Steps 2.1 and 2.3 are done, and 2.2 was done as part of 2.3: a module's own program is worked out from the module
alone and gathered by the root ([Built so far](#built-so-far)). Two things those steps name are not done, and this is
why, and when.

**The names the compiler calls.** The standard library has 87 definitions whose names start `__`, all but five of
them in the prelude: `__less`, `__interpolate`, `__spreadList`, `__mapStoreConverted` and the like. The parser
writes calls of some as it reads syntax, the checker writes others, and the backend knows many by name: it reads a
`__spreadList` to build a list in place, an `__interpolate` to write a string, a `__measuredIntToString` to know a
program holds measured values. 66 constants in the parser and the checker spell those names, and the code that
compares a name with one is spread through every pass of the backend. Tried on 25 December, giving those
definitions their names (`nanyx/prelude:__less`) and finding the compiler's own references through the names each
module writes its imports by ran every sample, and failed 77 tests: programs that leaked memory, allocated more,
or printed a measured value without its unit, each because a pass no longer knew a definition it treats specially.

So these keep the names the library writes them by, as the one exception to a name's form, until stage 4. They are
still one name each, a function of the source alone, and no two definitions share one: the library is one
namespace, and a program reaches one copy of it.

Stage 4 does not give them their names by itself. The name is the easy part, and was working when the tests
failed. What stands in the way is that the compiler knows these definitions by comparing text, with one constant
at two levels: what the source means by `__less`, which is a name looked up in scope, and which function a pass
has in its hands, which is a definition's name. Carried over as they are, the comparisons would fail in stage 4 as
they did here. So stage 4 begins with **a table of the definitions the compiler calls**: a case for each, `Less`,
`SpreadList`, `Interpolate`, with the name the source writes it by and its definition's name. A pass asks the
table whether a function is the library's `SpreadList`, and compares no text. It goes in a pass at a time, each a
move that changes no behaviour, since the table answers with the names the definitions have today. When no
comparison is left outside it, giving these definitions their names is one change, in the table, and the tests that
failed here are what says it is right. It carries on what
[#367](https://github.com/nanyx-lang/nanyx/issues/367) did for the calls the parser writes, which named each in one
place.

**`OwnRenames`.** It stays for as long as those names do. A program may define a `__less` of its own, and the
checker's `x < y` must still reach the library's. Where the module is a program's root, its own takes the name
`main.__less` for the backend, which is the one renaming to avoid a clash that is left. It goes with the exception
above, in stage 4.

Step 2.4 is done for what the backend needs: an import carries no definitions, types, instances, tests, exports or
written names, and a module checked for an import builds no program. Still there, and scope more than program: the
names an import's definitions are inlined under, which a reference is written by; the block-name tables; and the
members of ambient contexts an import carries, which go with how contexts are carried in scope
([Open questions](#open-questions)). They go in step 2.5, with `ImportMerging`.

**Tables that step 2.5 turns into answers.** What each module says of itself for a program is kept in tables beside
the module, by the module's identity, as the renames and an import's contribution were before them:
`ModuleLinking`'s `keptRenames`, `keptProgramItems`, `keptProgramInstances`, `keptProgramTypes`,
`keptProgramContexts` and `keptProgramNames`, `ImportMerging`'s `contributions`, and `RootProgram`'s `kept`. Step
2.5.2 added two of the same kind, `ModuleShows`' `kept` and `fingerprints`. Each is a cache of its own, which
[rule 1](#the-rules) ends. They are a module's own program and what it shows, and become its answers when the
engine first answers the compiler's questions.

## Step 2.5, in steps

Step 2.5 is one row above and is the largest step so far: it is where a check is first kept and found to stand.
Two things in today's compiler stand between it and that, and neither is in the row.

**Ids are handed out by the process.** A symbol and a syntax node each have a number from a counter that every
check in the process shares (`SymbolId.next`, `NodeId.next`). Check a module again and its exports are other
symbols. So an importer's check, kept, would hold symbols its import no longer has, and today nothing keeps one
across a recheck of what it imports. A check can only stand on a module that was checked again if what it took
from that module is the same after as before.

**A check takes its imports whole.** It is given every name each import exports, with its type, and the types,
contexts, units and keywords that come with them (`ImportMerging`), before it looks at a line of its own. It can't
say which of them it used. So the narrowest thing a check can be said to have read is everything its imports show,
and the page's narrow reads, a `Resolved` and a `Signature` for each name a definition writes, need the checker to
ask for a name when it meets it.

The first is small and the second is most of `ImportMerging`. So the step is taken coarse first and narrow after,
which has the larger gain land first: on the 10,000-line program an edit to a widely used function rechecks 62 of
77 files, 3.0 s of work, when it changed no type.

| Step | What is done | Done when |
|---|---|---|
| 2.5.1 Symbols that stay | A definition a module declares at its top level has a symbol whose id comes from its name, not from the counter. Locals keep the counter's: nothing outside a check holds one. | A module checked twice gives its importers the same symbols. |
| 2.5.2 What a module shows | What the check of an importer takes from a module, as one value of its own: the scope half of today's contribution, with nothing of a body in it and no place in a file. It is written canonically, so it has a fingerprint. | An edit to a body leaves the fingerprint as it was, and an edit to a type, an export or an import doesn't, for every module of the suite, checked beside what there is. |
| 2.5.3 Checks through the engine | In a process, `Parsed` for a file and `Checked` for a module are asked through the engine, with what a module shows as an answer between them: a module's check reads its files' `Parsed` and what each module it imports shows. Files are checked together by asking for them together. | `checkedSourceFiles`, `ParsedFiles` and `ParallelChecks` are gone. A budget: an edit to a body checks one module, and no importer. An edit to a type checks the module and those that import it. |
| 2.5.4 Narrow reads | `Declared` from syntax; `Syntax`, `Resolved` and `Signature` for a definition. A check's scope is made from the names its definitions write, each asked for when it is met, in place of its imports merged. | `ImportMerging` is gone, and with it what a module shows as a whole. Budgets: a definition or an export added to a module many import checks nothing but what was added; a blank line or a comment checks nothing. |

What a module shows, in 2.5.2 and 2.5.3, is an answer with a module for its key, which
[rule 3](#the-rules) rules out after `Declared`. It is there to be stood on while the checker still takes imports
whole, and 2.5.4 deletes it ([rule 8](#the-rules)): `Signature` and `Resolved` take its place. The same is true of
`Checked` for a module, which the order of work already has until stage 6.

Steps 2.5.1 and 2.5.2 are done ([Built so far](#built-so-far)), and 2.5.3 is taken in two parts. The first is done:
a kept check stands on what its imports show, inside today's shape, where `checkedSourceFiles` keeps it. That is
the gain the step is for, and it settles what a check must stand on before the engine is given it. The second is
what the row says: `Parsed`, what a module shows and `Checked` asked through the engine, and `checkedSourceFiles`,
`ParsedFiles` and `ParallelChecks` gone. Until then the rule a check stands by is written twice over, once here
and once in the engine it will move to, and [rule 1](#the-rules) is not kept: `checkedSourceFiles` is a cache of
its own, and so are the tables that keep what a module shows and its fingerprint.

Three things 2.5.2 found were 2.5.3's to settle before a kept check could stand on what a module shows:

- **Where a thing is declared.** What a module shows is written without places, but an importer's symbols still say
  where each imported definition is declared, and its errors point there. A kept check holds the places of before
  an edit. Half of this is settled: a module that is checked reads what each module shows as it is now, a
  re-exported module's too, so the root an editor compiles, which is checked afresh, says where things are now. A
  check that stood still holds the old places of what it imports. An importer must ask where a symbol is declared
  when it is asked, by the symbol's name, in place of holding it: that is 2.5.4's, with the rest of what an
  importer holds of its imports.
- **An import's errors.** An importer reports the errors of the modules it imports through its import, and fails
  when one can't be deferred. Those are not in what a module shows. Settled for now by not standing on a module
  that has an error, or imports one: its importers are checked again, as they were. A build that gathers each
  module's errors from the module's own check would let them stand.
- **A program is its root's, bodies and all.** The check of a root gathers the program, so it holds the bodies of
  every module it reaches and can't stand on what they show. A root is checked again when any file it reaches
  changes, and a package's file is a root only if it has an entry point. Gathering the program is a question of its
  own in stage 4; until then a root's check is what an edit to a body costs beyond its own module.
- **Names made from a place or a counter.** A destructuring def's made-up definition is named by its line and
  column, `__tuple_6_1`, so it has another name when a line is added above it. No importer is shown one, but a
  program holds it by that name, and a definition's name must not move with its line.

Step 2.5.3 keeps answers in memory, for a process that goes on: a watching command, the compile server, the
editor. The store on disk, and so a new process finding a check to stand, is stage 3, and needs a checked module
written as bytes, which 2.5.2 does for the part importers read and nothing yet does for the rest.

### The second part of step 2.5.3

The first part made a kept check stand on what its imports show. The second moves that keeping into the engine,
which is where [rule 1](#the-rules) puts it, and deletes `checkedSourceFiles`, `ParsedFiles` and `ParallelChecks`.
It changes how nothing is checked and makes no edit cheaper. It is worth doing for what stands on it: step 2.5.4's
questions are asked through the engine or not at all, and stage 3's store keeps what the engine keeps.

Four things in today's compiler have no place in the engine as it is, and each is settled here before it is built.

**One process, one text for each file.** A compilation is given a function that reads a file: the disk's, or an
editor's, which gives the unsaved text of a file it has open. Two compilations in one process may be given two, and
today's cache compares texts for each. An input of the engine has one value at a time. So the text of a file is an
input of **a world**: a reader and the engine that keeps what was worked out from what it read. A command has one
world, which reads the disk. The language server has one, which reads its buffers. A caller that passes a reader of
its own, as a test does, makes a world for it. The compile server tells its world which files changed, and the
world reloads those ([The engine](#the-engine), asking forward); a command that has no such list reloads every file
its questions read, once, as it starts.

**What a check is of.** A module is checked under a build: its package's table of modules, its host, whether it is
a test build. Today that is compared whole with what the kept check was made under. As a question, a check's key is
the file and the build, and the build is written into the key as a fingerprint of it, so two builds that are the
same build ask the same question. A check that writes a package's checked file is no question: it is made once, in
a process of its own, with ids from another start.

**An import cycle.** The language reports a cycle of imports where the file being compiled enters it, and a module
with such an error is not kept. To the engine a cycle of questions is the compiler's own mistake. So the cycle is
looked for before the checks are asked: the files a file imports are read from its `Parsed`, as `ParallelChecks`
reads them today, and a file on a cycle is checked as it is now, outside the engine, with its error.

**What a listener is told.** A build tells its listener each module as its check starts and ends, and each one it
found checked, which is how `--timings` and the tests of this step count work. The engine counts what it works out
and what it finds standing, by kind and key (`Engine.Measure`). The listener is told from that count, in the
build's order.

| Step | What is done | Done when |
|---|---|---|
| 2.5.3.1 A world | The reader and the engine as one thing a compilation is given. `Parsed` is asked of it, with a file's text as its input. A parse is kept by the text it is of, and its fingerprint is the text's, so nothing is written out to make one. | `ParsedFiles` is gone. A budget: a build with nothing changed parses nothing; an edit to one file parses one. |
| 2.5.3.2 What a module shows, asked | `Shown` is a question of a file and a build, answered from today's check. | `ModuleShows`' tables are gone. |
| 2.5.3.3 `Checked`, asked | A module's check is a question that reads its files' `Parsed` and what each module it merged shows. The check of a program's root is one too, and reads the checks of every module it reaches, whose bodies it holds. | `checkedSourceFiles` and `keptCheck` are gone. The budgets of the first part hold as counts of the engine's: an edit to a body checks one module and the root; an edit to a type checks those that import it too. |
| 2.5.3.4 Checked together | A build asks for the checks of its files together (`Engine.AskAll`). | `ParallelChecks` is gone, and a fresh build is no slower than with it. |

Step 2.5.3.1 is done, but for one thing its row says: every compilation of a process parses in one world, the
disk's, whatever reader it was given, since a parse needs only the text it is told. That is safe because the world
gives a caller the parse of the text the caller told it, and parses apart for one that told it another meanwhile.
A compilation is given a world of its own reader's in 2.5.3.3, where a check reads files through it.

Each is compared with what it replaces over the suite before the old is deleted. `KeptCompiles`, the kept compile
of a test root and the checked files of packages stay until stage 3, which is where what they keep is written to
the store.
# Built so far

- **The engine, in memory** (`compiler/Nanyx.Engine`, the first half of stage 0): `Fingerprint`, `Question`, `Input`
  and `Engine`, which answers a question, keeps the answer with what it read, finds a kept answer to stand or works
  it out again, cuts off where an answer comes out as it was, answers one question once however many ask at once, and
  reports a question that asks for itself, in one asker or between two, as a cycle. A question is handed the `Asker`
  it asks through, so work that moves to another thread still asks through it. The compiler uses its `Fingerprint`
  and asks it for each file's parse (see A world, below).
- **Groups** (in the engine): a question may give a way to work a group of its answers out together. A cycle among
  such answers, through whatever other questions, is worked out that way and not reported; the group grows if it
  meets more of itself; a question that knows its group from the start asks for it as one. Two tasks that each begin
  one of a group both get its answers. `groups.budgets` holds what a group may work out as it forms, stands, changes
  and breaks. With this, stage 0 was built as it was first written. Not built yet, added by the reviews: the short
  way; an asking that isn't written down (`Asker.Use`); and taking shipped answers without looking at what they
  read.
- **Giving an asking up** (the last of the four additions): an input's value may change at any time, from any
  thread, and an asking under way is then given up (`AskingGivenUp`): it stops at the next thing it asks, and at
  the answer it was about to give. What it finished before the change stands, if the change doesn't reach it. An
  answer it finished after may have read what changed as it was, so it is kept with what it read and is not known
  to stand: the next asking looks at it, and works it out again if a read no longer matches. With the four
  additions in, the engine is as [The engine](#the-engine) has it but for the three things above, and step 2.5 can
  ask the compiler's first questions through it.
- **Handles for keys** (the third of the four additions): a key is written out as text once, when the engine
  first meets it, and after that the engine finds what it keeps for it by the key itself. What an answer read is
  held as the engine's own handles, so finding whether it stands follows them, and writes out and looks up nothing.
  The store still holds names: an answer taken from it names what it read, and those names are found the first
  time it is looked at. On the machine these measurements are from, a release build, asking again for one of 2,000
  answers that stand took 110 to 165 ns where it took 160 to 180, and an edit to one text, with the 40 answers
  that each read 50 lengths asked for after it, took 8 microseconds where it took 15.
- **Asking forward** (the second of the four additions): with each answer the engine keeps the answers that read
  it, and when an input's value changes, each answer the change reaches that way is no longer known to stand.
  Nothing else is looked at. There is no revision any more: an answer stands until a change reaches it. With 2
  texts or 500, a change to one looks at its own two answers and at no other, where it looked at every answer the
  question reached; the budgets' `looked at` numbers fell as their file said they would. An answer the engine has
  never found to stand, as one taken from the store is, is looked at from the question down, once, and is then
  reached by changes like any other. An answer that no longer reads a thing is no longer reached by it.
- **Asking for many answers at once** (`Engine.AskAll`, the first of the four additions step 2.5 needs): a command
  asks for a question's answers for many keys together, each as a task of its own, and has them in the order of the
  keys. Two that wait for each other are a cycle, or a group, as two tasks' are, and one that fails fails the asking
  with what it failed with. Asked together or one by one, each answer is worked out once, which `engine.budgets`
  holds.
- **The engine, after its review** (23 December 2026): an answer known to stand is given without a walk up the
  askers for a cycle, which is looked for only where the task that asks is the one working the answer out; a gate
  that is free is taken without the engine's own lock; what is known of an answer is one object that is replaced and
  never changed, so a reader without the gate reads a fingerprint and an answer that belong together on any machine;
  a chain of answers longer than a thread's stack goes on on a thread of its own; a key is written out as text once
  for an asking, not three times; and a fingerprint is made without an array for its hash. In a release build on the
  machine these measurements are from, an answer that stands is given in 180 ns where it took 268, and after an edit
  each answer looked at takes 320 ns where it took 658, at 50 answers deep. Not done, and still the larger costs:
  every answer written as bytes to be fingerprinted, with or without a store; and nothing is ever dropped from
  memory, so a process that goes on grows with every key that stops being asked for.
- **Names** (`Nanyx.Name`, in `compiler/Nanyx.Parser`): the type, how it is written and how it is read back. Nothing
  makes one from a program yet; that is stage 1.
- **A name for each definition** (`DefinitionNames`, the first step of stage 1): the name of a definition, found
  from its file alone: the package from its manifest, `nanyx` for the standard library's or `script` for a file in
  none; the module it declares, or a block's; the definition with its operators in backticks.
  Naming every definition of every program the test suite compiles found no two given one name.
- **Imported definitions under their names** (stage 1, and the start of step 2.2): an imported definition, the
  standard library's among them, goes to the backend under its name, however it is imported, so it is in a program
  once, and an importer's reference to it is written by the symbol the checker resolved it to
  ([Compilation](../deep-dives/compilation)). Still named as before then: each module's own definitions where it is
  the program's root, and the library's definitions whose names start `__`, which the compiler calls by those names. The
  definitions of the import of its host that the compiler writes for a module with an entry point have their names
  too, and a stack leaves the host's `run` out by the alias it is written under. A definition attached to a type has its name as any other does, under an alias or not, and what names one
  without a symbol, as an instance built of attached definitions does, is written through the names the module
  writes its imports' definitions by. A test build's root imports each module under an alias of its own, and what it brings in is named like any
  other: a stack shows `tested/checks:perimeter` as `perimeter` and leaves out `tested/checks:__tests`. Naming every
  definition of 5,706 programs by its own module and comparing found each owned by one module, and only these
  differing. They are named with the rest of stage 2
  ([Stages 1 and 2, in steps](#stages-1-and-2-in-steps)).
- **What a definition reaches is its own to say** (step 2.3): the definitions a program keeps are those its root
  reaches by name, each definition naming what it reaches whatever else the program holds
  (`ModuleLinking.reachedItems`). A member access `x.m` used to keep every definition attached under `m` in the
  whole program, since a read of an attached definition looked like a field's; that read is written as a call of the
  definition by the checker now, so the access keeps nothing. So gathering a program module by module reaches what
  the root's link does.
- **The root gathers its definitions** (step 2.3): the definitions a module's backend is given are gathered from
  the modules it reaches (`ProgramGathering`), each saying its own once, in place of each import carrying the
  definitions of every module behind it, renamed for that import. No definition's name depends on how it is
  imported any more. Comparing the two over the 11,411 programs the test suite compiles found the same definitions
  in every one. Building and running the tests of a 10,000-line program afresh went from 14.8 s to 12.7 s on a
  debug build of the compiler.
- **A program is its root's** (step 2.4, in part): the types of a program's definitions, the contexts they
  declare, the instances their calls find, the contexts their `use`s load and their associated-type arguments are
  gathered from what each module says of its own, and no longer merged at each import. A module checked for an
  import gathers no program and works out no reach. Compared over 12,693 module checks before the switch: types,
  declared contexts and `use` contexts were the same everywhere; instances and associated-type arguments were the
  same but in 13 checks, where a module kept from an earlier compilation carried a second, older check of a module
  the compilation had checked again, and there the gather has those of the check the program's definitions come
  from. A fresh test run of the 10,000-line program, on a release build of the compiler, five runs by turns: 12.6 s
  before the root gathered, 11.6 s after, 11.5 s with this.
- **The root's own definitions under their names** (the rest of step 2.3, but for the compiler's own): the module
  a program is compiled from has its definitions under their names where the backend takes it, `app/main:total`,
  as every module it reaches has. It is not so in the checked module, which the tools read as it is written: tried
  there first, it changed what the linters, live mode and the editor's views saw. So the checked module carries
  what names its definitions (`TypedModule.Root`), and the backend asks for the program (`RootProgram.ofModule`).
  That is the first place a program is a thing apart from a checked module, as [Linking](#linking) has it. Not
  named yet: the definitions the compiler makes and calls by a name that starts `__`, the root's and the
  library's, which wait for stage 4, and `OwnRenames` with them
  ([Where the steps stand](#where-the-steps-stand)).
- **Tests, exports and written names gathered** (step 2.4, in part): a program's tests, what its component
  exports, the names its definitions are written by and whether it keeps the printers of measured values are
  gathered from each module's own. Compared over 12,699 module checks first: tests and exports were the same in
  every one, and written names the same once the modules the compiler's own import of the host first brings in are
  told apart, as the merge told them. The merge also held, in every program, some 70 names of the library's
  definitions as their own modules name them, which no function of a program has; the gather has none. Still
  carried by imports: the members of ambient contexts, which go with how contexts are carried in scope
  ([Open questions](#open-questions)).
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
  compiler, choosing the directory by the compiler's build, forgetting the answers of definitions that are gone, and
  keeping `Linked` and `Compiled` apart from the segments. After its review: a damaged store is one that has kept
  less, with tests that damage one in six ways and change an answer's bytes on disk; until it is saved it holds the
  bytes of the last answer to each key and no other; and a segment is written straight to its file, a segment made
  of others reading one answer's bytes at a time. Still as it was: opening a segment makes a string for every key,
  which is most of the 59 ms.
- **Budgets** (`Budget`, in the same project, and `engine.budgets` beside its tests): the file's format, the check
  that says what differs and what the budget would be, and the first budgets, over the engine's own made-up
  questions. The test that a kept answer is what a fresh engine works out is there too. A budget counts looks as
  well as work: how many times an answer the engine had was looked at to find whether it stands, a kind and
  `looked at`. Since the engine asks forward, that is what an edit reaches, and the budgets say so. The timing job
  after each merge is not built yet.
- `--timings` names each step of each phase, which is how every stage here is measured
  ([Timings](../standard-tools/command-line#timings)).
- The checked library says where each module's nodes and contexts are without the module being read, and the
  backend's passes hand a function on as the object they were given
  ([Standard library implementation](../deep-dives/standard-library-implementation),
  [The command line](../deep-dives/command-line)). Both are steps towards answers that stand alone, made inside
  today's shape, and both go when stages 3 and 4 land.
- A definition's symbol stays. The symbol of a module's own value, type, context member or unit is known by its
  [name](#names) and its kind (`SymbolId.Definition`), not by a number from the process's counter, so a module
  checked again declares the symbols it did, and what its importers hold of it still stands. This is what rustc's
  `DefPath`, GHC's original names and Roslyn's `SymbolKey` are: the name is what a definition is, and a number is
  at most a quick way to hold it. A parameter, a local and a pattern's variable, which no other module holds, are
  still known by the counter's numbers (`SymbolId.Local`); they become their definition's and a place in it when
  a definition is checked alone. A linter, which knows a symbol by a number, is given one made up for the process
  (`SymbolId.numberOf`). Two files of one name that declare no module have one name today (see A loose script's
  module, under [Open questions](#open-questions)), so such a file's path is part of what its symbols are known by
  until that is settled. This is the first step towards a module's check being an answer of the engine.
- What a module shows is a value of its own (`Shown`, in `ModuleShows.fs`): its exports and their types, the types
  and units it sees, the contexts its exports require, what it re-exports, and the few private definitions an
  importer calls by name, the functions that give a field's or a parameter's default. Merging an import reads that
  and nothing else of the checked module (`ImportMerging`). It is written as bytes with no place in a file, no
  syntax node's number, and each type variable numbered by where the writing first meets it
  (`ModuleShows.bytes`, `BinaryData.writeCanonical`), and its fingerprint is of those bytes. An edit to a body, a
  blank line or a comment leaves the fingerprint as it was; an edit to a type, an export or an import doesn't. It
  was compared over the suite before it was merged: each module the tests compile from, a program's root, was
  checked twice more, as it is and two lines lower, some 17,500 comparisons, and all three fingerprints agreed
  once two names stopped being made from a line and from the process's counter. A module checked only as an import
  was not checked again so. What a module shows still holds the machine's paths, in the home of each type and
  unit and in the symbol of a file that declares no module, which is no matter in one process and must be gone
  before stage 3 writes it to the store ([rule 6](#the-rules)).
- **Winch for development builds** (part of stage 5, taken first): a program the compiler runs is compiled for the
  machine by Winch on x86-64 (`ProgramStack.compiler`), on Wasmtime 51, which the compiler moved to from 48 for
  Winch's tail calls. On the 10,000-line program, compiling the module takes 0.08 s where it took 0.3 s, on every
  run and after every edit, and its 495 tests run in the time they did. The suite passes with Winch as with
  Cranelift. Cranelift stays for arm64, for a profiled run, and for the linters and the componentizer.
- **A world** (`World`, in `World.fs`, step 2.5.3.1): a reader and an engine, and the first question the compiler
  asks through the engine, `Parsed`, with a file's text as its input. `ParsedFiles` is gone. A parse is written as
  the text it is of, so its fingerprint is the text's and no tree is written out to make one. A check no longer
  takes a file's parse away: every check of a file from one text reads the same tree, with the same nodes' ids,
  which the suite passed with before the switch. The engine can be told to give no asking up when an input changes
  (`Engine.GivesUp`), which a process of many compilations at once needs: a change to one's file would otherwise
  give up every other's asking. `world.budgets` holds that a build with nothing changed parses nothing, and an
  edit to one file parses one.
- A kept check stands on what its imports show (`Compiler.keptCheck`): while a module's own files read the same
  and each module it merged has no error and shows what it showed the check, the check is not made again, though
  a file one of them read has changed. An edit to a body checks its module again and no module that imports it; an
  edit to a type, an export or an import checks those that import it too (`KeptModuleTests`, `PackageBuildTests`).
  A file of a package is checked as the root of a program only if it is one, so the others hold what is their own
  and can stand. It was compared with a fresh check wherever a check stood: 17 times over the suite and 214 times
  under `nanyx test --watch` on the 10,000-line program, with what the module shows, its definitions' types, its
  imports and its diagnostics the same each time. On that program an edit to the body of a function 62 of 77 files
  reach checks in 0.2 s where it took 1.3 s, and the run after it takes 2.5 s where it took 4.1 s. This is the first
  part of step 2.5.3, done where the old cache is; the engine is given it in the second.
- **What was lately edited, apart** ([its steps](#what-was-lately-edited-apart-taken-first)): a test build made by
  a process that keeps its builds is two modules linked when they are instantiated, the functions of the files being
  edited and the rest (`HotModule.split`, `WasmBinary.assembleEdited`), and the rest's binary and compiled module
  are kept across edits (`keptRest`). The backend keeps what the last build wrote and lowered
  ([The backend's part of step 2, in steps](#the-backends-part-of-step-2-in-steps)): `KeptTail` writes only the
  functions an edit changed, against the tables as they stand, and `CoreIrLowerModule.Kept` lowers again only what
  an edit can reach by imports. Each falls back to the whole build where it can't show the rest stands, and each
  was compared with the whole build over the suite and a corpus of edits before it was merged. None of it is the
  engine's yet, nor on disk.

- **A build in a process that has kept nothing** ([its steps](#a-build-in-a-process-that-has-kept-nothing-in-steps),
  N1 to N4): the tests of a build run on every thread, each in an instance of its own (`Testing.runAll`); each
  module's check is kept on disk for the next process (`CheckedModuleFiles`); the functions' text is written,
  read and assembled several at once (`ParallelEmit`, `WatSyntax.readPiecesApart`, `WasmBinary.bodiesApart`); and
  the functions are lowered and inlined ahead of their turn on every thread (`CoreIrLowerModule.lowerAhead`,
  `CoreIrInline.inlineAhead`). `nanyx test` on the 10,000-line program in a new process takes about 4.5 s where
  it took 10.6 s. Each was compared with what it replaced over the suite. Only the checks on disk outlive the
  process, and they are a table of their own, to go at D6.
- **A fingerprint when it is needed** (in the engine): an answer is written out for its fingerprint the first
  time something needs it, which is when it is worked out again and something had read it, or when it is stored
  (`Features/Engine/LazyFingerprintTests.fs`). An input may be told without one (`Engine.SetUnread`).
- **The backend's engine** ([N5 by definition](#n5-by-definition-agreed-on-1-january-2027), D1):
  `BackendEngine.fs` tells an engine each definition of a program's source modules and the program's layouts, and
  asks it what each definition shows the functions that name it. A process that builds again keeps the engine.
  It is the backend's first answer that the engine keeps. Beside it, what the engine was last told is kept in two
  small tables of the build's (`BackendEngine.Asked`), so that a build tells it only what may have changed.
  Lowering, the passes and the text are still kept by the caches named in
  [The backend's part of step 2, in steps](#the-backends-part-of-step-2-in-steps), less the pairing of node ids,
  which is deleted.

# Open questions

- **A loose script's module.** A script has no package and often no module name. Its name must be the same each
  time it is compiled, so it can't be made up afresh, and must not hold the machine's paths, which would be written
  into what is built from it. The proposal is its file's path from the script that is run, `script/lib.util:helper`,
  with the store keeping a script's answers by the folder it is in. What the path is taken from is not settled.
- **Contexts.** Ambient contexts and a context's members are woven through import merging today. With one name
  each, the renaming of a context another shadows should not be needed, but that code has not been read closely
  enough to be sure. `Resolved` as [Narrow reads](#narrow-reads) has it rests on the same reading: that what a name
  could mean is known from syntax and scope, and only the choice among them needs a type. A bare name that a
  context's member answers to, where the context is one the check infers, is where that is least sure.
- **Inlining in development builds.** How small a function must be to be inlined across functions, and whether
  across modules of one package at all, is to be measured, not decided here.
- **The program's output modules.** A development build generates code a source module at a time
  ([Stage 4, as it is taken](#stage-4-as-it-is-taken)); whether each such unit is an output module of its own, or
  all are linked into one, is this question, and is settled by what is quickest. One output module for the program beside the library's is the first cut.
  Compiling it for the machine is the one cost after an edit that still grows with the program. With Winch it grows
  a fifth to a seventh as fast, so one should do for a program several times 10,000 lines. Whether a larger one is
  split, and by which rule, is measured before stage 4 and not at stage 5
  ([The order of work](#the-order-of-work)). The rules thought of so far: an output module for each module of the
  source, or for each package; a module's tests apart from its other code, since nothing calls a test; and, in a
  watching process, what was lately edited apart from the rest. One for each function was measured and is too fine:
  2,000 small functions as 2,000 output modules compiled from nothing ten to thirty times slower than as one, and
  called each other about eight times slower.
- **Winch in development builds.** The runtime's engine is made with Wasmtime's defaults today, so `run` and `test`
  compile with Cranelift and its optimisations. Measured on 22 December 2026 with Wasmtime 51 on x86-64 Linux, two
  cores, on modules made by copying the 31 functions of one end-to-end fixture 50 to 800 times, 172 KB to 2.8 MB of
  WebAssembly: Cranelift took about 0.87 ms for each KB, Cranelift without its optimisations 0.64 ms and Winch
  0.13 ms, at every size. Winch took all 25 end-to-end fixtures, ran `return_call` and `return_call_indirect` in
  constant stack with epoch interruption on, gave a trap its frames, and wrote the same bytes each time. Its code
  ran a loop of calls 1.15 times slower than Cranelift's and a loop over memory 1.5 times slower. Still to be
  confirmed:
  - the same on arm64, where Winch had tail calls later than on x86-64, and where development builds are still
    Cranelift's;
  - how much longer a program that computes for long takes, which the suite's tests, each a few milliseconds, don't
    show.

  Done since, on x86-64 ([Built so far](#built-so-far)): the compiler ships Wasmtime 51, asks its C API for Winch,
  and the whole suite passes under it, the crash stacks, the debugger and coverage among it.
- **A tag's hash.** [Linking](#linking) has a tag's hash and order come from its name, so that its number can be
  the link's own. Two ways: the link writes a table in static data, from a tag's number to a hash of its name, and
  hashing a tag is a load from it; or the hash is a constant wherever the code knows which tag it has. The cost is
  to be measured on a map with tags for keys. A module has at most 32,767 tags, by the 15 bits a tag's code has,
  and in a development build the library's and the program's share them.
- **Tags from function values.** A function value gives its tag whole ([Giving back a tag](#giving-back-a-tag)), so a
  lambda that isn't inlined allocates each `#some` it gives `list.filterMap`, which takes it apart at once. Every
  function value whose type gives a tag could give parts instead. It would have to be all of a type or none, since the
  caller can't tell them apart, so a lambda that passes on a tag it already has would take it apart, and a caller that
  keeps it would build it again. How often each happens is not measured.
- **A function that both makes tags and passes them on.** By the rule it gives them whole, so the tags it makes are
  allocated even for a caller that takes them apart at once, where today's second version would save that. Giving
  parts would instead cost a new cell for a tag that is passed on and kept. Which is better is to be measured.
- **Kept outcomes and a plain `nanyx test`.** Today a watching command runs only the tests an edit reaches, and any
  other `nanyx test` runs every test, each time with a new seed. With `Outcome` kept on disk, a plain `nanyx test`
  could run only what changed too. That is faster, and it is another promise: a test that draws random numbers
  would not be given new ones until something it reaches changed. Whether a plain run uses kept outcomes, or only
  `--watch` and `--impacted` do, is not settled.
- **The library's module, the first time.** A development build compiles the whole library's module for the
  machine, used or not, where today only what a program reaches is compiled: the library is 18,700 lines. That is
  paid by a new install's first command, and again after each new build of the compiler. With Winch it is several
  times less than with Cranelift. Shipping the module compiled, for each platform a release is built for, would
  take it away, if Wasmtime takes code compiled on another machine of the same kind.
- **A fingerprint without the bytes.** An answer's fingerprint is of its bytes. A process that keeps no store no
  longer writes an answer out unless it is worked out again and something read it
  ([N5 by definition](#n5-by-definition-agreed-on-1-january-2027)). One that keeps a store still writes every
  answer out when it is worked out. Whether that is done after the build, or the answers are flat enough that the
  bytes are the answer as it is held in memory, is to be measured when the backend's answers are stored (D6).
- **What a command costs before it asks anything.** A command that finds its work kept takes 57 ms for a one-line
  script and 64 ms for 10,000 lines today, on the machine the releases are timed on: the process's start and the
  reading of its files together. So the process's start is no more than that, and a build ahead of time to native
  code (Native AOT), which is still .NET, could save part of it at most. What the goals of 0.1 s and 0.2 s can't
  afford on top of it is the store's index, 59 ms for 50,000 answers. The short way never opens it when nothing has
  changed; after an edit it should be read where it lies, not built into tables on every open. About 0.16 s of
  `nanyx hello`'s 0.98 s is none of the three costs the table at the top names, and where it goes is not measured.
- **Checking from nothing.** The goals are all for work that is kept. A first build, a build on a machine that has
  no store, a change of branch and every new build of the compiler, whose store starts empty, check at today's
  speed until stage 6, the last: on the machine the releases are timed on, 4.7 s to check 10,000 lines from nothing,
  6.3 s to build them and 8.5 s to test them. Whether there should be a goal for it, as lines checked in a second
  from nothing, and whether stage 6 should come sooner for it, is not settled.
- **A generic definition at each type.** Both kinds of build lower a generic definition apart for each type it is
  used at, which is the largest trade of compiling time for running time the language makes, and
  [the principle](#the-principle) would have a development build not make it. It can't be otherwise while a value
  has no one form every type shares, and giving it one is a change to the backend as large as this page. Written
  here so that it is a decision and not an oversight.
- **The language server.** It keeps its own view of checked modules today. It should ask the same questions; when
  it moves is not placed in the order above.
- **The implementation language.** The design does not depend on F#. Its stages are functions from keys to answers,
  which is what would let one be ported. That is a question for after stage 5.
