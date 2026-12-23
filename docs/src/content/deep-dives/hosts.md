---
title: "Hosts"
description: "How the compiler builds hosts, the console host and the HTTP host"
order: 9
---

Choosing a host, the console, HTTP and playground hosts, writing a host package, foreign functions and host memory are
described for users in [Hosts](../standard-tools/hosts). This page says how the compiler builds hosts, and why they have
the shape they do. The hosts still to come and the open questions are on [Hosts](../work-in-progress/hosts) in Work
in progress.

# How it's built

A program finds its host, sees its prelude and hands its entry to the host's `run`, and the module that comes out
imports only the foreign functions of the code it keeps. The list below says more of each step:

```mermaid
flowchart TD
  named(["The host a manifest or a script names<br/>(Manifest.check, Script.readFrom)"]) --> read["Read the host's own manifest<br/>(Package.hostIn)"]
  read --> prelude["Import the host's prelude into each module of the program<br/>(Library.checkModule)"]
  prelude --> entry["Append __host.run(main) for the @entry<br/>(Attributes.applyAttributes)"]
  prelude -->|"a host that takes several parts"| root["Make a root that passes their record<br/>(EntryRoots.make)"]
  root --> entry
  entry --> fit["Check the entry fits run's parameter, or NYX0237<br/>(Hosts.entryMismatch)"]
  fit --> inline["Inline run and the entry into the start<br/>(CoreIrInline.inlineCalls)"]
  inline --> reach["Keep what the start reaches<br/>(CoreIrReach.reachedFrom)"]
  reach --> imports(["Import only the foreign functions it calls<br/>(CoreIrFacts.collect)"])
```

- **A host declares itself.** A host package's manifest has `host = (root = "...", prelude = "...")` in its `package`
  (`Manifest.checkHostDeclaration` checks it, `HostPackages.ofManifest` reads it into `Manifest.Declares`). `Host`
  (`Hosts.fs`) is what the compiler knows of one: its package, its root module, its prelude, its directory and the
  attributes that mark a program's entry points. The
  compiler keeps no table of hosts: a host is a package like any other, found by its version from the package index,
  the version the compiler ships among them, or by its path, and read from its manifest
  ([Shipped packages](./shipped-packages#how-shipped-packages-are-built)). `HostPackages.console` is the console host, read
  from the compiler's own copy, which a loose script runs under unless it names another. The host is imported as
  `nanyx.cli.host/cli.host` (`Host.Import`), and its prelude as `nanyx.cli.host/cli.prelude` (`Host.PreludeImport`).
- **A package chooses its host.** `Manifest.check` reads the manifest's `host`, `(package = "nanyx.cli.host", from = #version("0.28.0"))` or `(package = "acme.host", from = #path("../acme.host"))`, into `Manifest.Host` (a `HostEntry`; none without a
  `host` field: a library, whose `@entry` `Attributes.applyAttributes` reports as `NYX0031`). A host the compiler
  doesn't ship, named without a path, is `NYX0023`, saying how to give its path; a host with both a path and a version
  is an error. Its `settings` are a record, checked against the settings the host declares, with their defaults, in its
  own manifest (`Host.Settings`, `HostSettings.errors`) once the host is read. `Package.ofManifest` reads the host's
  own manifest (`Package.hostIn`): its name must match, and it must declare itself a host. The host's package travels
  with the package's module table (`PackageModules.Host` and `PackageModules.HostPackage`), so every compile of a
  package's file, the language server's included, passes `@entry` to that host's `run`, and the host's imports resolve
  in its own package. `--host` on `run`, `build` and `check` replaces it with a host the compiler ships or the
  directory of one (`Package.withHost`); on a script it is a usage error.
- **A script chooses its host.** `Script.readFrom` reads a script's `::host` and `::install` directives into the
  entries a manifest's `host` and `dependencies` would be (`Manifest.hostEntry`, `Manifest.dependencyEntries`), so they
  are checked as a manifest's are, with the same errors, at the word each is about. `Package.scriptModules` reads the packages
  they name, the console host when there is no `::host`, into a module table for the script's build
  (`PackageModules.Script`): it has no files of its own, so every file of the build in no package it depends on is the
  program's (`PackageModules.isProgramFile`), and its imports are found by path, but for an import of a dependency's
  public module, `acme.util/strings`. `Script.compileSourceReading` compiles a script in that build, for `nanyx run`
  and the language server alike. A script with neither directive compiles in no build.
- **Which modules see the host.** A module of the program itself runs under the build's host: it sees the host's
  prelude and may declare the `@entry`. A module of a package the program depends on, of the host's own package, or
  of the standard library has no host (`checkModule` in `Library.fs`).
- **The host's prelude.** A module with a host imports its prelude after the standard library's, as an implicit import
  that the module's own imports win over. The contexts the prelude re-exports are those the host provides
  (`providesContexts` in `ImportMerging.fs`): importing the module that declares one, as the prelude does, binds the names
  of its members, so they are ambient (see below). An import that selects a context, as the prelude's
  `export nanyx.cli/console (Console, ...)` does, selects its members too.
- **`@entry` calls the host's `run`.** `Attributes.applyAttributes` imports the host under an alias of its own
  (`__host`), so that it can't clash with the program's names, and appends `__host.run(main)` to the module as its
  start. The entry point passed to `run` is at the attribute's span, so a mismatch there is the entry not fitting the
  host: `NYX0237`, reported at `@entry`, with the type the host expects and the one the entry has.
- **A host may name the attributes.** `Host.Entries` is what its manifest's `entries` names, checked by
  `Manifest.checkHostEntries` as a value, since its fields are the host's own (`ManifestTypes.isUntyped`), or `@entry`
  alone. With one attribute, the module that declares the def calls `run`, as above. With several (`Host.TakesParts`),
  each marks a part of the program, and the parts may be in different modules, so none of them can make the call: the
  build has a root of the compiler's making, as a [test build](./test-builds) has.
  - `EntryRoots.marked` reads the defs each source file marks from its syntax, as the file's module is read
    (`FileDeclaration.Marked`), before anything is checked. `Package.withEntries` finds the package's entry points among
    them, once its host is known: a repeated one is `NYX0043`, and a missing one is `NYX0061`, which the build reports
    and a test build doesn't.
  - The root is `__entry.nyx` in the package's directory, which isn't on disk (`EntryRoots.make`,
    `SharedFiles.generate`). It imports the parts and marks their record: `@entry def __program = (model = __entry_model,
    view = __entry_view)`. From there it is any entry point that is a record.
  - A module's check is kept for as long as its package is the same, so the package's modules know only the root's path
    and its attributes (`PackageModules.EntryRoot`). Where each part is marked is in `Package.EntryRoot`, since an edit
    above an attribute moves it.
  - A part needn't be exported, so its module also gives it under a name no source can write, `__entry_model`
    (`ComponentDefs.Parts`), as a file gives what its blocks export (`CheckedModule.BlockReExports`). It is the same def,
    with the contexts it requires, and only the root imports it. The root describes the program's types for the host, as
    the browser host's timeline writes a model, so importing a part also carries in every type and unit its module sees,
    under names the root doesn't use (`ImportMerging`'s `CarriedTypeDefs`).
  - An editor compiles one file, so `PartChecks` makes the root for a file that marks a part, and says of that file's
    parts what the build would. A missing part is said in the manifest (`Package.compileManifestFrom`).
  - A script has all its parts, so it needs no root: `Attributes.recordOf` appends the record and the call of `run` to its
    own module, each field at its part's attribute.
  - The root is compiled last, from the modules the build has checked. What doesn't fit is said at the part
    (`EntryPoint.Parts`, `Hosts.fieldMismatch`), and any other error in the root's text, which nobody wrote, at the part
    whose field it is in (`EntryRoots.placed`). These errors aren't deferred to run time, since there is no program to run.
- **The host fixes an unannotated entry's contexts.** A def that writes no type is inferred to require what its body
  needs, so an entry point is too, but the host decides which contexts it has, as a written type would. Inference records
  where each unannotated def comes to need each context (`InferState.ContextNeeds`): a call needing an ambient context
  (`Contexts.needAmbientContext`) or a scoped one that nothing in the body supplies, and, once the module's requirements
  are worked out, a call to another unannotated top-level def that needs one. A call to a local def that writes no type
  isn't recorded for an ambient context, since the def's body is in the entry's and its calls are recorded already. Where
  the entry fits `run` but for contexts, and every context `run` doesn't provide is needed at a recorded call,
  `Hosts.unprovidedAtCalls` reports `NYX0237` at each of those calls, with `@entry` as a related location, instead of at
  `@entry` (`ContextNeeds`). The test host's `NYX0312` moves to the calls in a test the same way (`TestChecks`). An
  `@component` export writes its type, so its `NYX0237` stays at the export.
- **A record entry is checked from the outside in.** `Library` gives inference the type of `run` for each `@entry` def
  (`InferState.EntryRuns`). For an unannotated def whose value is a record literal, `EntryRecords.expect` settles the
  variables of `run`'s parameter by the fields whose values name defs of known types, as the browser host's `update`
  settles its model, and expects the literal at what is left. Fields at odds with the fewest of the others settle first
  (`inAgreement`), so that a model two others don't share is the one that doesn't fit. `checkFields` then
  constrains each field where it is written (`InferState.EntryFields`): a literal's mismatch is reported as any
  literal's is, with the field it is in (`Diagnostics.inField`), another field's as `NYX0237` at the field
  (`Hosts.fieldMismatch`), and the entry is then not reported as a whole. Where the field fits `run` on its own, the
  error says which other fields it is at odds with, and points to them: those that don't fit `run` together with it,
  each pair tried apart (`EntryRecords.conflicts`). `run`'s type is all that relates them, as the browser host's gives
  `update` and `view` one type of message. Two types the error writes alike, each module's own `Msg`, are told apart
  after them (`Namesakes`).
- **`run` ignores what the entry returns.** Its parameter is `[Console] () -> a`, not `() -> ()`, so that an entry
  whose block ends in an expression (`dbg(x)`) fits, and its value is dropped.
- **`HostRuntime`** is declared in `nanyx/host.runtime`, a context with no members: the capability that lets code
  call [foreign functions](./foreign-functions) and use `nanyx/host.memory`. With no members, a function that requires
  it is passed nothing, and the type checker treats it as available wherever it is required, so `Hosts.runtimeErrors`
  reports `NYX0238` in any module but one of the build host's own package or of a host library it depends on (`isHost`
  in `Library.checkModule`, `PackageModules.HostLibrary`), `nanyx/host.runtime` and `nanyx/host.memory`, by what each
  call calls: at
  each top-level def that requires it, as its written contexts say or a call in it does, other than a foreign function,
  which any module may declare, and at each call at the top level that requires it, other than the call of `run` that
  `@entry` makes. A module that calls a host's `run` itself needs `HostRuntime` for it, so that is an error too.
  A host checked or packed on its own is the build's host for this (`PackageModules.DeclaresHost`), and a host library
  checked or packed on its own may require it too, so `nanyx check` and `nanyx pack` accept either as a build under
  the host does.
- **Where the entry's `Console` comes from.** Every entry is passed the members of the `Console` that `run` `use`s, so
  it reads and writes through the host. An entry that doesn't write its type, which is most programs, infers `Console`
  as an ambient context, because the host's prelude brings `Console`'s names in. A def that infers an ambient context takes its
  members as a def that writes it does: `InferModule` adds the contexts it inferred to the def's annotation for the
  backend (`[Console]` on its own, or after the parameterised contexts it was given), and the backend gives a function
  named as a value the contexts without parameters it requires (`CodeGenContexts.carryPlainContexts`), so `run(main)` passes
  `main` its members rather than closing it over the module that declares `Console`. Nothing wires `Console` to the entry by name.
- **Scripts run under the host.** A module without an `@entry` whose top level has statements is a script, and its
  statements are its entry point: `Scripts.asEntry` makes them the body of a lambda, followed by `()`, and appends
  `__host.run({ ... })` to the module, importing the host (a script sees the host's prelude, as any program's module
  does).
  The lambda is not given `Console`'s members as a lambda passed to `run` would be
  (`Contexts.extendEnvForLambdaArgument`): its statements are the top level, and see the script's own names and
  ambient contexts as top-level code does. A script's value that needs a context, directly or through the functions and values it
  names (`def line = readLine()`), is inferred in a scope of its own (`ScriptValueScope`) that records what it
  needs. A lambda written in the value is not run by building it, so what it calls is its own type's, not the value's
  (`def handlers = (log = { m -> println(m) })` needs nothing). Once the module is inferred, those values (`InferState.ScriptEntryValues`) move into the entry point as local
  defs, in the order written, so each is computed once
  ([#1257](https://github.com/nanyx-lang/nanyx/issues/1257)). A value that needs no context stays at the top level,
  where a function can name it, and is built on its first read
  ([Memory management](./memory-management#core-ir)). A function that names a value that moved, or a statement that reads one before its def,
  is `NYX0239`. The ambient contexts the statements and the moved values need through unannotated functions are
  only known once the module is inferred, so the lambda's type is given them then (`InferModule.withEntryContexts`),
  and the host passes their members. Once typed, the entry point is a def of its own, `def __script: [Console] = { ... }`,
  which `__host.run(__script)` names (`Scripts.asDefinition`), so a lambda in a statement captures its members as a
  lambda in any def does. Statements beside an `@entry` are a script entry too, run before the `@entry`'s. A value that needs a context in a module with no statements, which nothing would run, is an error
  at the value. A script carries only the members of the host's contexts that it calls, as an entry program does
  (see `Env` below).
- **`Console` only comes from the host.** `nanyx.cli/console` declares the context and `print`, `println`, `eprint` and
  `eprintln`, but no instance: the line reading lives in the console host alone. Importing a module whose contexts
  the host provides (those its prelude re-exports) binds the names of its plain contexts' members, `readLine` and the
  rest, each a symbol of its own (`ImportMerging.mergeImport`), so `Console` is still an ambient context: a script's
  statements and an unannotated def can call `readLine()`, and the def infers `Console`. A member of a context a def
  declares, or a `use` loads, shadows an imported function of the same name, and takes none of its contexts
  (`Contexts.contextRequirementsOf`): a def's own `println` member is not the prelude's `println`. A function named as a value carries it in its
  type (#1288), and an unannotated one carries those it was inferred to require, its own and those of the functions it
  calls (`Contexts.inferredAmbientContexts`), found once for each function it reaches however many paths reach it
  ([#1458](https://github.com/nanyx-lang/nanyx/issues/1458)). A def that writes `[c.Console]` for an aliased import is passed the members as `[Console]` is: the
  backend reads the layout of the context's own name (`CodeGen.layoutOf`), and a member called under the alias,
  `c.write`, is written by its own name for the backend (`ModuleLinking.writeMemberAliases`).
- **A context the host doesn't provide.** An imported function may require a context the module can't name, as a
  library's `[Console]` function does under a host whose prelude doesn't bring `Console` in. Where the imported module
  has it as an ambient context, it is carried in (`InferState.CarriedAmbientContexts`). Under a host, one that isn't
  carried in can only come from the host, which doesn't provide it, so `ImportMerging.mergeImport` records it in
  `InferState.UnprovidedContexts`, and a call to a function that requires it is `NYX0205`, naming the contexts and the
  host (`Contexts.ensureContextAvailable`, [#1811](https://github.com/nanyx-lang/nanyx/issues/1811)). `HostRuntime`,
  which only a host may require, is left out: it has an error of its own, `NYX0238`.
- **`Env`** is declared in `nanyx.cli/env` (`args`, `variable`, `exit`), and `run` `use`s it beside `Console`, with
  `FileSystem`, `Http` (see below), `Random`, `Clock` and `Tcp`, so its parameter is
  `[Async, Clock, Console, Env, FileSystem, Http, MemoryCache, Random, Tcp] () -> a`; an entry that requires fewer
  contexts fits. The host's prelude re-exports
  `Env`, so its members are ambient names in every module of the program. Its members are functions of the host's own
  over WASI's `args_sizes_get` and `args_get`, `environ_sizes_get` and `environ_get`, and `proc_exit`, declared with
  `@extern`, with their buffers allocated with `nanyx/host.memory` (see
  [Foreign functions](./foreign-functions#whats-built)). `run` passes the members of both contexts to every entry,
  but the inliner inlines `run` and the entry into the start ([#1469](https://github.com/nanyx-lang/nanyx/issues/1469)),
  the entry whatever its size, since the module calls it once ([#1883](https://github.com/nanyx-lang/nanyx/issues/1883)),
  so a member nothing calls is never built, and a program contains only the members it calls and imports only what
  they call ([#1497](https://github.com/nanyx-lang/nanyx/issues/1497)): hello world imports `fd_write` alone. A
  program that reads `args()` imports no `environ_*` function, and one that reads only `variable` no `args_*` one
  ([#1766](https://github.com/nanyx-lang/nanyx/issues/1766)): `entriesOf`, which reads either list, is passed the
  list's two WASI functions, each wrapped in a lambda the inliner removes, rather than a tag it matches on, which
  built both lists' code into every caller. `nanyx run` passes what follows the
  file or package as the arguments, after the program's name, and the process's environment variables (see
  [`nanyx run`](../standard-tools/command-line#nanyx-run)); an `exit(0)` part-way is a clean end, which `--check-memory` doesn't
  count as a leak. A script's entry point requires only the plain contexts that are ambient in its module
  (`Scripts.withAmbientContextsOnly`): a statement that calls a function whose type is an error would otherwise leave it
  requiring all that `run` provides, `Env` too in a script that doesn't import it.
- **`FileSystem`** is declared in the shipped package `nanyx.fs`, which the console host depends on; its prelude
  re-exports `FileSystem`, with `Path` and `FsError`, the types its members name: a program module sees `run`'s
  parameter type, so it must be able to name the members' types. A program reaches its functions by importing
  `nanyx.fs`'s modules, with `::install nanyx.fs` or a manifest's `dependencies`. `FileSystem`'s members are named
  for what they do on their own (`readFile`, `writeFile`, `pathExists`, `listDirectory`, ...), since the prelude makes
  them ambient names. `listDirectory` gives names in any order, and `dir.list` sorts and joins them, so another host
  has less to do.
- **The file system on WASI.** The console host's `FileSystem` is written in the host library `nanyx.wasi`, in `preview1.system.files.nyx`, a `@partial` fragment of its module `preview1.system` (a package's modules are assembled from their fragments as a program's are, `PartialModules.otherFragments` searching the host's packages too), which `cli.host`'s `provide` loads with `Console` and `Env`, on WASI's
  `fd_prestat_get` and `fd_prestat_dir_name`, `path_open`, `fd_read`, `fd_pread`, `fd_write`, `fd_close`,
  `fd_filestat_get`, `fd_readdir`, `path_filestat_get`, `path_unlink_file` and `path_create_directory`. A path is
  found in the runtime's preopened directories: a relative one in the preopen named `.`, an absolute one in the
  preopen whose name starts it (compared without case when it starts with a drive), and one in none is
  `#permissionDenied`, as is a relative path that climbs out of `.`, which WASI refuses (`ENOTCAPABLE`). WASI's error
  numbers map to `FsError`. `WasmRunner` (`Nanyx.Compiler.Runtime/Runner.fs`) takes the directories a program may
  reach, the current directory first: it preopens that one as `.` and by its absolute path, and each other by its
  absolute path, written with `/`. `nanyx run` passes the shell's directory and each one an `--allow-dir` names
  (`Program.RunIn`). `file.lines` reads 64 KB at a time through a member of its own, `readFileChunk(at, offset,
  length)`, which opens the file, reads the chunk with `fd_pread` and closes it again, so a sequence abandoned before
  its end holds no file, and pulling a sequence again reads the same lines again. The host's `readFileChunk` gives an
  error, not an empty chunk, for an offset past the file's end, so a file cut short between chunks is caught.
- **Files in memory.** The console host's manifest declares a third root, `filesInMemory = "cli.host.memory"`
  (`HostPackages.filesInMemoryField`, `Host.FilesInMemory`), whose `run` calls `cli.host`'s `provide` with the entry
  inside `nanyx.fs`'s `filesystem.overlay`: a `FileSystem` over the real one that keeps a map of what the program wrote,
  made and deleted, and reads through to the real files for the rest. `nanyx run --files-in-memory` builds the program
  under `Host.InMemory`, the host with that root in place of its own, as a component build swaps in its component root
  (`Package.inMemory` for a package, `Script.compileFileRehostedReportingIn` for a script). It is chosen when the program
  is built, not by an import of the runtime's own or a variable read at run time, so that a program built without it is
  unchanged, and still runs under any WebAssembly runtime.
- **A host's runner.** A host's manifest may name a directory of files that run a program built for it, as a web page
  and its scripts do: `runner = "runner"` (`HostPackages.runnerField`, `Host.Runner`, which holds its full path).
  `Manifest.check` requires it to be a directory in the package, below its manifest. `PackageArchive.pack` packs its
  files with the sources, at their paths in the package, text with LF line endings and anything else as it is, so a host
  from the index has its runner in its copy in the cache, as a host found by its path has it in its directory.
  `nanyx build` writes the runner's files into the directory it writes the module to, over any there
  (`HostPackages.writeRunner`), for a program but not for a library component, with `program.json`, which names the
  module and gives each setting the host takes as the program's manifest gives it or by default (`HostSettings.all`),
  each written as JSON: a tag as its name. Then it copies the program's package's `static/` directory over them
  (`HostPackages.writeStatic`), files a page uses, such as stylesheets. `nanyx run` doesn't use it.
- **`Async`** marks a function that can wait. It is declared in the standard library's `nanyx/async` as
  `protected ()`, so no `use` outside that module can make one, and it has no members. Both hosts provide it: each
  prelude re-exports it, and each `run` requires it in its own type, `[HostRuntime, Async]`, and passes it to the
  entry, whose parameter type requires it. A context with no members that a host's prelude exports is ambient by its
  name, as one whose members the prelude stands in for is by theirs (`Contexts.isAmbientMemberless`): the program's top
  level has it, and supplies it to the start's call of `run` as the runtime supplies `HostRuntime`; an unannotated def
  that calls something requiring it infers it; and an annotated def that doesn't declare it is `NYX0211`. A memberless
  context has nothing to pass at run time, so `Async` costs nothing in the generated code. `nanyx.http`'s
  `sendRequest`, `Clock`'s `sleep` and `nanyx.fs`'s members, and the functions written on them, require it. A request
  and a sleep stop the task that waits while the program's other tasks run; a file's functions are blocking host
  calls, which hold the instance's thread. Each instance has a thread of its own: the console host has one instance,
  and the HTTP host runs each request's instance on a thread of its own (`WasmServer.serve`), so a handler that waits
  on an outbound request holds only its own (see [Async](./async)).
- **`Http`** is declared in the shipped package `nanyx.http`, which the console host depends on; its prelude
  re-exports `Http` and `HttpError`, with `Request`, `Method` and `Response`. Its one member, `sendRequest`, is written
  on the runtime's own import `nanyx:http`, not on WASI, which has no networking (see
  [Foreign functions](./foreign-functions#whats-built)). A request's and a response's body is an `Array(UInt8)`, so it
  can be text, CBOR or an image; `Request.withText`, `Request.bodyText`, `Response.text` and `Response.bodyText` write
  and read text in UTF-8. `nanyx.http`'s module `wire` writes and reads requests and responses as bytes, as the
  runtime's imports pass them, so the console host, the HTTP host and the browser host share it. A host copies them in
  and out of memory with `nanyx/host.memory`'s `writeBytes` and `bytesAt`.
- **`Tcp`** is declared in the standard library's `nanyx/tcp`, and both hosts' preludes re-export it, so a script's top
  level and a def that infers its contexts have it, as they have `Http`. Its members are named `openConnection`, `writeBytes`,
  `readBytes`, `secureConnection`, `closeConnection`, `borrowConnection` and `returnConnection`, since the prelude makes them ambient names in every module, where a plain `open` or `send`
  would take the place of a name a program imports, and code calls the module's `connect`,
  `write`, `read`, `secure`, `close`, `borrow` and `giveBack`, written on them. Each host writes them on the runtime's own import `nanyx:tcp`
  (`nanyx.wasi/tcp`), not on WASI (see [Foreign functions](./foreign-functions#whats-built)): a connect, a write, a
  read and a secure wait on the runtime as a request does, through `nanyx.wasi/runtime`'s `runtimeWait`. A connection carries
  `Array(UInt8)`, a byte to an element in one block, and an array literal with spreads joins two in one copy, so a client
  keeps its own buffer with no type of bytes beside the array. `tcp.fake` is the library's own `Tcp`, connections
  answered by a function, for a test, whose `secure` encrypts nothing. Neither host's component root provides it yet, so a component build of a program
  that requires it is `NYX0237` ([#3479](https://github.com/nanyx-lang/nanyx/issues/3479)).
  `tcp.borrow` and `tcp.giveBack` are on a `ConnectionPool` (`TcpConnections.fs`), one for each run of a console program
  and one for each build a server serves (`ServedBuild.Pool`), so that a reload, whose code may read what was kept
  differently, starts with none, and a build's idle connections are closed when it is freed. A request's own table of
  connections is where a borrowed one goes, so one that isn't given back, as when its handler crashes, is closed with the
  request, which frees its place. Giving one back moves it to the pool with the driver's bytes, so its number means
  nothing to the request any more. An idle connection has a read of the pool's own waiting on it: the other end closing it
  is seen at once, though replies came before, and what arrived is what the next borrower reads first. One whose
  borrower left an operation running, as a cancelled task leaves its read, is closed, since the read would take the next
  borrower's reply. The limits are `PoolLimits.Standard`.
- **`Random`** is declared in the standard library's `nanyx/random`, and both hosts' preludes re-export it. Each host
  writes its one member, `bits`, on WASI's `random_get`, which fills 8 bytes that `readI64` then reads: both call
  `systemBits` in the host library `nanyx.wasi` (`nanyx.wasi/preview1`), which their packages depend on.
  `random.seeded` is the library's own `Random`, SplitMix64 over a `mut` cell, so a test host, when there is one, can
  give its tests a fixed seed by running each under it.
- **`Clock`** is declared in the standard library's `nanyx/clock`, with `now`, an `Instant`, `ticks`, a `Time(int)`
  since a start the host chooses that never goes backwards, and `sleep`, which takes a `Time(int)` and requires
  `Async`; both hosts' preludes re-export it. Each host writes `now` and `ticks` on WASI's `clock_time_get`, `now` on the realtime clock (0)
  and `ticks` on the monotonic one (1), each giving nanoseconds in 8 bytes of the host's state that `readI64` reads,
  which `nanyx.wasi/preview1`'s `timeOn` makes a `Time(int)` and `now` adds to `Instant.epoch`. `sleep` is `nanyx.wasi/runtime`'s `sleepOnRuntime`, which waits on the runtime's
  `nanyx:async` for what is left of it, in whole milliseconds rounded up (`nanyx/clock`'s `wholeMilliseconds`), until
  the monotonic clock has passed its deadline, so the program's other tasks
  run meanwhile. A sleep is a member, not a function of `nanyx/clock`, so that a test's `use Clock(...)` decides how
  long it takes, as it decides the time.
- **The HTTP host.** `packages/nanyx.http.host` declares itself a host with `host = (root = "http.host", prelude =
  "http.prelude", settings = (port = 3000))`. Its `run` takes the handler, `use`s an `Http` written on `nanyx:http` as
  the console host's is, takes the request from the runtime, calls the handler, and gives the runtime the response; a
  request the runtime wrote wrongly is answered with a 400 without calling the handler. The host imports the
  runtime's own `nanyx:serve`, and `nanyx run` serves any program whose module imports it (`WasmServer.serves`),
  whatever its host: it compiles the module once, listens on `http://localhost:<port>/` with .NET's `HttpListener`
  (`SiteServer.listen`), and answers each request in a store and an instance of its own, on a thread of its own. When it
  stops it lets go of the listener with `SiteServer.close`, which doesn't fail where, on Linux, disposing of a stopped
  listener binds its port again and finds it taken. An instance that traps or
  exits without responding is answered with a 500, the reason goes to standard error, and the server carries on.
  It also `use`s a `KeyValue`, declared in the standard library's `nanyx/keyvalue` and re-exported by its prelude, on
  the runtime's `nanyx:keyvalue` (`nanyx.wasi/keyvalue`): shared by the requests' instances, as their cache and
  the connections they give back are, which
  `nanyx run` keeps in the project's `.nanyx/keyvalue` (`KeyValueImport.Store`, which `WasmServer.serve` is given).
  It `use`s a `MemoryCache` too, declared in `nanyx/memorycache`, on the runtime's `nanyx:memorycache`
  (`nanyx.wasi/memorycache`), backed by the runtime's `MemoryCache` class: a dictionary, with its keys in the order they
  expire, that holds at most 64 MiB and forgets what expires soonest to make room. A served build has one of its own, as
  it has a pool of connections, since another build may read what it kept differently; a console program's run has one
  too. The component roots' `MemoryCache` keeps nothing, so a program that caches builds as a component and asks again.
  `keyvalue.inMemory` is the library's own `KeyValue`, a map in a `mut` cell, for a test.
  `Request.path` takes the path from the whole URL the runtime passes. Its component root, `http.host.wasi`, which
  `nanyx build` builds a `wasi:http/service` component from, is on [Components](./components#the-http-hosts-component-root).
- **The playground host.** `packages/nanyx.playground.host` declares itself a host with `host = (root = "playground.host",
  prelude = "playground.prelude", runner = "runner")`, and depends only on `nanyx.cli`. Its `run` takes `[Async, Clock, Console, Random] () -> a`
  and `use`s a `Console`, a `Random` and a `Clock` written on imports of its own, `nanyx:playground` `write`,
  `writeError` (each given the address and byte length of the text in the module's memory), `randomBits` (64 bits, as
  an `i64`), `now` and `ticks` (milliseconds, as `i64`s), and `readLine` and `takeLine`, which a page implements, not
  on WASI. It provides `Async`, and its prelude exports it. Its `Clock`'s `sleep` waits on the host, as the core
  roots' does (see [Async](./async#tasks-and-scopes)), for what is left of it: a page has nothing to wait on but the
  time, so the host's wait reads `ticks` until the timeout has passed, while every task is waiting. Its `Console`'s `readLine` calls the page's `readLine`, which waits for a line and gives its length in
  bytes, or -1 when the input has ended (`#endOfInput`), then allocates a buffer that long and has `takeLine`
  write the line into it; its `readToEnd` reads lines until the input ends, each followed by a line break
  ([#2151](https://github.com/nanyx-lang/nanyx/issues/2151)). Its prelude re-exports `Console`
  with `print`, `println`, `eprint` and `eprintln`, `Random` and `Clock`, so a console program that needs only those compiles
  under it unchanged, and one that needs a context it doesn't provide is `NYX0205` naming it, by the check above
  ([#2150](https://github.com/nanyx-lang/nanyx/issues/2150)). The runtime's own helpers still import WASI's `fd_write`
  and `proc_exit`, for a deferred error or crash, so whatever runs the module provides those two as well.
- **The test host.** `packages/nanyx.test.host` declares itself a host with `host = (root = "test.host", prelude =
  "test.prelude")`, and depends on `nanyx.cli`, `nanyx.fs` and `nanyx.wasi`. Its `run` takes
  `[Async, Console, Env, FileSystem, Random] int -> a`, a test build's entry point (see
  [Test builds](./test-builds#running-one)), asks the runtime's `nanyx:test` `index` which test to run, and calls the
  entry point with it under `random.seeded` with `nanyx:test`'s `seed`. For a test that isn't `#io` (`nanyx:test`'s
  `io` gives 0), it `use`s a `Console` whose `write` and `writeError` give the text to `nanyx:test`'s, each with its
  address and byte length, and whose `readLine` gives `#endOfInput`, and an `Env` and a `FileSystem` whose members
  crash, which `NYX0312` keeps any test from reaching. For a `#io` test, it calls `nanyx.wasi`'s
  `preview1.system.provide`, which loads the console host's real `Console`, `Env` and `FileSystem`. Its prelude
  re-exports `Console`, with `print`, `println`, `eprint` and `eprintln`, `Random` and `Async`. The contexts it provides
  are `Hosts.testContexts`, `Async`, `Console` and `Random`, and `Hosts.ioTestContexts` for a `#io` test, which the compiler checks a test against
  (`NYX0312`).
- **The playground host's runner.** `packages/nanyx.playground.host/runner` is the JavaScript that runs a module compiled for
  the playground host, and its manifest names it as the host's runner, as above, so it is packed with the package and
  `nanyx build` writes it beside a module built for the host. The compiler built for the browser ships `packages/`
  whole, and the playground page and `wwwroot/run.js` import `playground.js` from the runner's place in it. `playground.js`'s `run(wasm, { seed, onStdout, onStderr, onDbg, onRead })`
  starts `worker.js` in a web worker and gives `{ done, stop, input, closeInput }`: `stop` terminates the worker, and
  `done` resolves to `{ code }`, with `trap` when the program trapped, or `{ code: null, stopped: true }`. The worker
  implements `nanyx:playground` (`write` and `writeError` post the text, decoded from the module's memory; `readLine`
  waits for the page's next line, below, and `takeLine` copies it into the module's memory; `randomBits` is
  SplitMix64 over the page's seed, so a seed gives what `random.seeded` gives with it; `now` is `Date.now()` and
  `ticks` the milliseconds since the run started, from `performance.now()`), `nanyx:debug` `dbg` (posts the file,
  line, column and text, and says it has dealt with it), and WASI's `fd_write` (fd 1 is stdout, any other stderr) and
  `proc_exit`, which throws, so the program unwinds to the call of its start, which gives the exit code. A trap is
  exit code 1. The module is compiled with its start exported (`WasmOptions.ExportStart`) and `dbg` given to the page
  (`WasmOptions.DbgToEmbedder`), so the worker instantiates it, then calls `__nanyx_start` once the memory can be read;
  a program with nothing to run at its top level, only definitions, has no start, and ends at once with 0. The
  playground page uses it as [Playground](./playground) says.
- **Input in the playground.** A program's `readLine` blocks, which a page's main thread can't, so the worker waits
  for the line: the page gives it a `SharedArrayBuffer`, three `Int32`s (answered, the line's length or -1 for the end
  of the input, and whether the line goes on) and then 64 KiB for the line's bytes. To read, the worker posts `read`
  and blocks in `Atomics.wait` until the page answers; a longer line comes in parts. The page answers from the lines
  given to `input(text)`, in order; when it has none it calls `onRead()`, where a page shows its input line, and
  answers when a line arrives, or with the end of the input after `closeInput()`. A page has a `SharedArrayBuffer`
  only when it is cross-origin isolated, served with `Cross-Origin-Opener-Policy: same-origin` and
  `Cross-Origin-Embedder-Policy: require-corp`, as `docs/vercel.json` serves the playground's route and `serve.mjs`
  serves the compiler's page; `canReadInput` says whether it is, and when it isn't, the worker gets no buffer and a
  program's input has ended before it starts.
- **The browser host.** `packages/nanyx.browser.host` declares itself a host with `host = (root = "browser.host",
  prelude = "browser.prelude", settings = (port = 3000), start = #exported, runner = "runner")`, and depends on
  `nanyx.html` and `nanyx.http`. Its `run`, `[HostRuntime, Async]`, takes
  `(init: m, update: [Async, Clock, Http, Random, Later(a)] (m, a) -> m, view: [Clock, Random] m -> Html(a))`, `use`s
  `Random`, `Clock` and `Http` on its imports, and, in a `memory` block, `Later(a)` and `Finished(a)`, a context of its
  own, and loops for ever: it calls `view`, writes the view as JSON and gives it to `nanyx:browser`'s `render`,
  numbering the view's handlers in the order it writes them; then it takes the next message, and calls `update` with
  it and goes round again. A number the view has no handler for draws the same model again. The model is the loop's own
  variable, so nothing is kept in the module between calls into it, and the entry checks against `run` as any entry
  does: an entry that is a record whose functions require a context the host doesn't provide names it, as for a
  function (`Hosts.entryMismatch`). `update`'s `Later(a)` is at the app's own messages, and reaches it from `run`'s
  `use` because a host's parameterised context a function named in the entry requires is carried in its type
  (`ContextInstances.withHostInstancesCarried`).
- **Effects in `update`.** `later(work)` calls `Later`'s `startLater`, whose `use` in `run` starts `work` with
  `Async.start`, wrapped so that once `work` gives its message the task calls `nanyx:browser`'s `taskFinished(n)`, `n`
  being the task's number, and keeps the task with its number in a cell of the `memory` block. To take the next message,
  the loop (`nextMessage`) first asks `Finished`'s `finishedMessage`, which reads the number `finishedTask` gives, -1 for
  none, and awaits that task, which has finished; else `nextEvent`, which gives a handler's number or -1 at once; and
  with neither, waits with `host.async`'s `waitOnHost` and the page's `wait`, then looks again. The loop is the
  program's main task, so while it waits the tasks `later` started run, and when every task waits the scheduler calls
  the host's wait with the shortest timeout they gave. `Http`'s `sendRequest` is `sendThroughPage`, the console host's
  `sendThroughRuntime` on `nanyx:browser`'s `fetchStart`, `fetchPoll`, `fetchForget` and `fetchReceive`, which take and
  give the request and response as `nanyx.http/wire` writes them, so a request waits as it does under the console host.
  `Clock`'s `sleep` is `sleepUntil`, which waits with the page's `wait` and the time left as its timeout, as
  `nanyx.wasi`'s `sleepOnRuntime` does. In the JSON a text node is a string and an element an array of its tag,
  its properties as pairs, its flags that are there, its styles as one declaration list, its key or `null`, its handlers
  as pairs of event and number, and its children. The host escapes only `\` and `"`; the page escapes control
  characters before it parses.
- **The timeline.** In development, which `nanyx:browser`'s `development` says (the page is when `nanyx run` answers its
  reload path), the loop keeps a `Session`: the model, the timeline as `Step`s, newest first, with how many there are and
  how many were dropped past `timelineLimit`, whether the app is paused and the step shown. Before it takes an event it
  asks for a command with `nextCommand`, whose step `commandStep` gives, and answers it with `answerCommand` (see
  `Command`): a message or a model is written with `nanyx/host`'s `shown`, `dbg`'s printer for its type, and a view as
  `render` writes one. Pausing tells the worker with `paused`, so that its `wait` doesn't give back at once for a task
  that has finished, which `finishedMessage`, not asked while paused, holds. Around each `update`, `answersBegin` and
  `answersEnd` mark what `Random`, `Clock` and `Http` tell the page with `answered`; the worker keeps those lines only
  between the two, and `takeKept` gives them back to the step, as it gives any text the worker kept for the host. The
  worker keeps the same answers as JSON too, `["random", bits]`, `["now", ms]`, `["ticks", ms]` and `["http", "GET url",
  kind, answer]`, the answer's bytes in base64, which `rawAnswers` gives the step's `raw`, for a replay. They go through the worker because a context's
  member can't yet call another context's member, nor a context provided in `memory` reach a task started there.
- **Reloading.** Before the page reloads for a new build, it asks the app for `#save` (`saved`), and keeps the answer in
  `sessionStorage` with the module's shape hashes, which `nanyx run`'s builds hold in the custom section `nanyx.shapes`
  (`ShapeHashes.ofEntry`, written by `WasmBinary.withShapes` when `BuildIn` is given `development`): a hash of the
  structure of each type the variables of the host's `run` stand for at the `@entry`, the model's then the message's. The
  answer is one value, as `browser.carry` writes them, by walking each type's description: a record `(name=value,…)`, a
  tag `#name(payload)`, a list `[…]`, a string quoted, a number in decimal, a measured value as its number of
  default storage units; `(model=#value(…),dropped=false,messages=[
  (message=#value(…),raw="…"),…])`, with `#unwritable(…)` and its path for a value that holds a map, a set, a function, a
  sized number or a nominal type. The new page compares the model's hash with its module's and gives the worker
  `(mode=#same,saved=…)`, `#changed` or, when `nanyx run` counted a replay asked for at `SiteServer.replayPath`,
  `#replay`, which the host takes with `carried` before it draws anything (`restored`). It reads the model by its new
  type's description (`carry.read`), which fills a field it doesn't find with the field's `default`, and fails at a path
  on a field the type no longer has, a tag it no longer has, or a value of another kind. A model that reads is kept, with
  the messages that made it in the session's `history`, to be written again at the next reload. One that doesn't is
  replayed (`replayed`): each message is read as the new message type, and given to `update` from the first model with its step's
  `raw` given to the worker first (`replayBegin`), which answers `Random`, `Clock` and `Http` from it in order instead of
  doing them, and a `later` task isn't started (`replaying`); from the first call the next answer isn't for, it goes on
  live, and `replayEnd` says where, after which no more messages are given. Messages that don't read start the app from
  its `@model`. What the reload did goes to the page with `reloaded`, which posts it to `SiteServer.reloadedPath` for `nanyx
  run` to print. The type's `Typed` instances give the host the `Type`s, each through a function that takes a value of it
  (`typeOfValue`, `typeTaken`), since `typeOf` alone would make the two one type. `ReloadBrowserAppTests.fs` saves from
  one build and starts another from what it saved.
- **Debugging a step.** The timeline's command `#carry(n)` (11) answers step *n* as the debugger takes it (`carried`):
  the model of step *n−1* and the message of step *n*, each written by `carry.write`, and the step's `raw`,
  `(model=#value(…),message=#value(…),raw="…")`. `nanyx run --debug --step <file>` (`CliCommands.DebugStep`) builds the
  app with debug probes and its start exported, and the debugger's target runs it with `BrowserStep.runListening`
  (`Nanyx.Compiler.Runtime/BrowserStep.fs`) in place of the program's start: `WasmRunner.runListeningWith` instantiates
  it with the runtime's imports and `nanyx:browser` defined by the runtime rather than a page. `carried` gives the host
  `(mode=#debug,step=…)`, which `run` takes before the loop (`debugged`): it reads the model and the message by their
  types, gives the worker's side the step's `raw` (`replayBegin`), calls `update` once and returns, ending the program.
  The runtime answers `Random`, `Clock` and `Http` from `raw` in order, and raises `ReplayDiverged` at the first call that
  isn't the next, so a step always runs the same, and the debugger steps back in it by running it again, as in a replay
  (`DebugTarget.Step`). Nothing waits: there is no event, task or command, and a wait gives back at once.
- **The browser host's runner.** `runner/index.html` imports `nanyx-page.js`, whose `start(container)` reads
  `program.json` (which `HostPackages.writeRunner` writes beside any host's runner, naming the module and giving the
  host's settings), titles the page with the `title` setting or the module's name, links each of the `stylesheets`
  setting's paths (`dress`), compiles the
  module and starts `nanyx-worker.js` with it and a `SharedArrayBuffer`: four `Int32`s (a counter the page adds one to,
  and wakes the worker on, whenever an event comes or a request is answered; whether the page has answered the worker's
  question; the answer's two numbers) and 64 KiB for an answer's text. The worker blocks while the program waits, so its
  own event loop never runs: the page does the I/O. The worker asks the page a question, the next event, a request's
  answer or a part of it, by posting it and waiting on the second number until the page has answered, which it does at
  once. It implements `nanyx:browser`: `render` posts the view; `wait(timeout)` gives back at once when a task has
  finished or the counter has moved since the program last looked, and otherwise waits on the counter with
  `Atomics.wait` for the timeout; `nextEvent` asks the page for the next event its view still has a handler for;
  `taskFinished` and `finishedTask` keep the finished tasks' numbers in the worker; `fetchStart` posts the request,
  which the page sends with `fetch` (a relative URL read against the page's) and keeps the answer of, written as
  `nanyx.http/wire` writes a response or as the console host's runtime writes why there is none; `fetchPoll` asks for
  it, and `fetchReceive` copies it in parts of 64 KiB; `fetchForget` aborts it; `randomBits` is
  `crypto.getRandomValues`; `now` and `ticks` as the playground's, and `clockTicks` the same time for `Clock.ticks`, kept apart from the `ticks` `sleep` waits by so that a replay answers only the clock's. And WASI's `fd_write`, to the browser's console, and
  `proc_exit`. The page patches the container's DOM to each view: an element with a key keeps its node among its
  siblings wherever it moves, one without reuses the next unkeyed node of the same tag, and an input's `value` is set only
  when it differs, which keeps the cursor. Each element listens once per event type and reads its current handler
  number when the event fires; an event waits until the program asks for one, which it does after drawing the view
  before it, and is resolved against that view, with a later input of the same element replacing one that waits. Keys
  are heard on the document instead (`listenForKeys`): a `keydown` or `keyup` goes to the element with a handler for it
  nearest the focused element, out to the container, or, with the focus outside the app, to the view's outermost
  element; its text is the event's `key`, which the host reads with `Key.fromName`, and a key pressed again while the
  same key of the same element waits, as a held key repeats, is dropped. For a key handled so that scrolls the page
  (space, the arrows, Page Up and Down, Home, End) the page prevents the default, unless the focus is on a field, a
  button, a link or editable text, or Ctrl, Alt or Meta is held: the handler runs in the worker, too late to say
  whether it wanted the key, so the page decides by the key and the focus alone. A pointer handler is heard on its
  element (`listenForPointer`): `pointerdown` as it comes, and `pointerup` on a `pointerup`, `pointercancel` or
  `pointerleave` of a pointer the element saw pressed, which it keeps by `pointerId`; a press releases the capture a
  touch has of the element it started on, so that a finger dragged off it is heard to leave. The first pointer listener
  on an element prevents its `touchstart`'s default, so a touch there doesn't scroll or zoom, and its `contextmenu`. A lazy part (`nanyx.html`'s `lazy`) is
  `["lazy",key,scope,part]` the first time its key is drawn and `["same",key]` after it, while each view has it: the
  host's loop keeps a `Lazies`, the parts the page drew last by key, each with its scope, its handlers and the keys of
  the lazy parts inside it, and `emitHtml` threads a `Drawing` through the view, giving a part of a key the last view
  had `["same",key]` without calling its `render`, and keeping it and the parts inside it. A part's handlers are numbered
  from 0 within its scope, a number the host gives a key when it is first drawn, 0 being the view outside every part;
  the page keeps each element's scope, gives it with an event (`eventScope`, a third number of the answer), and the host
  resolves the number against that scope's handlers (`handlersIn`), so a handler in a part kept goes on working. The page
  keeps each part's node by key (`lazyParts`), reuses it for `["same",key]` wherever it is in the view, as a keyed
  element, and forgets those no longer in the page after each view. A key twice in one view draws its second part in
  place, with a note. The timeline's view of a step (`viewText`) is drawn flat, every part in place, and the host's own
  cache is left as the page has it, since what the host draws, the page draws. In development each part keeps its flat
  text, and every thirtieth view compares the parts it keeps with what their `render` makes now, noting a key once when
  they differ. `LazyBrowserViewTests.fs` covers it, with a scene of 100 and 1,000 walls whose views after the first are
  the same length.
  `RunBrowserHostTests.fs` builds apps under the host and runs the loop in Wasmtime against a page of its own, whose
  clock moves only when the program waits, to the next event, request's answer or timeout, so requests and sleeps can
  finish in any order the test gives.
- **Serving a page.** A host whose runner has an `index.html` runs its programs in a web page (`Host.RunsInPage`), so
  `nanyx run` of a package under it doesn't run the program: `CliCommands.ServePage` builds it as `nanyx build --core`
  does, into `out/`, and serves that with `SiteServer.serve` (`Nanyx.Compiler.Runtime/SiteServer.fs`) on the host's
  `port` setting. Every answer has `Cross-Origin-Opener-Policy: same-origin`, `Cross-Origin-Embedder-Policy:
  require-corp` and `Cache-Control: no-store`; a path names a file of `out/` (a directory its `index.html`), never one
  outside it, and a file is read when it is asked for. A `SourceWatcher` (`Nanyx.Compiler.Cli/SourceWatcher.cs`) on the
  package's directory and its local dependencies' sees a change to a `.nyx` file or a manifest outside `out/` and
  `.nanyx/`, and, once the writes have stopped for 40 ms, builds again. The watcher, the build and the language server read a package's sources and manifest letting another process write them meanwhile (`SharedFiles`), so an editor's save never finds a file `nanyx run` holds; each build that succeeds adds one to the number `SiteServer.reloadPath`, `/__nanyx/reload`, answers. The
  runner's page asks for that number when it starts, and, when it gets one, asks twice a second and reloads when it
  changes; served by anything else, it gets no number and never asks again. The page's `SourceWatcher` also sees a change
  to a file of the package's `static/` directory, which `ServePage` copies into `out/` with `HostPackages.writeStatic`,
  building nothing: a stylesheet leaves the number as it is, and the page, which reads each stylesheet it links on each
  of its asks, loads one whose text changed again in its place, so the app keeps its model; any other file adds one to
  the number, and the page reloads, carrying the app's model (see **Reloading** above). `SiteServer.replayPath`,
  `/__nanyx/replay`, answers how many times the page has been asked to replay from the start, which a `POST` asks once
  more, and the page reloads replaying when it changes; the page posts what each reload did to
  `SiteServer.reloadedPath`, which `nanyx run` prints as `[reload] Kept the model`. Options that change how a program runs
  (`--debug`, `--check-memory`, `--profile`, `--record` and the like) are refused for such a package.
  The server also relays the editor's commands for the app's timeline to its page (`SiteServer`'s `TimelineRelay`, one
  for each directory served), since the editor can't reach the page but both reach the server: the editor posts a
  command, a line such as `model 3`, to `SiteServer.timelinePath`, `/__nanyx/timeline`, and waits up to 5 seconds for the
  answer, or is answered 504; the page, in development, asks `/__nanyx/timeline/next` for a command, which the server
  waits up to 20 seconds to give, as its number and the command on two lines, or 204, runs it through `nanyxTimeline`
  (`relayTimeline` in `nanyx-page.js`), and posts the number and its answer to `/__nanyx/timeline/answer`. A command whose
  editor stopped waiting is dropped, not given to a page that asks later. The HTTP host's server answers these paths for
  its client too (`SiteServer.isOwnPath`).
  `nanyx run --watch` and `nanyx test --watch` (`RunWatching.cs`) watch with the same `SourceWatcher`, and run any program
  again in the same process on each change. The shell's `Stop` stops a run still going: `WasmRunner.runBinaryUntil`, and
  `WasmTester.run` for tests, interrupt the store at the next epoch once it is cancelled, and the run ends as `Stopped`.
  An HTTP server whose host's `client` setting names a browser app serves it too (`Nanyx.Compiler.Cli/Commands/ServeClient.cs`):
  the app is built into the server's `out/client`, and `WasmServer.serve`, given it as a `ClientSite`, answers
  `SiteServer.reloadPath` and the timeline's relay without the program and, where the program answers a 404, the client's file with
  `SiteServer.tryAnswer`. A `SourceWatcher` on the client's directories that the server doesn't depend on builds it again
  while the server serves; the build's number counts that client's builds in the process, by where it is built, so it
  goes on rising across the restarts of `nanyx run --watch`, and a page reloads after one too. A build is counted once
  what it says is written, and another client's build, or `nanyx build`'s, is not counted.
  Under `nanyx run --watch`, a served program isn't restarted but reloaded (`ReloadServer.cs`). `WasmServer.serve` gives
  the watch, through the shell's `ServedReloads`, the `ServedProgram` it serves, and a later run builds the program as
  ever but, finding a server serving, swaps its build in with `ServedProgram.Swap`, which compiles it on the server's
  engine and hands new requests to it. Each request `Acquire`s the build it starts on and `Release`s it once answered, and
  a build swapped out is disposed when its count reaches nought. Then the pinned request traces of the project are
  replayed through the new build, built with its start exported, with `WasmServer.replay`, and each `ReplayDiverged` is
  said. Request traces are saved one at a time, under a lock the listing of the pinned ones takes too, since requests
  answered at once would otherwise take one file name, and a prune would delete a file being listed.
- **The browser's default host.** `Script.compileUnder` compiles a script that runs under a shipped host of the
  caller's choosing unless its `::host` names another (`Script.readFromUnder`, and `Package.scriptModules`, which take
  the default host); `nanyx run` and the language server pass the console host. `BrowserCompiler.Compile`
  (`compiler/Nanyx.Browser`) passes the playground host (`Hosts.playgroundPackage`), compiling the page's program as
  the script `/playground/main.nyx` in the runtime's in-memory file system, with a store that finds only the packages
  the compiler ships. The build writes `package-files.txt`, the shipped packages' files the page hands the compiler
  (`wwwroot/compiler.js`). `wwwroot/run.html` compiles and runs a program, and `playground-test.mjs` drives it in
  headless Chromium with Playwright: the tour's hello world, `Random` from a seed, `Clock`, a crash, `dbg`, a program
  that needs `FileSystem`, two lines typed into the page's input line and then Ctrl+D, `readToEnd` and a line longer
  than the buffer, and Stop; the Compiler workflow's `Browser test` job runs it.
- **Where `dbg` prints.** `dbg` needs no context, and a host package does nothing for it: the runtime that runs the
  host's program decides. A module `nanyx run` runs gives each `dbg` to `nanyx:debug` `dbg` first, with its file, line,
  column and text, and the handler says whether it has dealt with it (`Probing.defineDbg`). The console runner
  (`WasmRunner`) leaves it to the program, which writes `[file:line] text` to its stderr through WASI `fd_write`, in
  order with what else it writes there; the HTTP server (`WasmServer`) writes it to its log, `dbg (GET /path): ...`,
  and never into the response. A module written by `nanyx build` or `nanyx wasm` has no such import and writes it to
  stderr itself, so another runtime can run it ([Debug probes](./debug-probes#dbg),
  [#2058](https://github.com/nanyx-lang/nanyx/issues/2058)).
- **Host settings.** A host declares the settings it takes, with their defaults, in its own manifest's `host`; a
  program's manifest sets them in its `host`'s `settings`, and one the host doesn't take, or of another kind than its
  default, is an error at the setting (`HostSettings`, checked when `Package` reads the host). A script's `::host` has
  no settings, so it gets the defaults.

# Why it's built this way

A command-line tool, an HTTP service, a browser app and a test run are the same program model under different hosts.
A host answers three questions for a program:

1. What shape must the entry function have?
2. Which contexts are available to it?
3. Who owns the process: the main loop, concurrency, signals, shutdown and the exit code?

Different kinds of program need different answers. An HTTP service wants its entry to be a `Request -> Response`
handler and shouldn't have to write its own accept loop. A sandboxed plugin should get *fewer* capabilities than a
CLI tool. A test run wants fake or recording implementations of the same contexts the real program uses. Hosts make
these answers explicit and swappable, and let the compiler check them.

- **A host is a function that takes the entry and runs it**, under `use`s of the contexts it provides. Checking an
  entry against a host is checking it against `run`'s parameter type, and a library that requires a context the host
  doesn't provide fails the same check. Nothing about hosts needs a check of its own.
- **One entry shape per host.** The console host's is `() -> ()`. A program's arguments, environment and exit code
  come from the `Env` context, not from a second shape. A handler may require fewer contexts than its host provides:
  a function type with fewer contexts fits where one with more is expected.
- **Capability security comes with it.** Libraries never assume a host. They declare what they need, such as
  `[FileSystem]`, and a host that doesn't provide `FileSystem` guarantees that the program, and every library it uses,
  can't touch the file system.
- **Hosts are ordinary packages** that the compiler ships but doesn't treat specially, so anyone can write one.
- **The HTTP handler is synchronous, and the host provides concurrency.** A server can block, so the host runs many
  calls of the handler at once, one instance per request, as `wasmtime serve`, Spin and Fastly run components of the
  `wasi:http` world. An outbound call waits in its request's instance only. A trap ends only that request.

## Hosts are not frameworks

A host owns the *process lifecycle*. A framework is something that needs effects or produces an entry:

- The **HTTP host** listens on a socket, runs the request lifecycle, manages concurrency and shuts down. It expects a
  `Request -> Response`.
- A **web framework** provides routing, middleware and templating. It is a library that *produces* a
  `Request -> Response`.

The test is: **if it needs to own the main loop, it's a host; if it only needs effects, it's a library that requires
contexts.** That way any framework runs on any HTTP host, and swapping hosts (local server, serverless, WASI) doesn't
mean rewriting the application. Python's WSGI/ASGI and Ruby's Rack show how this split works out, and what happens
without it.

## Interface packages

A library that only makes sense with a certain kind of host, such as middleware for the HTTP host, depends on what a
host provides, its contexts and types, never on the host itself. So each host is two packages:

- **An interface package** that declares the types and contexts: `nanyx.http` declares `Request`, `Response`
  and `Http`; `nanyx.cli` declares `Console` and `Env`. It has no code beyond those declarations and the
  functions on them.
- **The host** that implements it, its `run` built on [foreign functions](./foreign-functions). It depends on its
  interface package.

Middleware is a function from handler to handler, `(Request -> Response) -> (Request -> Response)`: it needs the
types, not the host that serves them. A library depends only on the interface package, and the capability check does
the rest. The same interface can have more than one host, so a third-party HTTP host is another implementation of the
same interface, with every library already written for it. This is the split WASI makes between an interface (WIT)
and its implementation, and that WSGI makes between a server and a framework.

## Prior art

- **Roc**: platforms and applications. This is the closest existing design. The platform owns `main` and all effects;
  the application is pure. Roc's platforms are written in a systems language, and making effects available to
  libraries in a platform-agnostic way was a long-running problem. Nanyx's contexts address that directly.
- **Elm**: `Browser.sandbox`, `Browser.element` and `Browser.application` are hosts that each require a different
  entry shape.
- **WASI**: worlds describe the imports and exports an embedder provides, which corresponds to a host's contexts and
  entry shape.
- **WSGI / ASGI / Rack / OWIN**: the split between server and framework.
- **.NET Generic Host**: host configuration, lifetime and composition of hosted services.
