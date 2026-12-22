---
title: "Changelog"
description: "What changed in each release of the Nanyx compiler"
order: 99
---

Each release of the compiler, newest first: what it is about, and the changes you will notice. The binaries for every
release are on the [GitHub releases page](https://github.com/nanyx-lang/nanyx/releases?q=compiler); see
[Installation](../getting-started/installation) for how to get them. The VS Code extension is released on its own.

# 0.90.0

*22 December 2026*

The standard library can now write a network protocol's bytes: hexadecimal and base64, integers in either byte order,
SHA-256 and HMAC, and a reader that puts messages back together from what a connection sends. A server can also
keep a value in memory from one request to the next, such as a token another server gave. Programs that do a lot of
arithmetic run faster, too.

**Language**

- **This changes what some programs do**: a local function whose type writes a context without parameters, as
  `def body: [Db] () -> int`, is given that context where it is called, as a top-level function or a lambda is. It used
  to keep the one around its `def`, so it could use the wrong instance, and with none around it the build stopped
  ([Requiring a context](../language-guide/contexts#requiring-a-context)).

**Standard library**

- `nanyx/memorycache` is new. `memorycache.set(key, value, 55min)` keeps a string in the host's memory for a time, and
  `memorycache.get(key)` gives it back, or `#notFound` once it has expired or been forgotten to make room. Under the
  HTTP host every request shares one cache, until the server stops or reloads. The console and HTTP hosts provide its
  context, `MemoryCache`, and `memorycache.fresh` gives a test a cache of its own
  ([Caching between requests](../standard-tools/hosts#caching-between-requests), [`memorycache`](../stdlib/memorycache)).
- `nanyx/encoding` is new. It writes and reads bytes as hexadecimal, base64 and URL-safe base64 (`encoding.toHex`,
  `encoding.fromBase64`), and integers of 1 to 8 bytes in either byte order (`encoding.toBigEndian`,
  `encoding.littleEndianAt`) ([`encoding`](../stdlib/encoding)).
- `nanyx/crypto` is new, with SHA-256, HMAC-SHA-256, PBKDF2 and a comparison that takes the same time wherever two byte
  arrays differ, for checking a signature ([`crypto`](../stdlib/crypto)). `random.bytes(count)` makes random bytes
  ([`random.bytes`](../stdlib/random#bytes)).
- `tcp.reader(connection)` and `tcp.readNext(reader, parse)` read a protocol's messages one at a time, however the
  connection cuts them up, so a client no longer keeps a buffer of its own ([`tcp.readNext`](../stdlib/tcp#readnext)).
- `UInt32` and `UInt64` have `bitAnd`, `bitOr`, `bitXor`, `bitNot`, `shiftLeft`, `shiftRight`, `rotateLeft` and
  `rotateRight`, and every sized number has a `default`
  ([Sized numbers](../language-guide/sized-numbers#overflow)).
- `array.concat(arrays)` joins an array of arrays, and `array.replicate(x, count = n)` and
  `MArray.replicate(x, count = n)` make an array of `n` copies of `x` ([`array`](../stdlib/array),
  [`MArray`](../stdlib/marray)).
- **This breaks code** that calls `array.create` or `MArray.create`: they are now `array.defaults` and
  `MArray.defaults`, since they fill the array with its element type's `default`
  ([`MArray.defaults`](../stdlib/marray#marraydefaults)).
- **This breaks code** that makes a slice from anything but an array: `Slice.fromList`, `Slice.fromArray`,
  `MSlice.fromList` and `MSlice.fromArray` are gone, and with them the literals `Slice[1, 2, 3]` and `MSlice[1, 2, 3]`
  (`NYX0257`). A slice is a view of an array there already is: make the array and take `xs \slice(0..)`
  ([`Slice`](../stdlib/slice), [`MSlice`](../stdlib/mslice)).

**Performance**

- Arithmetic on `int` checks for overflow where it is written rather than in a call, and a function's tail call of
  itself is compiled as a loop. A program of recursive calls and multiplications takes 160 ms where it took 226.
  The code of a program is slightly larger for it
  ([Value representation](../deep-dives/memory-management#value-representation),
  [Tail calls](../deep-dives/tail-calls)).
- A release build (`--release`) leaves out the overflow checks of `int` arithmetic that it can prove always fits, such as
  `i + 1` where `i` is below an array's length. PBKDF2 and a loop over small arrays take 11% to 16% less time than in a debug
  build. A program that would overflow still stops in the same place
  ([Overflow checks](../meta/compiler-optimisations#overflow-checks)).
- An `MArray` of numbers or `bool`s that nothing can refer to once its `memory` block ends takes one block of memory
  rather than three, and isn't counted. Together with the faster arithmetic, making, filling and summing a small one five
  million times takes about 90 ms where it took about 280 ([Regions](../deep-dives/memory-management#regions)).
- An array literal of constant numbers, `char`s or `bool`s is laid out in the program when it is compiled, so a table of
  constants costs nothing to make or to read again
  ([Value representation](../deep-dives/memory-management#value-representation)).

**Fixes**

- A lambda that names the context it is given and doesn't otherwise use it, as `{ context a: Db -> ... }`, compiles
  rather than stopping with `NYX0301`
  ([Naming the instance a lambda is given](../language-guide/contexts#naming-the-instance-a-lambda-is-given)).

# 0.89.0

*22 December 2026*

A program can now encrypt a TCP connection with TLS, and keep a connection open from one request to the next, so a
database client such as nanyx.postgres can reach a server that isn't on the same machine or a private network, and a
request no longer has to connect and sign in each time. Watching a large package's tests got faster, too.

**Language**

- `byte` is another name for `UInt8`, as `int` is for `Int64`: in a type (`array(byte)`), before a dot (`byte.toInt`) and
  in `def byte.double`. A value named `byte` or `seq` still reads its own fields
  ([Sized numbers](../language-guide/sized-numbers)).

**Standard library**

- `tcp.secure(connection, serverName, trust)` puts TLS over an open connection, and checks the server's certificate
  against the authorities the system trusts (`#system`), against the ones a program gives (`#authority(pem)`), or not at
  all (`#unchecked`). The console and HTTP hosts provide it under `nanyx run`
  ([Connecting over TCP](../standard-tools/hosts#connecting-over-tcp), [`tcp`](../stdlib/tcp)).
- `tcp.borrow(key, host, port)` and `tcp.giveBack(connection, kept)` keep a connection open after the request that
  opened it, and lend it to one request at a time, with what the client needs to go on using it. A request that makes
  one query to PostgreSQL through them takes a few milliseconds rather than 90. A connection a crashed request held is
  closed, and one the server closed is dropped ([Connecting over TCP](../standard-tools/hosts#connecting-over-tcp),
  [`tcp`](../stdlib/tcp)).
- **This breaks code** that writes its own `use Tcp(...)`: `Tcp` has new members, `secureConnection`,
  `borrowConnection` and `returnConnection`, and its `writeBytes`, like `tcp.write`, gives `ok` where it gave `#ok`.
  `tcp.fake` has them all, so a fake built on it needs no change. nanyx.redis 0.4.0 builds with the new `Tcp`
  ([`tcp`](../stdlib/tcp)).

**Tools**

- `--timings` also says how long each step of a phase took, such as the code generator's passes
  ([Timings](../standard-tools/command-line#timings)).
- Hover, type hints and messages show a product of dimensions with `×`, as `Mass(float) × Time(float)`. Source still
  writes `*` ([Derived dimensions](../language-guide/units-of-measure#derived-dimensions)).
- The formatter drops brackets the parser doesn't need: around a `match` on a tuple, around a tuple pattern that is a
  whole arm, and around an `if`, `match`, `for` or `:=` that is an arm's result when more arms follow
  ([Formatter](../standard-tools/formatter)).
- Hovering a shorthand type, such as `byte`, `list` or `seq`, says what it stands for, as `type byte = UInt8`, also
  before a dot, and hovering `ok` shows `#some()`.

**Performance**

- A warm `nanyx test --watch` on a large package spends much less time checking and generating WebAssembly: an
  inlined definition's types are looked up one definition at a time and only when the backend asks, the code
  generator's passes reuse the functions an edit didn't touch, and unused helpers are pruned without splitting the
  program's text.
- The compile server gives back memory it isn't using after a large command, instead of exiting and starting cold on
  the next one. Repeated test runs of a 10,000-line package take about 4 s each, where every third one took twice that.

**Fixes**

- Comparing a measured value of a generic storage with a literal inside a `proc` block no longer fails to type check.

# 0.88.0

*20 December 2026*

Checking a package got faster: its files are checked several at once, each is parsed once, and a manifest that was
clean is not checked again. `--timings` now says where a command's time went, phase by phase.

**Language**

- **This breaks code** that exports a definition whose type names a type or context its module declares without
  `export`: it is an error, `NYX0122`, whose fix exports the type
  ([Exports](../tour/modules#exports),
  [`NYX0122`](../standard-tools/errors#nyx0122-export-that-names-an-unexported-type)).

**Tools**

- `--timings` ends with how long the command spent in each phase: starting the compiler, loading the standard
  library, parsing, checking, linting, generating WebAssembly and running. `nanyx hello` takes `--timings` too
  ([Timings](../standard-tools/command-line#timings)).

**Performance**

- A package's files are checked several at once, each as soon as the files it imports are checked. `NANYX_CHECK_THREADS`
  sets how many ([Files checked several at once](../deep-dives/command-line#files-checked-several-at-once)).
- A manifest that checked clean is not checked again by the next command, and each source file is parsed once in a
  build, not once to find its imports and again to check it
  ([What a build reads before it checks](../deep-dives/command-line#what-a-build-reads-before-it-checks)).
- Importing a module no longer looks through the prelude's types for each import.
- A small program starts about a fifth sooner: `nanyx hello` and a check or run of a one-line script read only the
  standard-library modules they could need, 25 of 40, not all of them
  ([The standard library's implementation](../deep-dives/standard-library-implementation)).
- `Slice.filter`, `Slice.filterMap` and `Slice.select` build their arrays directly, rather than collecting a list and
  copying it ([Slice](../stdlib/slice)).

# 0.87.0

*19 December 2026*

Success with nothing to give is now one thing, `ok`, which the result helpers and `try` take as they take any
`#some`. Tags got cheaper too: a tag without a payload, one with a constant payload and one with a small payload are
never put on the heap.

**Language**

- `ok` is a reserved word for `#some()`, success with nothing to give, in a value, a type and a pattern. The formatter
  writes `#some()` as `ok` ([Payloads](../tour/tags#payloads)).
- **This breaks code** that names something `ok`: rename it.
- A tag without a payload is the same tag with the unit payload, so `#some` is `#some()` and fits wherever a `#some(a)`
  is expected. A function that gives `#some | #failed(string)` works with `try`, `??` and the other result helpers
  ([Payloads](../tour/tags#payloads)).

**Standard library**

- **This breaks code** that matches `#ok`: `set` and `swap` on `MArray`, `MList`, `MVector` and `MSlice`, nanyx.fs's
  `file.write`, `file.append`, `file.delete` and `dir.create`, and the `FileSystem` context give `ok` in place of
  `#ok`, so `try` goes on past them ([Error handling](../tour/error-handling#the-try-keyword)).

**Performance**

- A tag whose payload is unit is held as its code, a tag whose payload is a constant, such as `#error("not found")`,
  is laid out once in the program's data, and a tag whose payload is a `bool` or a small integer is packed into its
  value. None of them is allocated
  ([Memory management](../deep-dives/memory-management#summary)).
- `array.build`, `array.fromSeq` and `array.select` build an array in an `MVector` and hand it over, rather than
  collecting a list and copying it ([array](../stdlib/array)).

**Fixes**

- A replay that stops at a call its trace doesn't have names the call's arguments as the program wrote them, such as
  a file's name, rather than raw numbers ([`NYX0321`](../standard-tools/errors#nyx0321-replay-that-diverged)).

# 0.86.0

*18 December 2026*

HTTP bodies are bytes, so a program can send and receive CBOR, images or any other data, not only text. An `import`
can be written inside a function, a module import names only a module, a script can install a single file from GitHub
as a package, and `nanyx build --native` writes a program as one executable.

**Language**

- An `import` written in a function's body, or any block, brings its names into scope from there to the end of the
  block. Using one of them elsewhere is the new error
  [`NYX0121`](../standard-tools/errors#nyx0121-name-imported-only-in-a-block)
  ([Importing in a block](../tour/modules#importing-in-a-block)).
- **This breaks code** that imports a file by a module name: `import helpers` names only a module, from the standard
  library or a package, and never falls back to `helpers.nyx`. Import a file by its path, `import "./helpers" as
  helpers` ([`NYX0003`](../standard-tools/errors#nyx0003-import-not-found)).
- A `yield`, `try` or `return` that is a match arm's whole body is written without brackets in every arm, as it was
  already in the last.

**Standard library**

- **This breaks code** that reads or writes an HTTP body as a string: a [`Request`](../stdlib/request)'s and a
  [`Response`](../stdlib/response)'s `body` is an `Array(UInt8)`. `Request.withText` and `Response.text` write text,
  `Request.bodyText` and `Response.bodyText` read it back, or `#invalidUtf8` when it isn't UTF-8, and `client.post`
  still posts text.
- [`MVector`](../stdlib/mvector), in `nanyx/collections.mutable`, is a mutable array that grows at the end, as .NET's
  `List<T>` or Rust's `Vec<T>` does.
- Arrays join with `++`.
- A library that asks for a shipped package, such as `nanyx.http`, at an older compiler's version builds with the
  compiler's own copy, rather than failing with `NYX0028` at each release
  ([Package dependencies](../tour/packages#package-dependencies)).

**Tools**

- `nanyx build --native` writes a command-line program as one executable that runs without `nanyx`, .NET or
  Wasmtime, as sandboxed as under `nanyx run`. Each release ships the runner it needs beside `nanyx`
  ([`nanyx build`](../standard-tools/command-line#nanyx-build)).
- `nanyx test --watch` runs only the tests a change reaches after its first run; `--all` runs every test
  ([Watching tests](../standard-tools/command-line#watching-tests)).
- A script's `::install` line can name a file on GitHub that declares a module: it is a package of one file, named by
  the line. `nanyx pull` fetches what a script's GitHub `::install` lines name, and `run`, `build`, `check` and `test`
  fetch it before they build ([Dependencies on GitHub](../tour/packages#dependencies-on-github)).
- The editor completes a package's name on a `::install` or `::host` line, then its version.
- The editor's live `dbg` values start with `⦚`, which the `nanyx.live.dbgMarker` setting changes
  ([dbg values](../standard-tools/vs-code-extension#dbg-values)).
- Hover on a definition of a `module name =` block names it as it is declared.
- An entry point that writes no type and calls something needing a context its host doesn't provide is told so at the
  call. A scoped context's escape (`NYX0233`) is reported where the value leaves the call. Calling an imported
  module's private definition says it isn't exported. A square-bracket literal of a type not in scope, as `MArray[0]`,
  says the type is unknown and offers its import, as an unknown type anywhere now does at its name.

**Performance**

- After an edit, the compile server and `--watch` redo less: functions the edit didn't touch keep what inlining,
  reference counting and assembly made of them, an edit of a package's units no longer empties the lowering cache, and
  merging an import copies fewer tables.
- `MArray.toArray` and `MVector.toArray` hand over their array rather than copy it when it is the collection's last
  use.

**Fixes**

- `nanyx run` on Windows no longer reports that the compile server stopped after a build it did.

# 0.85.0

*17 December 2026*

`nanyx run`, `test`, `check` and `build` use what the last run of the same command kept when nothing it was built from
has changed, so a repeated command takes a fraction of a second, and `nanyx run` builds in the compile server. `yield`
now belongs inside a builder's block, such as `seq { ... }`, as in F#.

**Language**

- **This breaks code** that writes `yield` in a lambda outside a builder's block, as `{ n -> yield n }`: a lambda
  with `yield` in it is no longer a sequence on its own, and that `yield` is the error
  [`NYX0207`](../standard-tools/errors#nyx0207-workflow-keyword-outside-a-workflow). Write the body as
  `{ n -> seq { yield n } }`, whose whole block runs only when the sequence is pulled
  ([Yield and sequences](../language-guide/workflows#yield-and-sequences)).

**Tools**

- `nanyx run`, `test`, `check` and `build` keep what they made, and the next run of the same command, when every file
  it read reads the same, uses it and compiles nothing: an unchanged `nanyx test` takes about 0.4 s rather than 4 s,
  and an unchanged `nanyx run` of a script about 0.1 s. Every test still runs. `--fresh` builds whatever is kept
  ([Commands that build nothing](../standard-tools/command-line#commands-that-build-nothing)).
- `nanyx run` on a terminal builds in the compile server and runs the program it sends back, so a run after an edit
  no longer pays for the compiler starting ([The compile server](../standard-tools/command-line#the-compile-server)).
- `NANYX_SERVER=1` sends a command to the compile server when its output isn't a terminal, as the VS Code extension's
  Testing view now does, and a client that goes away mid-run no longer stops the server.
- Hover on a private type writes its shape as `...`, in its own module too: `type UserId = private ...`.

**Performance**

- The official linter, compiled for Wasmtime, is kept in the package cache, which saves about 0.4 s of a cold `check`
  or `test`.
- After an edit, a file the edit didn't reach keeps its compile, the functions of a re-checked module come from the
  lowering cache when their code didn't move, manifests are parsed again only when their text changed, and the type
  checker copies fewer types.

# 0.84.0

*17 December 2026*

A release about speed. A build, check or test with nothing changed gives back what the last one made, a one-off
command starts and compiles sooner, and `nanyx test --watch` shows results sooner after a save.

**Tools**

- **This changes** `nanyx test --watch`: a linter's rule set as `#error` no longer stops the tests from running. The
  linters run beside the tests, what they report is written after the results, and an error among it makes the run's
  exit code 1. A one-off `nanyx test`, and `--watch --format json`, lint first as before
  ([`nanyx test`](../standard-tools/command-line#nanyx-test)).
- `--watch`, for `nanyx run` and `nanyx test`, and the browser host's rebuild start once the writes have stopped for
  40 ms rather than 200 ms ([`nanyx run`](../standard-tools/command-line#nanyx-run)).

**Performance**

- In the compile server and under `--watch`, a `build`, `check` or `test` with nothing changed gives back the last
  one's compile, WebAssembly and binary: a `build` of a browser example that took 1.3 s takes 0.1 s, and a `test` 0.12 s
  rather than 0.25 s ([The compile server](../standard-tools/command-line#the-compile-server)).
- A one-off command runs with .NET's tiered compilation off, which makes a cold `check` or `build` about 15% faster;
  the compile server, `--watch` and `nanyx lsp` keep it on
  ([The compile server](../deep-dives/command-line#the-compile-server)).
- The checked standard library holds every shipped host's packages, so the first build of a browser program no longer
  checks the host's modules from source.
- A build lints only the files it checked again, emits each function once rather than twice, and spends less time in
  the backend's whole-program passes and in checking a module's imports.

# 0.83.0

*15 December 2026*

`nanyx check`, `build` and `test` run in a compile server that stays up between commands, and keep what they made of
each function from one build to the next, so a run after an edit is several times faster than a cold one. The prelude
gains `Text`, a string read as graphemes, and a context's member can take the rest of the block it is called in.

**Language**

- **This breaks code** that writes match arms after a lambda's parameters, as `{ o, fallback -> | #some(v), _ -> v }`:
  that is now a syntax error. The arms take the place of the parameters, `{ | #some(v), _ -> v | #none, _ -> fallback }`
  ([Higher-order functions](../tour/lambdas-and-higher-order-functions)).
- A member of a context marked `@resumes(#once)` or `@resumes(#never)` is a capturing one: the handler a `use` gives
  for it is called with the rest of the handled code, which it may resume once, keep for later, or never resume. Its
  declaration names that continuation as its last parameter, and a call leaves it out
  ([Resuming handlers](../deep-dives/resuming-handlers), [`NYX0059`](../standard-tools/errors#nyx0059-unknown-resumption),
  [`NYX0060`](../standard-tools/errors#nyx0060-capturing-member-whose-type-doesnt-declare-its-continuation)).

**Standard library**

- `Text`, in `nanyx/text`, is a string read as a sequence of graphemes, with `length`, `at`, `slice` and `graphemes`
  counting what a reader sees as characters. Its index of grapheme boundaries is built the first time it is needed
  ([text](../stdlib/text)).

**Tools**

- `nanyx check`, `build` and `test`, run in a terminal, hand their work to a compile server that stays up between
  commands and keeps each file's check, and each function's lowering, inlining and emitted text, while nothing they
  read changes. `--no-server` or `NANYX_SERVER=0` runs a command in its own process, and `nanyx server stop` stops the
  server ([The compile server](../standard-tools/command-line#the-compile-server)).
- `nanyx test` shows a line with its time for each step before the tests run: reading the manifest, starting the type
  checker, checking the package, compiling the tests and generating WebAssembly
  ([What the compiler shows while it works](../standard-tools/command-line#what-the-compiler-shows-while-it-works)).
- A step under a second is timed in milliseconds, `38ms`, rather than shown as `0.0s`.
- A compiler no longer unpacks the packages it ships into the package cache, where two builds of the same version, such
  as a release and one built from source, replaced each other's copies. It builds from its own copy, so the warning
  `NYX0308` is gone, and the copies older compilers left in `~/.nanyx/packages` can be deleted
  ([Shipped packages](../deep-dives/shipped-packages)).
- The warning [`NYX0313`](../standard-tools/errors#nyx0313-checked-library-of-another-build-of-the-compiler) says when
  the checked standard library beside the compiler was written by another build of it, as a fully trimmed publish
  leaves it, so that every compile would check the library from source.
- The formatter puts a lambda on one line or on three, `{ x ->`, its body, and `}`, rather than leaving a long body on
  the arrow's line ([Lambdas and matches](../standard-tools/formatter#lambdas-and-matches)).
- Nanyx works in the Zed editor, with a Tree-sitter grammar for colours, outline and indentation, and `nanyx lsp` for
  the rest ([Zed](../standard-tools/zed)).

**Performance**

- A package's test build reuses the build's checks of its modules rather than checking them again.
- Loading a package parses each of its files once, and none of the console host's shipped packages' files.
- A type whose WebAssembly name would be long is named by a hash of it, which cuts a large program's `.wat` by a fifth.

**Fixes**

- `nanyx test | Out-String` on Windows no longer hangs when the command has started the compile server.

# 0.82.0

*11 December 2026*

The old names of the sized number types and of `Map` and `Set` are now errors, and the types' descriptions use the new
names. `Iterable` walks a collection with a cursor, through `begin` and `step`, rather than through `loop`. Several
programs that failed to compile, or ran at the wrong type, now work.

**Language**

- **This breaks code** that attaches `loop` to make a type iterable: `Iterable`'s members are now `begin`, which gives
  a cursor, and `step`, which gives `#next(element, cursor)` or `#done`. Calling `loop(xs, f)` still works, as a prelude
  function over them ([Iterable](../stdlib/prelude-sequences#iterable)).
- **This breaks code** that writes the former names: `I8` … `U64`, `F32` and `F64`, and `map` and `set` as a type's
  name or before a dot, are now the error
  [`NYX0114`](../standard-tools/errors#nyx0114-not-a-built-in-type), with a fix that writes the name
  ([Sized numbers](../advanced/sized-numbers), [Built-in type names](../tour/types#built-in-type-names)). A conversion
  called by its former name, `int.toI8`, is no longer read as `int.toInt8`.
- A sized number's tag in a type's description is its name in lower case, `#int8` … `#uint64` and `#float32`. The
  former tags, `#i8` … `#f32`, still match, with the warning
  `NYX0341`, and will be
  errors in a later release ([Inspecting a type](../tour/functions#inspecting-a-type)).
- A `with` on a record gives a field updated from an empty list the type of its new value:
  `(xs = [], n = 0) with (xs = [1])` has `xs: list(int)` ([Types](../tour/types)).
- A `not` in scope hides the built-in `not` in the checker, as it already did when the program ran.
- A generic function kept in a local record, a tuple or a destructuring def has one type, rather than running at the
  wrong one ([Type inference](../tour/type-inference-and-annotations)).

**Standard library**

- `string.padStart` and `padEnd` pad to a width in characters rather than bytes, so `"£5"` padded to 4 is `"  £5"`
  ([string](../stdlib/string)).
- A set's or map's key can hold a function or a `Lazy`, given its own `==` and `hash`.

**Tools**

- `nanyx test` runs a script's doc test that starts with an `import`, and reports what the backend can't compile as a
  diagnostic rather than crashing.

**Fixes**

- A function that requires a context at a list, a tuple or a record of its type variable, as `Show(list(p))`, compiles
  rather than failing with `NYX0301`.
- An inferred function generic in a measured value's storage, or in a type alias's arguments, compiles
  ([Units of measure](../advanced/units-of-measure)).
- An `assert` whose condition passes a qualified function as a value, as `list.length`, runs.
- A record given for a variable after another, whose field is a tag union the first closed, as `#some(string)` then
  `#none`, checks: the field's type is the two joined, whichever is solved first.

# 0.81.0

*10 December 2026*

The sized number types and the map and set types get their spelled-out names, `Int8` … `UInt64`, `Float32`, `Float64`,
`Map` and `Set`, with the old names a warning for now. Builder blocks collect the statements written in them, generic
code can build square-bracket literals, a string can be walked by its graphemes, and programs get smaller and faster:
strings build with fewer allocations, matches test their arms with less code, and functions nothing calls are left out.

**Language**

- The sized number types are written `Int8`, `Int16`, `Int32`, `Int64`, `UInt8` … `UInt64`, `Float32` and `Float64`, and
  the compiler prints them so. `int` is still `Int64` and `float` still `Float64`, and the conversions follow the
  names: `int.toInt8`, `Int32.toInt`, `float.toFloat32`. The former names, `I8` … `U64`, `F32`, `F64` and
  `int.toI8`, still compile, with the warning
  `NYX0338` and a fix that writes the
  new name. They will be errors in a later release ([Sized numbers](../advanced/sized-numbers)).
- The map and set types are written `Map(k, v)` and `Set(a)`, and their functions are `Map.fromList`, `Set.insert` and
  the rest. `map` and `set` as a type's name still work, with the warning
  `NYX0339` and a fix that writes `Map`
  or `Set` ([Built-in type names](../tour/types#built-in-type-names)).
- A function can build a square-bracket literal of a type variable by requiring the new prelude context
  `FromArray(c)`, so generic code can build whichever collection it is called at
  ([FromArray](../advanced/contexts#fromarrayc)).
- A builder's block can give its items by writing them: `list.build { 1; 2 }` is `[1, 2]`, through the new `#collect`
  keyword kind that the prelude's `emit` has ([Collecting statements](../advanced/workflows#collecting-statements)).
- A context can declare a member of kind `context`, a list of contexts its members require, which each instance fixes
  as it fixes an associated type ([Associated contexts](../advanced/contexts#associated-contexts)).
- A lambda that uses a parameterised context carries it in its type, as it does a plain context, so it can no longer
  take a `memory` block's cell or a scoped context out of its scope ([Contexts](../advanced/contexts)).
- A lazy value that refers to itself is
  [`NYX0337`](../standard-tools/errors#nyx0337-lazy-value-that-refers-to-itself).
- A protected or private context with parameters is supplied only by its own instance, not by a wider context's.

**Standard library**

- `nanyx.html`'s elements take a block of their children rather than a list, `div([]) { h1([]) { text("Hi") } }`.
  **This breaks code** that passes them a list ([html](../stdlib/html)).
- `Grapheme` and `string.graphemes` walk a string's graphemes once ([string: graphemes](../stdlib/string-graphemes)).
- `Offset` has a new member, `stepsWithin`, so an interval's steps are counted to its end and never work out a value
  past it: `(0..int.maxValue) \Interval.by(int.maxValue // 2)` no longer overflows.
- A sorted map's and a sorted set's `union`, `intersection` and `difference` split and join their trees, and their
  `map`, `filter` and `range` build the result from entries already in order, in less time.
- A `for` over a map or a set, and their `toSeq`, walk the store rather than copying it into a list first.

**Tools**

- A call's error about a field names the type or def it calls, and its parameters as parameters.
- `NYX0202` names the code that makes a variable a particular type, and `NYX0233` points at the value a `memory` block
  gives back, with its type.
- `NYX0003` names the whole path of the file an import looked for, `.nyx` included.
- A `def` written as a function header, `def f(a) = …`, says how a function is written.
- An operator before a closing bracket, `println(1 +)`, is reported as missing its right operand, not as unspaced.
- Rename changes a name where an import lists it.
- The formatter keeps the brackets of a tuple def with a comment among its items.

**Performance**

- A chain of string joins, and `println`'s line, are built with one allocation, and the text of a `bool` or a tag
  without a payload is picked from a literal rather than built. Strings no longer end with a zero byte.
- An array literal's constant items are copied from the data segment, a `for` over an `Interval(int)` value counts
  with its bounds, a match tests its arms with less code, and the core IR simplifier folds constants.
- A program leaves out the drop and dup functions nothing calls, the prelude definitions a record field read seemed to
  name, and pushes that are only dropped.

**Fixes**

- A builder's block inside another builder's block no longer emits into the outer builder when its type is smaller
  than the inner builder's.
- Calls through a context variable to a parameterised context, and an inner lambda's `use` of an instance its def
  names, compile rather than failing with `NYX0301`.

# 0.80.0

*8 December 2026*

Lazy values arrive in the prelude, the string type is called `Utf8String`, and the functions on strings move to
`nanyx/string`, clearing `nanyx/text` for a type of text made of graphemes. A type with a field of a dimension alone,
`timeout: Time`, can now be used from another module, and many contexts that failed to compile now do.

**Language**

- The string type's capitalised name is `Utf8String`; `string` is still its alias, and is what the compiler prints.
  **This breaks code** that writes `String`: like `Int` and `Bool`, it is now the error
  [`NYX0114`](../standard-tools/errors#nyx0114-not-a-built-in-type), with a fix that writes `string`
  ([Attached definitions](../advanced/attached-definitions)).
- A type with a field of a dimension alone, as `(url: string, timeout: Time)`, is generic in that field's storage, so it
  can be used from another module and given `3s` or `1.5s`. A function that needs a context of the storage writes it,
  as `[ToString(a)] W(a) -> string` ([Units of measure](../advanced/units-of-measure#dimensions-in-types)).
- A measured value whose storage is a type variable prints in its units, `3s` rather than `3000000000ns`, and a field a
  default fills in has the storage its literal is written in ([Printing](../advanced/units-of-measure#printing)).
- A name bound twice in one pattern is [`NYX0215`](../standard-tools/errors#nyx0215-name-bound-twice-in-a-pattern), and
  a lambda given where a pure function is expected, in an annotated def, is
  [`NYX0227`](../standard-tools/errors#nyx0227-function-requires-contexts-not-allowed-here).
- A context's member called at several instances is the one its arguments fit, and two contexts may have members of the
  same name ([Contexts](../advanced/contexts)).

**Standard library**

- `Lazy(a)` is a pure value worked out the first time it is read, and kept: `lazy { e }` makes one, `Lazy.value(x)`
  reads it and `Lazy.ready(v)` wraps a value already worked out. It needs no context
  ([prelude: lazy values](../stdlib/prelude-lazy)).
- The functions on strings are in [`nanyx/string`](../stdlib/string). They need no import; one is needed only to name
  `StringSlice`. `import nanyx/text` still works for now and gives the same functions, but `nanyx/text` will become the
  module of `Text`, so import `nanyx/string`, or nothing.
- `padStart` and `padEnd` never cut a multi-byte fill in the middle of a character.
- A range that reaches `int.maxValue` stops at it, and an int past its type's range is a failed scan, not a crash.

**Tools**

- The VS Code extension's live mode, coverage marks and continuous runs work with this release's test runner: a stopped
  watch run keeps the coverage of the tests that ended, so `nanyx test --watch --impacted` reruns a test that went red
  once the bug is fixed ([Coverage](../standard-tools/command-line#coverage)).
- Hover, go to definition and signature help work on a name an import lists, on a call through an import's alias, and
  on a context member's call. Hover, the Info view and refactorings write a name that needs backticks with them.
- A syntax error names the tokens it expects as they are written, `x = 20` says a def can't be reassigned, a tag pattern
  with the wrong number of payload values is reported at the pattern, and each fault of a record literal at its own
  field.
- The formatter keeps a comment after an opening bracket on its line, the spaces a triple-quoted string's lines end in,
  and a trailing comment the same when formatted twice.

**Fixes**

- Many programs that used contexts and failed to compile with `NYX0301` or crashed now compile: an inferred def's
  context members, a context's associated type a signature leaves out, a local function generic in a context variable
  given a continuation that waits, a handler generic in a type only its block's context has, a lambda that captures a
  block's context, and a protected or private context with parameters.
- A context instance built from a type's attached definitions requires the contexts those definitions need beyond
  their members' types where the instance is found, as `Memory` for an `MArray` passed as an `Iterable`, or `Console`
  for a `[Console] Stream(int)`, and passes them, rather than trapping at run time
  ([Context synthesis](../advanced/contexts#context-synthesis)).
- An unannotated function that interpolates a field of its record compiles, a type's constructor can be called
  through an import's alias, and a type an export's type reaches is carried in with the import.
- `nanyx run` of a script whose statements wait runs it rather than saying there is nothing to run.
- Printing a list of `undefined` works, an empty range pattern that leaves out `int.minValue` matches nothing, and a
  block bumped past 4 GB is out of memory rather than corrupt.
- The language server's test listing leaves out the row and values of an ordinary test rather than sending them as
  null.

# 0.79.0

*7 December 2026*

Tests learn what they cover. `nanyx test` records which code each test runs, reruns only the tests an edit reaches, and
runs the examples in doc comments as tests. And a project groups packages that are developed together.

**Language**

- A code block in a doc comment fenced ```` ```nanyx test ```` is a test: its `assert`s run whenever the tests do, in a
  package or a single file, so an example in the documentation is checked. A block fenced ```` ```nanyx fragment ```` is
  an example that isn't run ([Tests in doc comments](../tour/attributes#tests-in-doc-comments)).
- A test file, or a test package, sees only what a module exports. Tests beside their code suit scripts and small
  programs; a library's belong in test files ([Test files](../tour/packages#test-files)).

**Tools**

- `nanyx test --coverage` records which places of the code each test runs, and whether a failing test ran them
  ([Coverage](../standard-tools/command-line#coverage)).
- `nanyx test --impacted` reruns only the tests a change reaches: those that ran a function you changed, or anything in a
  file where something else changed, and new tests. With `--watch`, a save on Stowage's 22 tests reran 18 after an edit
  to one function, and none with no edit ([`nanyx test`](../standard-tools/command-line#nanyx-test)).
- A `.nyxproj` groups packages developed together: in its directory, `nanyx check`, `build`, `test` and `pull` work on
  each package in turn, and `nanyx run` runs the one the project names ([Projects](../tour/packages#projects)).
- `nanyx test --stdlib` runs the standard library's doc tests ([`nanyx test`](../standard-tools/command-line#nanyx-test)).
- The official linter warns about an example in a doc comment that is neither a test nor a fragment
  ([Example in a doc comment neither a test nor a fragment](../standard-tools/official-linter#example-in-a-doc-comment-neither-a-test-nor-a-fragment)).
- The formatter formats the code of the examples in doc comments
  ([Examples in doc comments](../standard-tools/formatter#examples-in-doc-comments)).
- A new example, Tumbler: crack a vault's five-letter word in six picks, its marks shapes as well as colours. It's a
  server and a browser client, so the answers never reach the page: `nanyx run --watch` in `examples/tumbler/server`.

**Fixes**

- A test that gives back a value, a doc test or a `@test`, is reported as one error that says to `assert` it, not with an
  `if` that has no `else`.
- A single file with a `module` line can run its tests.
- Overdue no longer counts a book picked up as returned: a game lost with every book in hand says so.

# 0.78.0

*6 December 2026*

Browser apps hear pointers, so a phone's on-screen buttons can be held, and the fourth demo walks through a library in
3D drawn with nothing but CSS.

**Standard library**

- `nanyx.html` has `onPointerDown` and `onPointerUp`, for the mouse, a pen or a finger. A pointer that leaves the element
  or is cancelled lets go, and the page doesn't scroll or zoom under a held button ([Pointers](../advanced/hosts#pointers)).

**Tools**

- A new demo, Overdue: at closing time in an old library, find the stray books and bring them to the returns desk before
  the doors lock. It's drawn in 3D with CSS transforms, its level a `lazy` part, so a frame sends about 500 bytes, and
  it plays on a phone with a held pad ([/demos](https://nanyx.dev/demos)).

# 0.77.0

*6 December 2026*

A browser app's large views get cheap: a part of a view that hasn't changed is skipped rather than sent again. And two
more demos join Lost Ping on [/demos](https://nanyx.dev/demos).

**Standard library**

- `nanyx.html`'s `lazy(key = …, render = …)` marks a part of a view that is drawn again only when its key changes. Until
  then the browser host sends a marker in its place and the page leaves it alone, so a view of 1,000 unchanging
  elements and a few moving ones sends about 0.5 KB a frame rather than 130 KB. In development, a key that leaves out
  something the part depends on is reported in the browser's console ([Large views](../advanced/hosts#large-views)).

**Tools**

- Two new demos on the browser host: Glowworm, a worm crawling a grid eating fireflies, and Stowage, a falling-crate
  puzzle in a ship's hold. Each release builds them, and the docs site serves them under
  [/demos](https://nanyx.dev/demos).

# 0.76.0

*6 December 2026*

A browser app's model can hold measured values, and Lost Ping, the demo, now measures its room in pixels and time.
Two races between builds in one process are fixed, one of which the language server could hit.

**Language**

- A browser app's model may hold measured values, such as a `Time` or a distance in `px`: they are kept across a reload
  and shown in the timeline in their units. For now a measured value is described by the number it stores
  ([Units of measure](../advanced/units-of-measure)).

**Tools**

- Lost Ping measures its world in units: a `Distance` dimension in `px`, speeds in px/s and gravity in px/s², and its
  tests read in units ([/demos](https://nanyx.dev/demos)).

**Fixes**

- A package build checks each dependency's module once, even while another build in the same process checks the same
  dependency. A build could fail with NYX0301, "a definition without a type", and so could the language server with two
  packages open that share a dependency.
- Node and symbol ids are never given twice when builds in one process run at once.

# 0.75.0

*5 December 2026*

Browser apps hear the keyboard, and the docs site gets its first demo: Lost Ping, an endless runner written as a browser
app, at [nanyx.dev/demos/lost-ping](https://nanyx.dev/demos/lost-ping).

**Standard library**

- `nanyx.html` has a typed `Key` and `onKeyDown` and `onKeyUp`, which give `update` a message for each key pressed or
  released. A game hears keys with nothing focused, and the keys that would scroll the page don't
  ([Keys](../advanced/hosts#keys), [key](../stdlib/key)).

**Tools**

- `examples/lostping` is an endless runner on the browser host: a robot that has lost the connection runs through a
  server room, jumping cables and ducking falling packets. Each release builds it, and the docs site serves it under
  [/demos](https://nanyx.dev/demos).

# 0.74.0

*5 December 2026*

Browser apps grow up: they are styled, served by their own server, keep their state when the code changes, and can be
stepped backwards and forwards through a timeline. Programs of every kind reload on a change, and checking and
building are faster.

**Language**

- A `toString` attached to a dimension is its `ToString`, wherever its values print, so `GBP` can print as pounds and
  pence ([Units of measure](../advanced/units-of-measure#printing)).

**Standard library**

- The `t` format spec writes a `Time` as a clock, `5:30` or `1.01:01:01`, with `0` and a width for leading zeros and
  hours, `{d:08t}` → `00:05:30`, and a pace, `{x:t /mi}` → `6:30/mi`, and reads them back
  ([Units of measure](../advanced/units-of-measure#printing)).

**Tools**

- A browser app has static files, `stylesheets` and a `title`, and `nanyx run` restyles the page when a stylesheet
  changes ([Styling an app](../advanced/hosts#styling-an-app)).
- The HTTP host serves a browser client beside its routes, `settings = (client = "../client")`, with one dev loop for
  both ([Serving a browser client](../advanced/hosts#serving-a-browser-client)).
- Hot reloading under `nanyx run --watch`: a server swaps its build without closing its port
  ([Reloading a server](../advanced/hosts#reloading-a-server)), a browser app keeps its model, or replays its messages
  when the model's type changed ([Reloading an app](../advanced/hosts#reloading-an-app)), and a console program
  restarts with its last run's inputs replayed.
- `nanyx run --replay <file> --live` goes on live where the program diverges from its recording
  ([Command line](../standard-tools/command-line#nanyx-run)).
- Time-travel debugging for browser apps: `nanyx run` keeps a timeline of messages and models, which VS Code's
  Timeline view scrubs, pauses and resumes from, a step's update runs under the debugger, and a timeline saves to a
  file that `nanyx run --replay` opens ([The timeline](../advanced/hosts#the-timeline),
  [A browser app's update](../standard-tools/debugger#a-browser-apps-update)).
- `brew install nanyx-lang/nanyx/nanyx` installs the compiler on macOS and Linux
  ([Installation](../getting-started/installation)).

**Performance**

- A warm compile is about a fifth faster: the core IR is walked without allocating, lowering builds its module-wide
  maps once, and a library module's imports are merged once rather than on every compile.

**Fixes**

- `dbg` in a generic function prints each type its own way, not as the first type it met.
- The checker no longer hangs on recursive aliases that differ only in a union's order.
- `nanyx run` doesn't crash when a directory above the file can't be listed, and reading a package's files lets an
  editor save them meanwhile.
- The inliner keeps a fold's starting value when its closure is kept across the call, and a context member's name
  when an inlined module has a def of that name; a `use` in a lambda supplies what another `use`'s member needs.

# 0.73.0

*4 December 2026*

A failed `assert` of an `==` says which side was expected and where the two differ.

**Tools**

- A failed `assert(a == b)` writes `expected:`, the right side, and `actual:`, the left, and when both are strings marks
  the first character that differs with a caret ([console](../stdlib/console)). `nanyx test --format json` reports the
  two sides as `expected` and `actual`, and the VS Code extension shows them as a diff in the Test Results
  ([Command line](../standard-tools/command-line#nanyx-test)).

# 0.72.0

*4 December 2026*

A program can run again on every change in one warm process, which live mode in the editor now uses, and type errors
say where in a value they are.

**Language**

- A guard of several parameters tests the values of a `match` of several values, or a tuple, at once:
  `match a, b | { < } -> "less"` ([Guards](../tour/pattern-matching#guards)).

**Tools**

- `nanyx run --watch` and `nanyx test --watch` build and run again on each change, in the same process, so a run after
  the first takes a fraction of the time ([`nanyx run`](../standard-tools/command-line#nanyx-run)). The browser host's
  `nanyx run` reloads after a change to a local dependency too.
- A mismatch inside a record, tuple, tag payload or function type says where it is, "in field 'init'", names both
  fields when they make a type variable two types, and writes a named type by its name. A record entry, such as a
  browser app's, is reported at the field that doesn't fit.
- A plain number where a measured value is expected, or the other way round, says how to make one, `* 1gbp`, with a
  quick fix.
- The official linter's fix for an unused private definition can export it as well as remove it
  ([Official linter](../standard-tools/official-linter#unused-private-definition)).
- In a manifest, completion inside `#version(` offers the package's published versions
  ([VS Code extension](../standard-tools/vs-code-extension)).

**Fixes**

- A type declared in the module that declares a dimension reads the dimension's name as the dimension, so
  `type Product = (price: GBP)` holds a `289p` and `p.price * 3` is a `GBP`.
- A call that fills in a default or passes a tag to a function requiring a parameterised context takes its own
  instance, so a builder's children go to the right parent.

# 0.71.0

*4 December 2026*

Apps in the browser: the browser host runs an Elm-style app of `init`, `update` and `view` in a web page, and the
playground runs programs of several files. Ranges are intervals, with `..<`, and the standard library has sorted maps,
priority queues and deques. Strings can be triple-quoted.

**Language**

- A range is an `Interval`: `a..b`, `a..<b`, which leaves out its end, and `a..`. A range in a `for` loop or in
  `seq[...]` is still a lazy sequence, and `[1..5]`, `Array[1..5]` and `seq[1..5]` expand one in a literal. Range
  patterns take `..<` too, and run ([Ranges](../tour/ranges)).
- Triple-quoted strings: `"""` with holes and format specs, and `'''` raw, as C#'s raw string literals, their lines
  kept in line with the opening quotes ([Triple-quoted strings](../getting-started/basics#triple-quoted-strings)).
- `@test(#cases(rows))` runs a test once per row of a table, each row a test of its own
  ([Tests from a table](../tour/attributes#tests-from-a-table)).
- `@keepsDimension` marks a number conversion that keeps a measured value's dimension, and a unit spec can write a
  duration as a clock or in several units with a segment list ([Units of measure](../advanced/units-of-measure#segments)).
- `Enumerable`'s member is `next`, which gives `#last` at a type's last value, so counting through a finite type ends.
  **This breaks code** that uses `succ`.
- Prefix `-` reads `negate` through a new context, `Negate(a)`, and `Sub`'s `-` gives its `delta`: a `Time` for two
  `Instant`s. **This breaks code** that requires `Sub(a)` to negate ([Contexts](../advanced/contexts)).
- `Iterable` is loop-only: a type gets it by attaching `loop`. **This breaks code** that implements `Iterable` another way.

**Standard library**

- `SortedMap` and `SortedSet`, with range queries by an `Interval` ([SortedMap](../stdlib/sortedmap)),
  `PriorityQueue` ([PriorityQueue](../stdlib/priorityqueue)), `Deque` ([Deque](../stdlib/deque)) and `MUnionFind`, in
  a memory block ([MUnionFind](../stdlib/munionfind)).
- `Interval`, the values of an ordered type between two ends ([Intervals](../stdlib/prelude-intervals)), and slicing
  by one, `xs \slice(1..<4)`.
- `string.join` and `string.concat` take any `Iterable` collection of strings.
- `f`, `e` and `%` with no precision write only the digits a value needs. `g` must have one, its significant figures:
  **`"{x:g}"` is an error now** ([Format](../stdlib/prelude-format)).
- `nanyx.html`: HTML views as values, which the browser host draws and `Html.toString` writes out as text
  ([html](../stdlib/html)).

**Tools**

- The browser host, `nanyx.browser.host`, runs an app in a web page: `nanyx new --host nanyx.browser.host` starts one,
  `nanyx build` writes the module with the page that runs it, and `nanyx run` serves it and reloads it after a change.
  `update` does effects through contexts and starts tasks with `later` ([The browser host](../advanced/hosts#the-browser-host)).
  A host's manifest can ask for the program's start to be exported, and ship a runner that `nanyx build` writes beside
  the module.
- The playground opens, edits, runs and shares a program of several files, and the Examples section opens each example
  in it ([Playground](../standard-tools/playground)).
- `nanyx run --debug` debugs a served program, each request a thread, and `nanyx test --debug` debugs tests, from the
  editor too ([Debugger](../standard-tools/debugger#a-served-program)).
- In the editor: call hierarchy, Go to Implementations and Go to Type Definition, highlights of the name at the cursor,
  inlay hints naming a positional call's parameters, folding ranges, document links, completion of tags after `#` and of
  a match's missing arms, manifest hover and completion, renaming and references across the packages that depend on a
  package, and moving a file updates the imports of it by path ([VS Code extension](../standard-tools/vs-code-extension)).

**Performance**

- A function that gives a tag with a payload and isn't inlined gets a second version that leaves the payload in a
  global, so a caller that takes it apart at once allocates nothing: a `map.get` that finds its key makes no `#some`.
- A `for` over one collection runs through its `loop`, and one over an interval counts without a tag.
- The published `nanyx` is trimmed: the Windows download is 58 MB, down from 76 MB.

**Fixes**

- A tag a lambda gives back, an `if`'s branches and a match's arms, spread arms included, are checked against the type
  expected of them.
- A nested type is reported at once rather than unfolded without end, allocation sizes are checked before they are cut
  to 32 bits, and a function named as a value carries a parameterised context its host provides.

# 0.70.0

*1 December 2026*

Defaults are complete: a field can be optional, a function's named parameters can have defaults, and the editor shows
and fills them in. A manifest is checked by the type checker, and an empty collection's case has one tag.

**Language**

- A named field can be optional, `repository?: string`, which is `#some(string) | #none` defaulting to `#none`, given
  as `repository = "acme/web"` or passed on as `repository? = maybe` ([Records](../tour/records)).
- A def's named parameters can have defaults and `?`, in its signature or in its lambda when it has none,
  `def join: (list(string), sep: string = ", ") -> string`. A direct call or a pipe fills in those it leaves out
  ([Functions](../tour/functions)).

**Standard library**

- Every function that has nothing to give because its collection is empty gives `#empty`: `head`, `last`, `min`,
  `max`, `minBy`, `maxBy`, `peek`, `pop` and `reduce`, on every collection. **This breaks code** that matches
  `#emptyList`, or `#none` from those functions. A lookup or search that finds nothing still gives `#notFound`.
- `nanyx/manifest` declares a manifest's types, `Manifest`, `Package`, `Dependency` and the rest, with their defaults
  and doc comments ([manifest](../stdlib/manifest)).

**Tools**

- A `.nyxp` manifest is checked by the type checker against `nanyx/manifest`'s types, so a field misspelt, missing or
  of the wrong type is an ordinary type error with its suggestions. `NYX0022` is gone, and `NYX0021` now covers only a
  host's or linter's `settings` ([Packages](../tour/packages)).
- In the editor: signature help shows a call's signature with its defaults and the named parameters still to give;
  completion offers a call's or a literal's named arguments not given yet, with their defaults; fixes and a refactoring
  fill in the fields a literal or call leaves out; and hover, field errors and opt-in inlay hints show defaults
  ([VS Code extension](../standard-tools/vs-code-extension)).
- `nanyx bump` records defaults and `?` in a package's API, and classifies adding, removing or changing one.

# 0.69.0

*1 December 2026*

Strings can be matched and read by templates with typed holes, so a program can parse a line or route a request by its
path in a pattern, and a record type's fields may have defaults.

**Language**

- A string with holes is a pattern: `"{name}: {age:d}"` matches a string and binds `name` and `age`, an `int`, wherever a
  pattern can go, a list of segments among them. A hole is read through `FromString`, or through the new `Scan` context
  when it has a spec ([String patterns](../advanced/string-patterns)).
- `scan(text, "...")` reads a string by a template into a record of its holes, giving `#some(record)` or a `#badScan`
  that says where and what it expected ([`scan`](../advanced/string-patterns#scan)). `list.scan`, `seq.scan` and
  `array.scan` are unchanged.
- A named field of a top-level `type` may have a default, `type Options = (url: string, timeout: int = 30)`, filled in
  at a call of the type's constructor and at a record literal whose expected type is the type
  ([Fields with defaults](../tour/records#fields-with-defaults)).

**Standard library**

- `map.get` is now `map.at`, and `Trie.get` and `StringTrie.get` are `at`, giving `#notFound` rather than `#none`.
  **This breaks code** that calls `Trie.get` or `StringTrie.get`; `map.get` stays for now as an alias of `map.at`. Maps
  also gain `map.select`, and sets and maps gain `find` and `selectOne` ([map.at](../stdlib/prelude-maps#mapat),
  [trie](../stdlib/trie)).
- `Request.segments` in `nanyx.http` is a request's path split at its slashes, each segment decoded, so a handler routes
  by matching it with string patterns ([Request.segments](../stdlib/request#requestsegments)).

**Tools**

- Search by type in the VS Code extension also searches the packages the document depends on, and counts a context as
  satisfied where the compiler would derive its instance from the type's parts, as `ToString(list(int))` from
  `ToString(int)` ([VS Code extension](../standard-tools/vs-code-extension)).
- The info view lists the types and contexts a file declares, and shows a `memory` block as a scope of its own; the
  library browser marks protected and private types. Hover and the info view give a union tag's and a record field's
  doc comment, and an imported definition's even when its file is gone
  ([Info view](../standard-tools/vs-code-extension#info-view)).

**Fixes**

- Raising a value to a negative power in a function generic over `Num` gives one over the positive power, where it
  crashed or gave `0.0`.
- `x ?? crash("message")` stops with the message, where it trapped with an indirect call type mismatch.
- A `for` loop over an expression whose body waits, such as one calling a Redis pipeline for each item, compiles, where
  the backend emitted WebAssembly that read an undeclared local.

# 0.68.0

*1 December 2026*

A fix that lets programs use packages from the index whose modules inline from each other, such as nanyx.redis.

**Fixes**

- A package from the index whose modules call each other's functions compiles. Its cached, checked copy kept the types
  of only one of the two times a module was checked, so a program that reached such a function through another module,
  as one using [nanyx.redis](https://github.com/nanyx-lang/redis) 0.1.0 does, failed with NYX0301.

# 0.67.0

*1 December 2026*

Programs can talk to a TCP server, so a client for Redis, Postgres or SMTP can be an ordinary package written in Nanyx.

**Standard library**

- `nanyx/tcp` declares `Tcp`, which the console host and the HTTP host provide under `nanyx run`:
  `tcp.connect(host, port)`, `tcp.write(connection, bytes)`, `tcp.read(connection, max)` and `tcp.close`, on bytes,
  `Array(U8)`, with text through `string.toUtf8` and `string.fromUtf8`. Other tasks run while a connect or a read waits,
  a request's trace records what each connection read so it replays with no server, and `tcp.fake` answers a client's
  tests ([Connecting over TCP](../advanced/hosts#connecting-over-tcp), [tcp](../stdlib/tcp)). A component build of a
  program that requires `Tcp` is an error for now (NYX0237).

**Fixes**

- A definition named like a member of another context, such as `tcp.write` beside `Console`'s `write`, is no longer
  built into every program.

# 0.66.0

*1 December 2026*

Traces of a running server can be replayed, the HTTP host keeps state between requests, and the editor gets refactorings
that change several files. Two changes break code: a `with`'s fields are always in brackets, and a manifest says where
each package comes from with one `from` tag.

**Language**

- A `with`'s fields are always in brackets, `user with (age = 31)`. Without them a `with` took every comma-separated
  item after it, so `record with x = 1` is now an error ([Records](../tour/records)).
- A custom pattern can be used inside other patterns, and in an `except` arm ([Custom patterns](../advanced/custom-patterns)).
- A range of chars works: `"a".."z"`, where a `seq(char)` is expected, counts through the letters, as a `char` has a
  successor ([Ranges](../tour/ranges)).
- A local def that doesn't write its type infers the arithmetic contexts its body uses, and an unannotated def that
  loops over its parameter in a `seq` block requires `Iterable` of it.
- A program's own context, or an imported type, named like one its host provides is its own, beside the host's.
- A deferred error is reported where the program reaches it: a lambda's when it is called, one in a formatted value
  when that value is made, and a generic def's at each type a use reaches it, rather than before the program starts.

**Standard library**

- The HTTP host provides `KeyValue`, a store that keeps state between requests: under `nanyx run`, in the project's
  `.nanyx`, so a later request and a restarted server find it ([Hosts](../advanced/hosts)).
- `fromSome` gives the value of an option that can only be `#some`.
- `MList`, `MArray`, `MStack` and `MSlice` get the read-only core functions, and sort, reverse and fill in place.
- A float quantity is written as the shortest text that reads back as it.

**Tools**

- A manifest says where each dependency, linter and host comes from in one `from` tag: `#version("0.5")`,
  `#path("../lib")` or `#github(repo = "acme/web", commit = "…")`, and a GitHub dependency's files are listed in a
  top-level `modules` list. The old fields are errors that say what replaces them ([Packages](../tour/packages)).
- A manifest gives its package's `description` and `license`, and `nanyx pack` packs its readme and licence. The editor
  gives hover and completion in a `.nyxp` manifest.
- `nanyx traces replay` replays a request's trace through the handler as it is now, and a trace replay, or live mode,
  fades the functions the run never entered ([nanyx traces](../standard-tools/command-line#nanyx-traces),
  [VS Code extension](../standard-tools/vs-code-extension#traces)). `nanyx traces` takes `--format` and `--dbg-to`.
- New refactorings: move a def or a type to another module of its package, and make a parameter named or positional,
  updating every call. A quick fix can now edit another file ([VS Code extension](../standard-tools/vs-code-extension)).
- The Library view lists a file's packages, and the public modules and what they re-export.
- `nanyx run` of a file in a package runs it as its package, with traces under the package's root and its host's port.
  `nanyx test` of a package's file runs its tests in its package's test build. `nanyx run --allow-dir` can be given
  more than once ([Command line](../standard-tools/command-line)).
- Debugging a served program says why it can't be debugged yet, rather than failing to start.

**Performance**

- An array that nothing else holds is mapped, filtered, reversed and sorted in its own block, with no copy.

**Fixes**

- A test build with 1,000 tests no longer overflows the stack.
- A program compiles to the same WebAssembly each time.
- The formatter keeps a comment at the start of an `if`'s `then` branch in the branch.
- `nanyx run` of a script with no program and no tests says it has nothing to run.
- A def with a type error no longer requires contexts of its own type variables, and a positional pattern on a named
  tag payload is reported at the pattern.
- A selection of only spaces no longer fails the editor's code actions, and an attribute before an item with a syntax
  error isn't reported as misplaced.
- A component build whose host has no WIT says so; seeding a shipped package no longer leaves a half-unpacked copy.

# 0.65.0

*30 November 2026*

Completion in the editor knows the contexts the code is given and the type expected where you are writing.

**Tools**

- Completion offers the members of the contexts in scope: those a def's signature gives it, those a lambda's type
  requires, and those a `use` loads. Each is shown with its context's name, and a def that doesn't write its type, which
  can't call them, isn't offered them ([VS Code extension](../standard-tools/vs-code-extension)).
- What fits the type expected at the cursor is offered first: values of that type, then functions that give one. It
  ranks a call's arguments, including one not written yet in `apply(|)`, the value of a def that writes its type, the
  branches of an `if`, an operator's operands and the fields after a dot, and works while the text doesn't parse.
- After `with`, where the name of a field to update goes, completion offers the fields of the record being updated.

# 0.64.0

*30 November 2026*

The official linter is an ordinary package, and a package keeps building as the compiler is updated, with no
`nanyx pull` before it.

**Tools**

- The official linter runs only as its package, `nanyx.lint`, written in Nanyx against the public linter contract,
  with the same rules, codes and fixes as before ([The official linter](../standard-tools/official-linter)). An
  `@allow` that suppresses nothing is now the linter host's own check, `lint/unusedAllows`, reported whenever any
  linter runs, with its severity in the manifest's `lint` field, `lint = (unusedAllows = #off)`
  ([Configuring linters](../advanced/linters#configuring-linters)).
- A manifest is written without its record's brackets, its fields at the start of the line; the bracketed form still
  reads ([Package manifests](../tour/packages#package-manifests)).
- A dependency on a package the compiler ships needs no version: `(package = "nanyx.fs")` is the compiler's own copy,
  and `nanyx install` writes it so ([Package dependencies](../tour/packages#package-dependencies)).
- `nanyx check`, and `run`, `check` and `test` of a single file of a package, bring the package's lockfile up to date
  first, as `build` and `run` of the package did, so nothing needs a `nanyx pull` before it.
- The playground runs linter packages, so a program with `::linter nanyx.lint` shows its diagnostics there.

**Fixes**

- A lockfile an earlier compiler wrote no longer stops a package whose shipped host or linter names no version, and a
  host that can't be read is reported as itself, not as an `@entry` in a library (NYX0031).
- A package the compiler ships reads and writes no lockfile of its own, so a stray one can't lock another compiler's
  packages (NYX0023).
# 0.63.0

*30 November 2026*

The editor lists tests without building them.

**Tools**

- The language server lists a package's or a script's tests, from a check in its own process that reuses what it has
  checked already, and VS Code's Testing view asks it rather than starting `nanyx test --list` for each package. It
  needs extension 0.9.52 ([VS Code extension](../standard-tools/vs-code-extension#testing)).
# 0.62.0

*30 November 2026*

A package keeps building as the compiler is updated.

**Tools**

- A host or linter the compiler ships needs no `version` in a manifest: `host = (package = "nanyx.cli.host")` and
  `linters = [(package = "nanyx.lint")]` mean the copies the compiler building the package ships, so a new compiler
  release no longer breaks the package with NYX0052. `nanyx new` writes them that way
  ([Packages](../tour/packages#entrypoints)).
# 0.61.0

*30 November 2026*

The standard library is imported only through its public modules.

**Standard library**

- Importing one of the library's files that isn't public, as `import nanyx/stack`, is an error (NYX0025) that names the
  public module to import it from, `nanyx/collections` ([Standard library](../stdlib/standard-library),
  [NYX0025](../standard-tools/errors#nyx0025)). nanyx.regex 0.1.3 builds with it.
# 0.60.0

*30 November 2026*

The standard library is imported through a few public modules, and bounded types reach the signatures that name them.

**Language**

- A signature that names a bounded type at a type variable requires its bound without writing it: `def total:
  list(Length(a)) -> Length(a)` can add the `a`s, and a type that holds a bounded type, as `Span(a)` holds
  `Length(a)`, has its bound too ([Bounded types](../advanced/contexts#bounded-types)).
- Tables are written with the header row on the line after the `[`, every row starting with `|`, and the `]` on a line
  of its own; the old `[|` … `|]` form still parses, and the formatter rewrites it
  ([Table literals](../getting-started/basics#table-literals)).
- A record field's or named argument's value can start on the line after its `=`, indented further, as a def's can.

**Standard library**

- The library's modules are imported through public modules: `nanyx/collections` (stacks, queues, tries, arrays and
  slices, with the prelude's lists, maps, sets and sequences), `nanyx/collections.mutable`, `nanyx/memory`, `nanyx/time`
  and `nanyx/host`, beside `nanyx/text`, `nanyx/math`, `nanyx/async`, `nanyx/random` and `nanyx/clock`. Errors, fixes
  and completion name the public module ([Standard library](../stdlib/standard-library),
  [collections](../stdlib/collections)).
- The HTTP client's functions are in `nanyx.http/client`: `import nanyx.http/client as client`
  ([client](../stdlib/client)).

**Tools**

- The editor completes a script's package versions after `::install` and `::host`, newest first, and fixes a version
  range there (NYX0009) with the newest version it accepts
  ([VS Code extension](../standard-tools/vs-code-extension)).
- Convert to interpolated string is offered anywhere in a `++` chain of strings, not only at its start
  ([VS Code extension](../standard-tools/vs-code-extension)).
# 0.59.0

*29 November 2026*

A generic type can say which contexts its parameters must have.

**Language**

- Bounded types: a type writes the contexts its parameters must have between `type` and its name, as
  `type [Num(a)] Length(a) = (base: a)`. Writing `Length(string)`, or making one with the constructor, is an error
  (NYX0327), and so is a bound that doesn't apply its contexts to the type's own parameters (NYX0326). A bound is met
  only by an instance the type gives itself, from its attached definitions or the compiler's own, never one a `use`
  loads. A bound grants nothing to the type's body, and a type argument that is a type variable isn't checked yet
  ([Bounded types](../advanced/contexts#bounded-types)).

# 0.58.0

*29 November 2026*

Tests and requests leave traces you can replay through the code as it is now, and the debugger evaluates expressions
where it stopped. The binaries are compiled ahead of time, so every command starts faster, and checking and compiling
take less time.

**Tools**

- Traces: `nanyx test` keeps each test's run as a trace in `.nanyx/traces`, and `nanyx run` keeps one of each request
  a served program answers. `nanyx traces list`, `pin` and `unpin` manage them, and `nanyx traces replay` runs a traced
  test through the code as it is now, showing its values. The editor's Traces view lists and replays them. Replaying a
  request's trace isn't supported yet ([`nanyx traces`](../standard-tools/command-line#nanyx-traces),
  [Traces](../standard-tools/vs-code-extension#traces)).
- The debugger evaluates an expression where it stopped, in the Debug Console and the Watch view, in a script's frames
  and a package's own. Hovering a local while stopped shows its value, or a part of it
  ([Evaluating at a breakpoint](../standard-tools/debugger#evaluating-at-a-breakpoint)).

**Performance**

- The binaries are compiled ahead of time with ReadyToRun, so a command no longer starts by compiling the compiler:
  `nanyx check` of a small script takes about 0.7 s rather than 1.2 s, and `nanyx run` of `examples/shop.nyx` about
  1.0 s rather than 1.9 s. The binary is bigger, about 154 MB on Windows rather than 116 MB
  ([Releases](../deep-dives/releases)).
- Checking a package takes less time: importing a module is no longer quadratic in its size, and a file of the package
  that another of its files imports is checked once. `nanyx check packages/nanyx.wasi` takes about 2.4 s rather than
  3.8 s.
- Compiling to WebAssembly takes less time and memory. A program's code is lowered only where its start reaches it, so
  hello world lowers 44 functions rather than about 150, and comparing the backend's types stops at the parts they
  share, which allocates about 40% less on a large program
  ([Memory management](../deep-dives/memory-management)).
- The parser skips the readings the next few tokens rule out, rather than try each one to fail.

**Fixes**

- A program with code the WebAssembly backend can't compile yet builds when nothing the program runs reaches that code.

# 0.57.0

*28 November 2026*

A replay under the debugger steps backwards, and a program with a map or a set runs under the debugger again. `dbg`
writes a measured value as `toString` does, and compiling a large program takes less time and memory.

**Tools**

- A replay under the debugger steps backwards: **Step back** goes to the statement before, and **Continue backwards** to
  the breakpoint before, by running the replay again from its start
  ([Stepping backwards](../standard-tools/debugger#stepping-backwards)).

**Performance**

- Compiling a large program to WebAssembly allocates about a third less and takes less time: a type's name is built
  once and kept, and substituting into a type keeps the parts it changes nothing in.

**Fixes**

- A program with a map or a set local runs under the debugger, which ran out of stack, or read memory it shouldn't,
  writing its locals. A frame of the standard library or a package shows no locals
  ([Debugger](../standard-tools/debugger#the-stack-and-variables)).
- `dbg`, the debugger and test output write a measured value as `toString` does, `1.5s` or `25.0m/s`, rather than
  `Time(1500000000)`, and the debugger shows measured locals, which it left out
  ([Units of measure](../advanced/units-of-measure)).

# 0.56.0

*28 November 2026*

The debugger now works on a recorded or replayed run, `nanyx run` on a file of tests runs them, and two new
refactorings turn a list of records into a table literal and back.

**Tools**

- `nanyx run --debug --replay <file>` debugs a recorded run, stopping at the same places with the same values every
  time, and `--debug --record` records the run it debugs. The debugger's Calls scope lists each call the run made to read
  or write outside, by the function the program called ([A recorded run](../standard-tools/debugger#a-recorded-run)).
- `nanyx run` on a single file that has tests and no program runs its tests, as `nanyx test` on that file does: a test
  file, which was `NYX0045`, and a script with no statements and no `@entry`, which ran nothing. An option only a program
  takes, such as `--debug` or program arguments, is refused there with a usage error that names it
  ([`nanyx run`](../standard-tools/command-line#nanyx-run)).
- Two refactorings in the editor: **Convert to table** writes a list literal of records with the same named fields as a
  table literal, and **Convert to list of records** writes a table literal back as the list it stands for
  ([Refactorings](../standard-tools/vs-code-extension#refactorings)).

# 0.55.0

*28 November 2026*

Nanyx has a debugger: `nanyx run --debug` speaks the Debug Adapter Protocol, with breakpoints, stepping, the stack and
each frame's values, and the VS Code extension drives it. A run can be recorded and replayed exactly, its HTTP requests
included. A `???` says what type goes in its place and what in scope would fill it. The official linter now runs as its
package, `nanyx.lint`, which the release ships ready to load.

**Language**

- A nominal type's parameters have a variance inferred from its definition, so an empty `Stack(undefined)` can be given
  where a `Stack(int)` is expected, as a `list(undefined)` can be for a `list(int)`. A parameter the type takes in, or
  holds to change, is still read strictly ([Top and bottom types](../tour/types#top-and-bottom-types)).
- `x \toString` works on a list, a tuple, a record, a tag and a unit quantity, writing it as a hole would, and
  `x \tryFormat(spec)` works on a unit quantity. `x \hash` and `x \compare(y)` work on lists, tuples, records and tags,
  through their derived `Hash` and `Ord` ([Contexts](../advanced/contexts)).

**Standard library**

- A unit quantity's format spec may name a composite unit of its dimension's parts: `format(36.0km / 1hr, ".1f km/hr")`
  is `"36.0km/hr"`, and `"{area:.0f mm*mm}"` works in a hole ([Units of measure](../advanced/units-of-measure)).

**Tools**

- `nanyx run --debug` runs a program under a debugger that speaks the Debug Adapter Protocol: breakpoints, stepping in,
  over and out, pausing, the stack, and each frame's variables, with records, lists and maps to expand. A frame further
  out shows its locals as of its call, and a crash shows the crashing frame's locals at the call that crashed
  ([Debugger](../standard-tools/debugger)).
- `nanyx run --debug --dap-port <port>` serves the debugger on a port of 127.0.0.1 and gives the program the terminal it
  runs in, so a program that reads input can be debugged ([Debugger](../standard-tools/debugger#in-a-terminal)).
- `nanyx run --record <file>` records everything a program reads from outside as it runs: its arguments, environment,
  files, the time, random numbers and HTTP responses. `nanyx run --replay <file>` runs it again exactly from the
  recording, whatever those hold now, and stops, naming the call, where the program asks for something different
  ([Recording and replay](../standard-tools/recording)).
- A `???` says the type the code around it expects and up to five names in scope that would fill it, in its error, on
  hover and as quick fixes ([Unimplemented code](../getting-started/basics#unimplemented-code)).
- The official linter runs as its package, `nanyx.lint`, turned on by an entry in a manifest's `linters` or a script's
  `::linter nanyx.lint`, in `nanyx check`, `build`, `run`, `test` and the editor. The release ships its lint build, so
  the first lint after an upgrade loads it rather than building it ([Official style linter](../standard-tools/official-linter)).
- `nanyx test --show-output` shows what each test printed, its `dbg`s among it, for a test that passes too, and a
  failing test's report shows its `dbg`s ([`nanyx test`](../standard-tools/command-line#nanyx-test)).
- `nanyx bump`, `nanyx publish` and `nanyx api-check` treat a change to a nominal type parameter's variance as a
  breaking change when the parameter takes less than it did, and as a minor one when it takes more
  ([Packages](../tour/packages)).
- The formatter keeps comments where they were written: after a match arm's `->`, among a union's cases, and before an
  `if`'s `else` ([Formatter](../standard-tools/formatter)).

**Performance**

- Compiling a program with large recursive types to WebAssembly is much faster: `nanyx.lint`'s lint build went from
  37 s to under 4 s.

**Fixes**

- The debugger's **Pause** no longer waits behind a program running a tight loop
  ([Debugger](../standard-tools/debugger#breakpoints-and-stepping)).
- On Windows, `nanyx.exe` started through a short 8.3 path builds packages again, instead of failing with NYX0301.
- A stale copy of a shipped package in the package cache, left by a compiler built from other sources, is replaced with
  a warning, NYX0308, rather than failing the build ([Errors](../standard-tools/errors#nyx0308)).
- Calling a function that multiplies or divides two of its parameters, with their types unwritten, with values of
  dimensions it can't combine is one error that shows the function with its parameters' types written, rather than a
  misleading mismatch or an internal error ([Units of measure](../advanced/units-of-measure#derived-dimensions)).
- A derived dimension's parts are written in the same order however a program is compiled
  ([Units of measure](../advanced/units-of-measure#derived-dimensions)).
- A record type with a field named `values` or `env` can be built from its type description.

# 0.54.0

*28 November 2026*

Values can be formatted: a `Format` context writes numbers, text, instants and unit quantities by a spec after
Python's, and a string's hole takes one, `"{price:.2f}"`. Live mode re-runs tests too and can show every value, and
`undefined` no longer leaks through a type's arguments. Two changes may need edits: a value built from `[]` with no type
written is a `list(undefined)`, no longer generic, and a `:` in an interpolated string's hole now starts a format spec,
so an assignment written in a hole needs brackets, `{(x := 1)}`.

**Language**

- A string's hole takes a format spec after a `:`: `"{price:.2f}"`, `"{count:,}"`, `"{name:>8}"`, `"{elapsed:.1f ms}"`.
  A spec the value's type doesn't take is an error when the program compiles, [NYX0307](../standard-tools/errors#nyx0307)
  ([Strings](../getting-started/basics#strings)).
- `undefined` joins with the other type inside a type's arguments: `[1, 2] ++ e` and `if c then e else xs` are a
  `list(int)` whichever side holds `undefined`, and an `MArray(undefined)` is no `MArray(int)`. A `[]` nothing says the
  elements of is a `list(undefined)`, so `items \head` is `#emptyList`, and a match on it needs no `#some` arm
  ([Top and bottom types](../tour/types#top-and-bottom-types)).

**Standard library**

- `format(value, spec)` writes a number, string, char, bool, `Instant` or unit quantity by a spec after Python's:
  `format(1234567, ",")` is `"1,234,567"`, `format(3.14159, ".2f")` is `"3.14"`, and `format(1500ms, ".1f s")` is
  `"1.5s"`. `x \tryFormat(spec)` gives `#badFormat` with the reason instead of stopping the program
  ([prelude: format](../stdlib/prelude-format)).
- `nanyx.analysis` and `nanyx.analysis.host` ship: the types a linter written in Nanyx is written against, and the host
  that runs one. Running such a linter from a manifest is still to come ([Configuring linters](../advanced/linters#configuring-linters)).

**Tools**

- Live mode in VS Code re-runs a saved file's tests too, updating the Testing view and their `dbg` values, with an
  `@test(#io)` test's files kept in memory. `nanyx test --files-in-memory` does the same from the command line
  ([Live mode](../standard-tools/vs-code-extension#live-mode), [`nanyx test`](../standard-tools/command-line#nanyx-test)).
- Live mode can show every value, as `= 84` at the end of its line, from the Live mode view or
  **Nanyx: Toggle showing every value**; `nanyx run --show-values` writes them to the `--dbg-to` channel
  ([Live mode](../standard-tools/vs-code-extension#live-mode)).
- The official linter's new `undefinedPayloadArm` hint draws an arm for a tag that can never match faint, with a fix
  that removes it ([Official linter](../standard-tools/official-linter)).
- Crash stacks, deferred errors, debug probes and profiles name each function as the program writes it, `perimeter`,
  `helper`, `list.map`, rather than by the compiler's name for it ([Crash stacks](../deep-dives/crash-stacks)).
- A unit too large or too small for its dimension's storage is [NYX0306](../standard-tools/errors#nyx0306), where every
  value of it was `Infinity`, and a dimension declared twice in one module is
  [NYX0113](../standard-tools/errors#nyx0113).

**Fixes**

- A program's own definition, or one it imports, named like a function the prelude exports, such as `ignore`, no
  longer breaks the program: the program calls its own, and the library and the host keep calling theirs.
- A unit literal beside a quotient of literals, as in `10m / 2s / 1s`, takes the quotient's `float`.
- Types that name each other compile quickly, where a group of many took minutes.

# 0.53.0

*27 November 2026*

The editor runs your code as you write it: `dbg` values show at the end of their lines, and live mode re-runs a program
on every save, with its files kept in memory. Parsing is several times faster, types can name each other, and errors
name type variables as hover does. Nothing needs edits, but an error message that showed a type variable as `a` now
shows it as `α`.

**Language**

- Type definitions can name each other, as a syntax tree's node types do: aliases and nominal types whose every cycle
  passes through a tag's payload or a nominal type ([Recursive types](../tour/types#recursive-types)).

**Standard library**

- `filesystem.overlay(body)` runs a block with a `FileSystem` that reads the real files but keeps what the block writes,
  appends and deletes in memory, so nothing reaches the disk ([`filesystem`](../stdlib/filesystem#overlay)).

**Tools**

- A program run from VS Code shows each `dbg`'s value at the end of its line instead of in the terminal: the last value,
  or how many times it was reached and the last, with every value in its hover. The values fade when the file is edited
  and stay on their `dbg`s as lines change, and tests run from the Testing view show theirs too
  ([dbg values](../standard-tools/vs-code-extension#dbg-values)).
- Live mode in VS Code re-runs a program each time you save it, with its output in a **Nanyx Live** channel and its
  `dbg` values inline. Its files are kept in memory and it gets no input. It is on by itself for a program that needs
  only `Console`, `Async` and `FileSystem`, and anything else is turned on from the **Live mode** view in the Nanyx
  sidebar ([Live mode](../standard-tools/vs-code-extension#live-mode)).
- `nanyx run --dbg-to <file>` writes each `dbg` to a file as a line of JSON, and `nanyx test --format json` lists each
  test's `dbg`s. `nanyx run --files-in-memory` runs a program over the real files with its writes kept in memory, from
  a root its host declares with `filesInMemory` ([`nanyx run`](../standard-tools/command-line#nanyx-run),
  [Writing a host](../advanced/hosts#writing-a-host)).
- The official linter's new `redundantTypeName` rule draws the type's name in a pipe such as `people \list.map` faint
  where the piped value's type already finds it, with a fix that removes it
  ([Redundant type name in a pipe](../standard-tools/official-linter#redundant-type-name-in-a-pipe)).
- Errors write the type variables the compiler made up as hover does, `α` and `β`, never as `t1000000001`.
- The editor no longer asks the package index while you type an `::install`; the fix that names the newest version
  asks when it is offered. A package file with an error other than an unknown name no longer reads the package's other
  files, so it isn't checked again each time one of them changes.

**Performance**

- The parser decides from the next token which alternatives can match, instead of trying each one: the standard
  library's files parse about four times faster.
- `nanyx run` and `nanyx test` compile without the debugger's probes, so a program's WebAssembly is about a third of the
  size, and compiling it allocates 40% less.
- A record built from the fields of one that dies there reuses its memory, so a loop that steps a record allocates
  nothing per step ([Memory management](../deep-dives/memory-management#inserting-counts)).

**Fixes**

- `nanyx test` prints and counts a script's errors once, and no longer reports an application's `@entry` as unused.
- A custom pattern that reads or changes a cell of the `memory` block around it is
  [NYX0262](../standard-tools/errors#nyx0262), and a `mut` outside a `memory` block reports only its own error.
- `Instant.fromIsoString` gives `#notIso` for a year or fraction of too many digits, where it crashed.
- `nanyx check`, hover and the editor's hints no longer overflow the stack writing a deeply nested type on Windows.
- Building a value from a type description of a recursive record alias works, where it was an internal error.

# 0.52.1

*27 November 2026*

Loops and literals do less work, and an argument of the wrong type points at the parameter type it was checked
against. Nothing needs edits.

**Tools**

- An argument of the wrong type points at the type the callee writes for that parameter, in its signature, its
  lambda's annotation or the file that declares it ([NYX0201](../standard-tools/errors#nyx0201)).

**Performance**

- A `for` loop over an `Array` walks it by index, with no allocation for each element, where it pulled a sequence
  ([`for` loops](../deep-dives/lazy-sequences#for-loops)).
- A `for` loop in a sequence's block that yields one value each time round is a map, not a `flatMap`, so it makes
  what `seq.map` does ([`yield`](../deep-dives/lazy-sequences#yield)).
- A list literal is parsed in time linear in its length, where a long one took time growing with its square.

# 0.52.0

*27 November 2026*

Testing grows up: a test can expect a crash, use files kept in memory, and wait on tasks, and `nanyx test` can list,
select and report tests as JSON, which the VS Code extension's Testing view builds on. Errors point at the code that
explains them. Three changes may need edits: the old `type a` parameter forms are errors, a custom pattern's arguments
are simple values, and a number with a unit that is a whole number of storage units is an `int`.

**Language**

- `type a` as a parameter and `into: type` are errors ([NYX0282](../standard-tools/errors#nyx0282)), with the fix
  that writes `Type(a)`, as they have been warnings since 0.39.0.
- A custom pattern's arguments are literals, names, and tuples, lists or tags of them, in both its forms. Anything
  else is [NYX0264](../standard-tools/errors#nyx0264), with a fix that binds it with a `def` first
  ([Custom patterns](../advanced/custom-patterns#patterns-with-arguments)).
- A number with a unit that nothing settles is an `int` when it is a whole number of its dimension's storage units, so
  `0.5s == 500ms` checks, and a `float` when it isn't
  ([Numbers with units](../advanced/units-of-measure#numbers-with-units)). A dimension that no declared unit can store
  gets a storage unit made up for it, where it was NYX0299
  ([Dimensions and units](../advanced/units-of-measure#dimensions-and-units)).
- An open record can be spread to update the fields it is known to have, `(...p, x = 2)`
  ([Closed and open records](../tour/records#closed-and-open-records)).
- `context x` can name any context a lambda is given, a parameterised one's instance or one with no members
  ([Naming the instance a lambda is given](../advanced/contexts#naming-the-instance-a-lambda-is-given)).
- A collection literal takes the type expected of it from a lambda's result and a record field's type
  ([Collections](../tour/collections#syntax)).
- A function that writes no type and never returns is inferred to give back `undefined`
  ([Top and bottom types](../tour/types#top-and-bottom-types)), and one that loops over its parameter requires
  `Iterable` of it instead of taking a list.

**Standard library**

- `filesystem.inMemory(files, body)` runs a block with a `FileSystem` that keeps its files in memory, for tests
  ([`filesystem`](../stdlib/filesystem)).

**Tools**

- `@test(#crashes)` and `@test(#crashes("text"))` pass only if the test crashes, and every test now has `Async`
  ([`@test`](../tour/attributes#test)).
- `nanyx test --list`, `--test`, `--module` and `--format json` list and select tests and report them for a tool to
  read; the VS Code extension shows them in its Testing view
  ([`nanyx test`](../standard-tools/command-line#nanyx-test), [VS Code extension](../standard-tools/vs-code-extension#testing)).
- A test package holds only another package's tests, and a test file is checked, run and tested as part of its package
  ([Test packages](../tour/packages#test-packages)).
- A crash's report names its column, as `src/geometry.nyx:14:5`
  ([Crash stacks](../deep-dives/crash-stacks#the-crash-report)).
- Errors point at the code that explains them: the CLI shows each related location with its source, the arms before
  an odd one say what they give, and a mismatch against an annotation points at the type written there. A non-tag
  value against a union names the whole union, and a nominal type's mismatch outside its module says how to make one.
- Hover on a lambda says what it captures; the info view describes types and the def a call calls
  ([VS Code extension](../standard-tools/vs-code-extension#info-view)).

**Fixes**

- A test can load a fake of a context with `use` and call the code it tests; an imported module's private def that
  requires a context the module keeps to itself compiles.
- A test build's crash stack keeps the frames of the test's own module.
- A `use` of a context with no members, `use Tx(())`, compiles.
- On Windows, writing a file where a directory is gives `#isDirectory`, as elsewhere.
- Quick fixes pair with the right diagnostic after an import with errors.
- `nanyx check` no longer lists the made-up `__inScope_` defs, and the linters `repeatedPulls` and
  `unusedPrivateDefinitions` miss fewer cases.

# 0.51.0

*27 November 2026*

A type error in a module you import no longer stops the run or your tests, and generic code compares and orders values
with their own `==` and `compare`, in local functions too. Many errors say more plainly what is wrong, and point at the
code that is. Two changes may need edits: `unit` is no longer a type name, and `foldWhile`'s step returns `#some(next)`
to go on.

**Language**

- A type or name error in a module the program imports is deferred, as one in the file being run is: `nanyx run` runs
  up to the call that reaches it and stops there, naming the file and line in that module, and `nanyx test` fails only
  the tests that reach it. `nanyx check` and release builds still refuse it, and a syntax error still stops the build
  ([Deferred errors](../tour/error-handling#deferred-errors)).
- The type of `()` is written `()`. `unit` and `Unit` are no longer type names: writing one is
  [NYX0114](../standard-tools/errors#nyx0114), with a fix that writes `()`.
- An operator on a value of a type variable reads its member only through the prelude's contexts: `+` in a function
  that requires only a context of your own with a `+` member is missing `Add(a)`, and a module's own `context Add`
  doesn't take the operator over. Call your own context's member by name
  ([Operators find their context](../advanced/contexts#operators-find-their-context)).
- A tuple or a list of a type with its own `compare` is ordered through it, position by position
  ([Ord(a)](../advanced/contexts#orda)).
- A module block's pattern that isn't exported is local to the block
  ([Sharing patterns](../advanced/custom-patterns#sharing-patterns)), and `export def` in a function's block is a
  syntax error, as `export pattern` there is.

**Standard library**

- Every `foldWhile` takes a step that returns `#some(next)` to go on. Anything else it returns stops the fold and is
  the result, so a step's own tags, such as `#tooBig(x)`, come straight out ([`list.foldWhile`](../stdlib/prelude-lists#listfoldwhile)).

**Tools**

- A call with the wrong number of arguments is [NYX0304](../standard-tools/errors#nyx0304): "'f' takes 2 arguments,
  but this call gives 1". Calling a value that isn't a function is [NYX0305](../standard-tools/errors#nyx0305): "'x'
  is an int, not a function". A lambda whose type gives it one parameter where it takes several says where the
  parentheses most likely belong.
- A match arm, `if` branch or list item whose type differs from those before it is reported at itself, and a record
  field's errors at its name or value.
- A type mismatch names the made-up type variables `a`, `b` and `r`, and an inferred context variable is `κ`
  ([Type inference and annotations](../tour/type-inference-and-annotations)). An associated type a type uses is
  written as a variable bound in its context, as in `[Iter(c, elem = a)] c, a -> a`.
- An exponent without a fraction, `1e5`, is reported at the literal, with `1.0e5` suggested.
- Hover, the info view, the outline and completion write a custom pattern as declared, not as its generated def.
- The info view shows a line's messages in full, with their fixes, and the expression at the cursor or the selection
  with its type ([VS Code extension](../standard-tools/vs-code-extension#info-view)).
- When the formatter breaks a one-line def's body onto lines of its own, the def's trailing comment stays on its first
  line ([Formatter](../standard-tools/formatter)).
- A script whose pinned packages are all in the cache runs without reading the package index, so it runs offline
  ([Single-file scripts](../getting-started/files-and-projects#single-file-scripts)).

**Fixes**

- A local function that writes no type and compares or orders values of its own type variable, or a structure of
  them, uses a type's own `==` or `compare`, as a top-level function does; before, it compared by structure. A function
  that writes no type and orders a structure of its variables, as `[a] < [b]`, does so too.
- A local function can call another local function that requires a context, such as `eq: [Eq(a)]`, at a type
  variable of its own, and so can a lambda inside it; before, these failed with NYX0301
  ([Context calls](../deep-dives/context-calls)).
- A function that requires `Eq` of an open union is passed the same `==` the operator uses.
- `dbg` writes a derived measure with its dimension in brackets, `(Distance / Time)(1.0)`.
- A failing `assert` shows the right text in a file with CRLF line endings.

# 0.50.0

*27 November 2026*

A test can now use the file system and the environment, with `@test(#io)`, and a program can define a name its host
uses inside.

**Language**

- `@test(#io)` runs a test with the console host's real `Console`, `Env` and `FileSystem`, in the package's directory,
  with the environment's variables. What it prints is still kept ([`@test`](../tour/attributes#test)).

**Tools**

- [NYX0312](../standard-tools/errors#nyx0312) suggests `@test(#io)` when a test lacks only contexts that `#io`
  provides, and an editor offers to mark the test. `nanyx test` marks a `#io` test with `(io)`.

**Fixes**

- A program may define a def with the same name as one its host, or a library it depends on, selects from one of its
  own imports, such as `within` or `stateAt`, which the console host selects from `nanyx.wasi`. Each keeps its own
  definition; before, one took the other's place, or compiling stopped with NYX0301
  ([Compilation](../deep-dives/compilation)).

# 0.49.1

*27 November 2026*

Fixes for 0.49.0: `nanyx test` runs the tests of an app, not only of a library, and errors name their files as a
crash's stack does.

**Fixes**

- `nanyx test` compiles a program's modules with their own host's prelude, so a console app that calls `args()` or uses
  `FileSystem`, or an HTTP-host app that names `Request`, runs its tests. In 0.49.0 such a module didn't compile in the
  test build, and no test ran ([Test builds](../deep-dives/test-builds)).
- A failed `assert`, and an error deferred to run time, name their file as a crash's place does: by its name in a
  script, and from the package's root in a package, not by its full path.
- A deferred error at a unit literal, as in `def t: Time(int) = 2cm`, stops the program where it's reached, rather than
  running on with the literal as written.

# 0.49.0

*26 November 2026*

Testing arrives: `@test`, test files, and `nanyx test`, which runs each test in an instance of its own under a test host
the compiler ships. Measures print in units a reader expects, a custom pattern can be local to a block, and a loop with
`try` or `return` in it runs in constant stack.

**Language**

- A def marked `@test` is a test: a block that checks what it is about with `assert`. Only another test may refer to a
  test, and a test may require only the contexts the test host provides, `Console` and `Random`
  ([NYX0310](../standard-tools/errors#nyx0310), [NYX0311](../standard-tools/errors#nyx0311),
  [NYX0312](../standard-tools/errors#nyx0312); [`@test`](../tour/attributes#test)).
- A [custom pattern](../advanced/custom-patterns#where-a-pattern-is-declared) can be declared in a function's block,
  where it is local to the block as a local def is, and in a module block, which can export it.
- **Changed:** a `for` loop whose body uses `try` or `return` runs in constant stack, however long its list. A builder's
  `for` member gives its body each item alone, and the body gives back `#__nextItem` to go on to the next, where it
  called a `next` closure before: a builder that defines `for` changes its type to
  `[d] (list(x), ([d] x -> #__nextItem | #some(y) | s), ([d] () -> #some(y) | s)) -> #some(y) | s`
  ([Keywords in loops](../advanced/workflows#keywords-in-loops)).
- **Changed:** a dimension's values are stored in its default storage unit, the largest declared unit every unit of the
  dimension is a whole number of, and `@baseUnit` now marks only the unit its values are written in. `@storageUnit`
  sets the storage unit by hand. A dimension with no such unit is `NYX0299`, and a
  unit that is no whole number of it [NYX0300](../standard-tools/errors#nyx0300)
  ([Units of measure](../advanced/units-of-measure#dimensions-and-units)).
- **Changed:** a measure prints as a reader expects ([Printing](../advanced/units-of-measure#printing)):
  - zero in the default display unit, as `0m` or `0s`;
  - a `float` in the largest unit it is at least 1 of, `1.5m` rather than `1500mm`;
  - a derived dimension's value in its parts' default display units, `1.0m/s`.

**Standard library**

- `array.foldBack` and `Slice.foldBack` fold from the last element without copying. Every collection has `foldWhile`,
  a fold whose step returns `#continue(acc)` or `#stop(acc)`, which stops at the first `#stop` and so also ends on an
  endless sequence ([prelude-lists](../stdlib/prelude-lists)).

**Tools**

- `nanyx test` runs the tests of a package, or of a script ([`nanyx test`](../standard-tools/command-line#nanyx-test)):
  - each test runs in an instance of its own and is reported as PASS or FAIL;
  - a failing test shows why it failed, with the stack, and what it printed;
  - it takes `--filter`, `--seed` and `--timeout`;
  - an error in a module with tests stops the build for now
    ([#2967](https://github.com/nanyx-lang/nanyx/issues/2967)).
- A package's manifest selects test files with `tests`. A test build compiles them with the sources, and every other
  build leaves them out ([Test files](../tour/packages#test-files)).
- The compiler ships a test host, `nanyx.test.host`, which runs one test of a test build with a `Console` whose output
  goes to the runner and a seeded `Random` ([The test host](../advanced/hosts#the-test-host)).
- In the editor, go to definition, find references and Rename Symbol work on a dimension and on a unit, `km` in `2km`.
  Renaming a unit renames every number written with it ([VS Code extension](../standard-tools/vs-code-extension)).

**Fixes**

- A module block's `import` of another block stays in the block: the file's top level can no longer use what it
  imports ([NYX0110](../standard-tools/errors#nyx0110)).
- In a file that declares a module, a block's definitions can be named with the block's short name, `coins.penny`, and
  an aliased block import, `import coins as c`, works in `c.penny`.

# 0.48.0

*26 November 2026*

`assert`, the first piece of testing, and a crash's report handed to the runtime as data. The playground compiles in
the background and underlines mistakes as you type, and a component's own export may wait.

**Language**

- `assert(condition)` crashes when its condition is false, with the `assert` as written and the values in it, each side
  of a comparison and each name it reads, printed as `dbg` prints them. It needs no context, takes no message, and
  checks in release builds too ([assert](../stdlib/console#assert)).
- `match a, b` can give one pattern for all the values, as `match (a, b)` can: `| _ -> …` matches them all, and
  `| t -> …` binds their tuple ([Tuples](../tour/pattern-matching#tuples)).

**Tools**

- The [playground](../standard-tools/playground) compiles in a worker, so the page keeps responding while the compiler
  loads and while a program compiles. It underlines mistakes as you type, with the error's code and message on hover,
  and its **WebAssembly** button shows the WebAssembly text a program compiles to.
- A missing context is named with its type arguments, `Missing context 'Ord(a)'`, in the headline as in the message
  ([NYX0205](../standard-tools/errors#nyx0205)).
- A served program's request that crashes is logged with the file and line of the program's code it crashed at, and
  its message ([Crash stacks](../deep-dives/crash-stacks#the-crash-report)).

**Fixes**

- A `@component` export whose type requires `Async` builds, as an `async func` in its WIT, and may wait: it returns to
  the host while it waits and gives its result when it is done. It failed to build
  ([Components](../deep-dives/components#exports-that-wait)).
- A context a module declares itself, with the name and members of one the host provides, as
  `context Random = (bits: () -> int)`, is no longer taken to be available because the host's are: a call that needs
  it reports it missing.

# 0.47.0

*26 November 2026*

Two checks are stricter, a program built as a component no longer blocks while its tasks wait on the host, and error
messages say more about what they found.

**Language**

- **Changed:** a match arm for a tag that a value of a single tag doesn't have is an error, as one for a tag a union
  doesn't have already was. With `def simple = #nil`, `match simple | #some(x) -> …` no longer compiles
  ([NYX0201](../standard-tools/errors#nyx0201)).
- **Changed:** contexts written in front of a bare type variable, as in `(val: [ToString(a)] a)`, are an error: write
  them on the function that requires them ([NYX0253](../standard-tools/errors#nyx0253)).

**Tools**

- A syntax error's headline names the token it found, ``Syntax error '`]`'``, and its message says what was expected
  ([NYX0001](../standard-tools/errors#nyx0001)).
- When an entry point doesn't fit its host, the type it was found to have includes the contexts it requires, as
  `[Console, Env] () -> ()` ([NYX0237](../standard-tools/errors#nyx0237)).

**Performance**

- A program built as a component exports `run` and an HTTP handler's `handle` with the callback ABI, so while every
  task waits on the host, the instance returns to the host rather than blocking, and the host can cancel `run`
  ([Components](../deep-dives/components#running-with-the-callback-abi)).

# 0.46.0

*26 November 2026*

Dimensions written without their storage are easier to use together, a chain of pipes checks in time that grows with
its length, and a program built as a component cancels its waits on the host and lets other tasks run while it writes a
request.

**Language**

- **Changed:** the dimensions a function is passed written without their storage share one storage, so
  `def speed: Distance, Time -> _ = { d, t -> d / t }` compiles. A dimension in a result written without its storage is
  of whatever storage the body makes it, so `list(Time) -> Time` does too. A call that passes differently stored values
  to such a signature, as `overlap(1s, 2.0s)` against `Time, Time -> bool`, no longer compiles: write
  `Time(a), Time(b)` to take two ([Units of measure](../advanced/units-of-measure#dimensions-in-types)).

**Tools**

- Error messages write a context's associated types as a signature does, `[Iter(c, elem = string)]`, rather than
  positionally, `[Iter(c, string)]` ([Associated types](../advanced/contexts#associated-types)).

**Performance**

- A chain of pipes is checked in time that grows with its length: each stage's value is inferred once. A chain of 14
  took up to a minute.
- In a program built as a component, sending a request's body, and an HTTP handler's reading of its request, let the
  program's other tasks run while the host takes them
  ([Components](../deep-dives/components#waiting-while-other-tasks-run)).

**Fixes**

- In a program built as a component, a request or a sleep whose task is cancelled, as a `race`'s loser is, stops then,
  rather than when it would have finished ([Cancelling](../advanced/async#cancelling)).
- A def whose annotation leaves its result to inference, `-> _`, and returns a type of a context's associated type, as
  `Distance(a), Time(a) -> _` over `d / t` does, gives each call that type at the call's own types: the quotient
  printed `()cm/s` ([Units of measure](../advanced/units-of-measure#derived-dimensions)).
- A derived dimension whose parts are stored as their storage's fraction, as in
  `Distance(Num(a).fraction) / Time(Num(a).fraction)`, is no longer refused as two storages, and
  [NYX0295](../standard-tools/errors#nyx0295) writes a storage as it is written rather than as a number.
- A call to a def that failed to check no longer also reports the contexts the def requires as missing, and hover no
  longer writes them over the def's broken type.

# 0.45.0

*26 November 2026*

The packages the compiler ships are now resolved and locked through the package index like any other package, and
two programs that failed to compile now do: generic functions called at many types, and `memory` blocks under
`nanyx wasm` and in the playground.

**Tools**

- **Breaking:** `nanyx build --locked` refuses a lockfile written before this release, since it doesn't lock the
  packages the compiler ships. Run `nanyx pull` once to add them
  ([nanyx pull](../standard-tools/command-line#nanyx-pull)).
- The packages the compiler ships are locked with their SHA-256s, as any package from the index is, and an app's
  lockfile lists its host and the shipped packages it uses. A shipped library may be named at any version the index
  has. A shipped host builds only with the compiler it ships with. `NYX0029` now applies only to linters
  ([Packages](../tour/packages), [Shipped packages](../deep-dives/shipped-packages)).
- The playground's Examples menu also lists the programs in the repository's `examples` directory, the Nim game among
  them. One the playground can't run opens read-only, saying why ([Playground](../standard-tools/playground#examples)).

**Fixes**

- A generic function called at more types than the backend specialises it at, 64, no longer fails with `NYX0301`.
  Past that, it is compiled once more with its type arguments' values boxed, so a definition that calls itself at ever
  bigger types also compiles ([Memory management](../deep-dives/memory-management#core-ir)).
- A `memory` block, `random.seeded`'s among them, no longer fails with `NYX0302` when compiled by `nanyx wasm` or in
  the playground ([Memory management](../deep-dives/memory-management#regions)).

# 0.44.1

*26 November 2026*

A fix for publishing a package from its own CI, which 0.44.0 meant to allow, and hover for the built-in types.

**Tools**

- `nanyx publish` runs from a package's own GitHub Actions workflow with its `GITHUB_TOKEN` and
  `permissions: contents: write`. 0.44.0 refused it, because GitHub says such a token's account can't push, though the
  token can create releases. A token that really can't release is refused when the release is created, with nothing
  left behind ([nanyx publish](../standard-tools/command-line#nanyx-publish)).
- Hovering a built-in type's name, such as `int`, `I64`, `char` or `List`, says what the type is and gives its other
  name: `int` is another name for `I64`, and `List` is `list`
  ([VS Code extension](../standard-tools/vs-code-extension)).

# 0.44.0

*26 November 2026*

A release about instants, packages and fixes that nanyx.json needed. `Instant` has `-` and `+`, a package packs to the
same bytes on any machine and can publish from its own CI, and the compiler starts treating the packages it ships as
index packages. It also fixes two bugs with maps that broke nanyx.json.

**Standard library**

- `Instant` has `-` and `+`: `now() - start` is the `Time(int)` between two instants, and `now() + 5s` an `Instant`.
  `Instant.shift` moves an instant by a time that may be negative, `now() \shift(-5s)`, and `Instant.toUnixTime` is its
  time since 1970, so `now() \toUnixTime // 1ms` is a number of milliseconds for an API that wants one
  ([Instant](../advanced/units-of-measure#instant)).

**Tools**

- A manifest's `nanyx` can name one compiler only, `nanyx = "=0.44.0"`, as the shipped hosts and `nanyx.wasi` now do,
  since they use the compiler's internals. A package for another compiler is
  [NYX0052](../standard-tools/errors#nyx0052), which names both versions.
- A `.nyxpkg` packs to the same bytes on any machine, so a release's asset can be rebuilt from its tag and checked
  against the package index's SHA-256 ([Package index](../deep-dives/package-index)).
- `nanyx publish` works from a package's own GitHub Actions workflow, with its `GITHUB_TOKEN` and
  `permissions: contents: write`, once the package is registered
  ([nanyx publish](../standard-tools/command-line#nanyx-publish)).
- The compiler seeds the package cache, and a local index beside it, with the packages it ships, the first step to
  resolving them as index packages. A shipped package whose SHA-256 differs from the index's is
  [NYX0303](../standard-tools/errors#nyx0303).

**Fixes**

- A map or a set read from a record's field through its type description, or built into one, keeps its keys. Before,
  they came out as garbage or the program trapped.
- A map literal whose values are different tags, `["k" => #s("a"), "v" => #n(1.0)]`, is a map of their union rather than
  a mismatch.
- An operator attached to a type is called when the other operand is a measured value, as `s + 3s` with
  `` Stamp.`+`: Stamp, Time(int) -> Stamp ``.
- A generic function can be specialised at up to 64 sets of type arguments, up from 32, so a program that maps or
  reverses lists of many element types no longer fails with NYX0301.

# 0.43.0

*26 November 2026*

A release that finishes units of measure and starts making the shipped packages ordinary index packages. A derived
dimension has units of its own, hovering a dimension lists its units, a script installs a package with `::install`,
and this release publishes the packages the compiler ships to the package index. One change breaks code: it is marked
below.

**Language**

- A derived dimension declares units of its own from its parts' units, `unit kmh: Speed = 1km / 1hr`. A literal such as
  `90.0kmh` is a value of it, and a value prints in the largest of its units it is a whole number of, as `90kmh` or
  `25mps` ([Units of a derived dimension](../advanced/units-of-measure#units-of-a-derived-dimension)). A unit worth
  nothing, such as `1m / 0s`, is [NYX0298](../standard-tools/errors#nyx0298), and so is a plain unit defined as `0ms`,
  which was accepted before.
- A script names a package it uses with `::install`, which takes the same words `::dependency` did: a package, then a
  version or a directory. **This breaks code** that writes `::dependency`, which is now an unknown directive,
  [NYX0009](../standard-tools/errors#nyx0009): write `::install nanyx.fs`
  ([Files and projects](../getting-started/files-and-projects)).

**Tools**

- Hovering a dimension, plain or derived, shows its units, smallest to largest with the base unit marked, and a
  literal to write a value with. A measured value's hover ends with the same list, and hovering a unit shows its
  declaration and its size in base units ([VS Code extension](../standard-tools/vs-code-extension)).
- Each compiler release carries the packages it ships, as `<name>-<version>.nyxpkg`, and the package index records them
  as it does any package's release ([Package index](../deep-dives/package-index)).
- `nanyx check` and `nanyx pack` work on a host, or a host library, on its own.

**Fixes**

- A derived dimension with a part that is no dimension, in a signature, is reported once, as
  [NYX0296](../standard-tools/errors#nyx0296).
- A measured `float` within a millionth of a millionth of a whole number of a unit prints as that whole number, so
  `90.0kmh + 10.0mps` prints `35mps`.

# 0.42.0

*26 November 2026*

A release that finishes the first round of units of measure. Dimensions multiply and divide, the prelude has `Instant`
for a point in time with ISO 8601 dates, and units have a page of their own,
[Units of measure](../advanced/units-of-measure). Type checking is faster, most of all in a module with a type error.
Two changes break code: they are marked below.

**Language**

- Dimensions multiply and divide: `Length(float) / Time(float)` is a type, `*` and `/` of measured values give it, and
  `dimension Speed = Length / Time` names it. A derived dimension's parts stored differently is
  [NYX0295](../standard-tools/errors#nyx0295), a part that is no dimension [NYX0296](../standard-tools/errors#nyx0296),
  and a unit declared for a derived dimension [NYX0297](../standard-tools/errors#nyx0297)
  ([Units of measure](../advanced/units-of-measure)).
- A doc comment on a `dimension` or a `unit` documents it, and the standard library's reference lists them.

**Standard library**

- The prelude declares `Instant`, a point in time. `since`, `plus`, `minus` and `epoch` move and measure it, with no
  operators. `toIsoString`, which is its `toString`, `toIsoDate` and `fromIsoString` write it as ISO 8601 and read it
  back ([prelude-instant](../stdlib/prelude-instant)).
- `now()` gives an `Instant` and `ticks()` a `Time(int)`. **This breaks code** that used either as a number of
  milliseconds, or that writes a `Clock` whose `now` gives an `int`: write `now() \since(start)` for a duration,
  and compare times with units, `ticks() - start >= 50ms` ([clock](../stdlib/clock)).
- An HTTP request's `timeout` is a `Time(int)`, `30s` by default. **This breaks code** that sets it to a number of
  milliseconds: write `timeout = 10s`.

**Performance**

- The type checker no longer solves every def again from the start after a constraint it set aside, as in the prelude,
  or after a type error. Checking the standard library takes about a third less time, and a module with an error
  checks in time in proportion to its length.

**Fixes**

- A division passed straight to a function, `println(7 / 2)` or `println(1s / 1ms)`, no longer reports a missing
  `ToString`.
- An arithmetic operator on a type that has none says so, and names what the type attaches for its operands instead:
  `now() - start` points to `since`, and `now() + 5s` to `plus` and `minus`. Before, it was a mismatch with `int`.
- Dividing a `float` storage by an `int` one, `1.5s / 1ms`, reports the storages' mismatch only.
- A number with no unit passed for a generic measured value is reported once.
- A program runs on a thread with room for its own stack limit, so a program that recurses too deep stops with the
  "ran out of stack" error on Windows too, rather than ending the process.
- The runtime hosts' `sleep` never wakes before the time it is given.

# 0.41.0

*25 November 2026*

A release about units of measure. A number can carry a unit, `500ms`, the type checker keeps a dimension's units
apart, and arithmetic and printing know them. The prelude declares `Time`, and `sleep` takes one. It also fixes a
regression in 0.40.0 with imported generic types. One change breaks code: it is marked below.

**Language**

- `dimension` and `unit` declarations are checked. A dimension is a type, `Time(int)`, stored as the number it is
  generic in, and a unit is a scale of its dimension's base unit, worked out exactly. A unit that can't be one is an
  error, from [NYX0286](../standard-tools/errors#nyx0286) to [NYX0291](../standard-tools/errors#nyx0291)
  ([Units and dimensions](../work-in-progress/units-and-dimensions)).
- A number with a unit, `500ms` or `0.5s`, is a value of the unit's dimension, stored as its number of base units.
  It must be a whole number of them in an integer storage, and a number with no unit is never a measured value.
- A signature that names a dimension, `Time, Time -> bool`, gives each storage it leaves out a type variable of its
  own that requires `Num`. A storage that no parameter fixes is [NYX0293](../standard-tools/errors#nyx0293), and a
  storage written for a dimension that fixes its own is [NYX0294](../standard-tools/errors#nyx0294).
- `+`, `-` and `%` take two values of one dimension, `*` scales one by a number, and `/` and `//` of two values of one
  dimension give a plain number. Two dimensions in one sum, or a product of two dimensions, is a type mismatch that
  names them.
- A measured value has a `toString`, which writes it in the largest unit it is a whole number of: `120s` prints as
  `2min`, and zero as `0ns`.
- A `char`'s type description is `#char` ([Inspecting a type](../tour/functions#inspecting-a-type)).

**Standard library**

- The prelude declares `dimension Time` with the units `ns`, `us`, `ms`, `s`, `min`, `hr` and `d`, seen by every
  module on every host. A module's own `Time` or unit of the same name is the one its names mean
  ([prelude: time](../stdlib/prelude-time)).
- `sleep` takes a `Time(int)`: `sleep(500ms)`, `sleep(0.5s)`. A host waits for the time's whole milliseconds, rounded
  up. **This breaks code** that calls `sleep` with a number of milliseconds, or that writes a `Clock` whose `sleep`
  takes an `int`: write `sleep(500ms)` ([clock](../stdlib/clock)).
- `char` has `isAsciiUppercase`, `isAsciiLowercase`, `isAsciiAlphanumeric`, `uppercase` and `lowercase`
  ([prelude-chars](../stdlib/prelude-chars)).

**Fixes**

- An imported generic type whose `==` is inferred to require `Eq`, such as one that compares its members with
  `list.contains`, can be compared again where its values are made without a written type; 0.40.0 rejected these with
  a type mismatch. A generic record type's constructor makes a value of each type it is given, so `Box(v = 1)` and
  `Box(v = "x")` no longer clash.
- A local function that declares `[Eq(t)]`, `[Ord(t)]` or `[Hash(t)]` can be called with a built-in type such as
  `int`, `string` or a list; before, it was a backend error.
- A tag that isn't one of a union's tags is reported with the union's tags listed, and the closest suggested.
- An `if` with no `else` whose `then` branch gives a value says that it has no `else`, and so gives `()`.

# 0.40.0

*25 November 2026*

A release about numbers, characters and maps. `/` gives a fraction and a new `//` divides and rounds down, a `char`
type holds one Unicode scalar value, and maps and sets are hash tries, much faster than before. The shipped packages
take new names, with every host named `<name>.host`. Five changes break code: they are marked below.

**Language**

- `/` divides with a fraction on every number type, so `7 / 2` is `3.5`, and `//` divides and rounds down. `%` is
  floored to match, so `-7 % 2` is `1`. `Num` has a `fraction` type, which its `/` gives. **This breaks code** that
  divides ints and expects an int: write `//` ([Operators](../tour/operators#arithmetic-and-comparison),
  [Sized numbers](../advanced/sized-numbers#division)). A negative power of a type whose fraction is another type is
  [NYX0292](../standard-tools/errors#nyx0292).
- `char` is one Unicode scalar value. A string literal is a `char` where a `char` is expected, and one that isn't
  exactly one scalar value there is [NYX0284](../standard-tools/errors#nyx0284) ([Types](../tour/types#characters)).
- A record pattern can name some fields alone and rename others, as in `(x, y = b)`
  ([Pattern matching](../tour/pattern-matching#records)).
- A manifest's `package` can give `nanyx = "0.40"`, the oldest compiler the package builds with, which `nanyx new`
  writes and `nanyx publish` requires. An older compiler reports [NYX0052](../standard-tools/errors#nyx0052)
  ([Packages](../tour/packages#package-manifests)).
- A number with a unit straight after it, `500ms`, is read as one literal, and `dimension` and `unit` declarations are
  parsed, the first step of units of measure. A letter straight after a hexadecimal, octal or binary number is an
  error.

**Standard library**

- The shipped packages are renamed: `nanyx.console.core` is `nanyx.cli`, the console host `nanyx.console` is
  `nanyx.cli.host`, `nanyx.http.core` is `nanyx.http`, the HTTP host `nanyx.http` is `nanyx.http.host`, and
  `nanyx.playground` is `nanyx.playground.host`. **This breaks code** that names one by its old name, which is
  [NYX0054](../standard-tools/errors#nyx0054) and gives the new one ([Hosts](../advanced/hosts)).
- `nanyx.regex` is no longer shipped: it is a package of its own in the package index.
- `char` has `toInt`, `fromInt`, `toString`, `isDigit`, `isAsciiLetter` and `isWhitespace`, `string.chars` gives a
  `list(char)`, and `string.fromChars` joins one back. **This breaks code** that used `string.chars` as a list of
  strings ([prelude-chars](../stdlib/prelude-chars)).
- Maps and sets give their entries in the order of their keys' hashes, which is unspecified, rather than the order
  they were added, and `json.print` and `json.encode` write an object's keys in that order too. **This breaks code**
  that relied on insertion order: sort for an order of your own
  ([Collections](../tour/collections#common-collection-abstractions)). A map or a set can now be a key, or an element
  of a set.
- `Array` has `list`'s core collection functions, among them `filter`, `filterMap`, `select`, `find`, `any`, `all`,
  `sort`, `sortBy`, `take`, `skip`, `zip` and `scan`, none of which builds a list on the way ([array](../stdlib/array)).
- `string.build` builds a string from the pieces a block emits, in one growing buffer ([text](../stdlib/text)).
- `int` and each sized integer type have `maxValue` and `minValue`
  ([Sized numbers](../advanced/sized-numbers#overflow)).
- `math.mod` is gone, since `%` is now floored. **This breaks code** that calls it: write `%`.
- `float.pow` of an exponent that isn't a whole number is within a unit in the last place of the exact power.

**Tools**

- Hover, go to definition, references, rename and Info View show a call last in a scope def as the call written,
  rather than by a generated name.
- Info View names a protected or private context, with its link.
- The formatter writes a def's tuple value without brackets, `def x, y = 1, 2`.
- `nanyx stdlib-docs` reports a pinned package that doesn't compile, where it crashed.

**Performance**

- A map's lookup, insert and remove take time in proportion to the log of its size: building a 100,000-key map and
  reading it back takes about 1.3 s, from 91 s. A `for` loop over a map or a set walks it in place and allocates
  nothing.
- Reading a decimal of up to 19 digits as a float uses Eisel–Lemire, without big numbers.
- The compiler runs with server garbage collection, and stops inlining a function once its body is settled.
- A def of thousands of calls that pass lambdas, or of thousands of `start!`s, is type checked in linear time.
- A lambda is specialised on the context members its function knows, so `list.sum` and the other folds call them
  directly, and a function called through a function value borrows its context members.
- A task's memory is freed when it finishes, and a def that starts a task and calls itself last runs as a loop, as
  does a scope def that writes no type.

**Fixes**

- A `for` over a map or a set in a builder, whose body uses `try` or `return`, compiles and runs.
- Each item of a list literal is checked against a known expected element type, so two lambdas giving different tags
  of the expected union fit.
- A lambda that calls an unannotated def that waits waits too, and a def in a cycle with it sees the contexts it
  requires.
- A lambda finds the instance it is given inside a `use` of the same context at another type.
- Comparing maps whose types hold a type variable nothing solves, or maps in a trie, compares their entries.
- A task's function that holds a `memory` block's value is caught however the task is started.
- A script's statements no longer share type variables, which gave a spurious NYX0233.
- A def that starts a task without naming `start` is reported at the call, with a span.
- A lambda that `yield`s given to a builder is NYX0201 at its `yield`, saying to write `emit`.
- A keyword call such as `start!` that calls a local named `start` is reported at the keyword, naming the local.
- A unit argument's work is done inside a call through a function value, where it could be lost across a wait.

# 0.39.0

*24 November 2026*

A release about building collections and type arguments. The collection builders take a function that pushes each
value with `emit`, through a new `Emit` context, so `list.select` and the others allocate a cell per value and no more.
A parameter that takes a type is written `Type(a)`. It also fixes a run of contexts given by `use`, and makes writing
floats as text much faster. One change breaks code: it is marked below.

**Language**

- A parameter that takes a type is written with its type, `Type(a)`, as in `def parse: [Decode(a)] (string, into:
  Type(a)) -> a`; a named one written `into: Type(into)` makes `into` a type variable of the signature. Calls don't
  change. The old forms, `type a` and `into: type`, still compile, with warning
  [NYX0282](../standard-tools/errors#nyx0282) and a quick fix ([Functions](../tour/functions#type-arguments)).
- A def whose value calls a function needing a context of a type only a later use would fix is
  [NYX0283](../standard-tools/errors#nyx0283) at the def, which says to write its type or pass a type argument.
  Before, it was NYX0205 at the call, or a crash in the backend inside a function
  ([Type inference](../tour/type-inference-and-annotations#target-typing)).
- `???` has type `undefined`, and `undefined` agrees with any type expected of it, so `[crash("no")]` is a `list(int)`
  where one is expected, and using a value of type `undefined` reports no further errors
  ([Types](../tour/types#top-and-bottom-types)).
- A lambda that a `use` gives a context's member is inferred where the `use` is, so the contexts it needs besides the
  member's own are required by the def around it, and `use Emit(emit = ...)` without its type compiles where the def
  settles it ([Associated types](../advanced/contexts#associated-types)).
- A destructuring def, `def (a, b) = pair`, can be written in a `module` block, and exported from it.

**Standard library**

- The prelude has `Emit(a) = (emit: a -> ())`. `list.build`, `list.select` and the `build` and `select` of `array`,
  `MArray`, `MList`, `set`, `map`, `Slice`, `Queue` and `Stack` take a function that requires `Emit` and calls
  `emit(x)` for each value, and add each value as it is emitted. `list.select` over 300,000 elements makes 750,000
  allocations, from 3,150,000. **This breaks code** that gives one of them a block that `yield`s: write `emit` for
  `yield` ([Building a collection](../advanced/sequences-and-queries#building-a-collection)).

**Tools**

- The official linter's `resultOnlyTypeVariable` rule warns about a function whose result has a type variable that a
  context it requires names, but that no parameter fixes
  ([Official linter](../standard-tools/official-linter#type-variable-only-in-the-result)).
- A runtime function's exception is reported with its type and stack.

**Performance**

- Writing a float as text takes about a tenth of the time it did, and a whole-number float is written from its integer.
- A `match` on a tag union reads the tag once, and not at all for a union with no payloads.
- A `memory` block whose cells are all locals allocates no region.
- `MArray.at` and `MArray.set` no longer count the array twice.
- A function of thousands of locals compiles in linear time in a debug build, where 8,000 ran out of memory, and a
  long chain of statements in one block is lowered in linear time.

**Fixes**

- A range nested in a range's bound runs, where it was NYX0301.
- A list literal of one spread is a literal: `[...s]` of a set is a list of its elements, `[...r]` of a record is
  NYX0258, and the formatter keeps `[...xs]` as written.
- A function that waits no longer frees a value an argument still needs, which `--check-memory` caught in
  `nanyx.regex`.
- A value that failed to check, or a `???`, no longer gives a second error, NYX0202, at the def.

# 0.38.0

*24 November 2026*

A release about concurrency. Programs can start tasks with `start!`, wait for them with `await`, race them and cancel
them, and a request or a `sleep` lets the program's other tasks run, on the console and HTTP hosts and in the
playground. It also brings constructor patterns, a pipe shorthand for lambdas, short-circuiting `and` and `or`, and a
run of faster type checking. Four changes break code: they are marked below.

**Language**

- Tasks: `start! e` runs `e` at the same time as the code that started it and gives back a `Task`, and `await(t)` waits
  for its result. A def that starts tasks waits for all of them before it returns, and `concurrent({ ... })` makes a
  smaller scope. A task can't leave the def that started it (NYX0233), or hold a `memory` block's cells or references
  (NYX0279) ([Async](../advanced/async#tasks)).
- `race` runs functions as tasks, gives back the first result and cancels the rest. In a cancelled task a request or a
  file's function gives `#cancelled`, and a `sleep` returns at once. **This breaks code** that matches every case of
  `HttpError` or `FsError`: add a `#cancelled` arm ([Async](../advanced/async#racing)).
- `start`, `await`, `race` and `concurrent` belong to `Async`: a def attached to a context is in scope by its bare name
  wherever the context is. **This breaks code** that imports them, as `import nanyx/async as (start, await)`, which is
  now NYX0104 ([Attached definitions](../advanced/attached-definitions)).
- Functions that need different contexts can share a list or an `if`'s branches, so `race([{ #some(http.get(url)) },
  { sleep(5_000); #timedOut }])` type-checks ([Associated types](../advanced/contexts#associated-types)).
- A constructor pattern takes a nominal value apart: `Email(s)` binds the whole value, and several patterns, `...` or
  named fields read its fields, as `Email(address = s)` ([Pattern matching](../tour/pattern-matching#named-types)).
- A lambda that starts with a pipe, `{ \math.abs }`, is `{ x -> x \math.abs }`
  ([Lambdas](../tour/lambdas-and-higher-order-functions)).
- `and` and `or` evaluate their right operand only when the left doesn't decide, so `x != 0 and 10 / x > 1` no longer
  divides by zero ([Operators](../tour/operators)).
- A lambda checked against a function type whose input has named fields takes them by name. **This breaks code** that
  wrote `{ a, b -> ... }` for `(x: int, y: int) -> int`: it is now NYX0280; rename a field with a record pattern,
  `{ (x = a, y = b) -> ... }` ([Functions](../tour/functions)).
- A lambda given for a record field, or given back by a function, can use the contexts of the function type it is
  checked against ([Associated types](../advanced/contexts#associated-types)).

**Standard library**

- `Clock` has a `sleep` member, in milliseconds. **This breaks code** that writes `use Clock(now = ..., ticks = ...)`:
  give it a `sleep` too ([clock](../stdlib/clock)).
- `string.fromUtf8` copies its bytes once, and `replace`, `repeat`, `padStart`, `padEnd` and `reverse` make one
  allocation each.
- `nanyx/math` has the hyperbolic functions, `hypot` and `cbrt` ([math](../stdlib/math)).

**Tools**

- The official linter's `unawaitedTask` rule warns about a task that is started and never awaited
  ([Official linter](../standard-tools/official-linter#task-that-is-never-awaited)).
- The playground provides `Async`, so a program's tasks take turns while one sleeps.
- A mismatch among a call's arguments is reported once, at the argument that fixed the type, and a record field
  mismatch names each record's own fields.

**Performance**

- Checking a function that uses an operator thousands of times on an unannotated parameter takes linear time: 8,000
  uses of `+` take 4.8 s, from 46.8 s.
- A range nested in its own bound is inferred once per level: 18 deep checks in under 2 s, from 113 s.
- A small function on the right of `and` or `or` is inlined.

**Fixes**

- A list of records built up in a fold no longer reads freed strings after a record spread.
- Calling a record field whose function type has named parameters no longer traps.
- An array of tuples can be written, and a `crash` in a list of numbers no longer makes invalid WebAssembly.
- A deferred error in a `memory` block's lambda is reported instead of trapping.
- A `mut` at a script's top level is NYX0281, a cell declared at the top level, instead of advice that didn't apply.
- An option nested in an option finds its `Default`, so `valueOrDefault` works on one.
- `float.fromString` reads every decimal as the float nearest it, so every float `float.toString` writes reads back
  as itself, and `math.exp` is right near the ends of the float range.

# 0.37.0

*23 November 2026*

A small release with one fix to local recursive functions and contexts. An annotated local `rec` is now checked like an
annotated local `def`, which can report errors in code that compiled before.

**Fixes**

- A local `rec` that writes its type runs only in the contexts its type declares, and is checked against the parameter
  and result types it writes, as a local `def` is. **This breaks code** whose `rec` calls something that needs a context
  its type doesn't declare: it is now NYX0211, fixed by adding the context, such as `[c]`, to the type
  ([Associated types](../advanced/contexts#associated-types)).
- A local function that writes a context variable of the function around it, such as `def go: [c] int -> int` inside a
  `[c]` function, compiles and runs, instead of failing with NYX0301.

# 0.36.0

*23 November 2026*

A release about patterns, loops and sequences. A pattern can name the fields it wants and leave out the rest, a
`while` condition can bind names with `is`, and a builder's `for` walks any collection. Sequence blocks make about half
as many allocations, a new lint catches a sequence with effects pulled twice, and a run of fixes closes holes in
shadowing, workflows and comments.

**Language**

- A record or tag payload pattern whose fields have no `=` may end in `...`, which leaves the other fields out:
  `(name, ...)`, `#rectangle(width, ...)` ([Pattern matching](../tour/pattern-matching)).
- A `while` condition's `is` test binds its names in the loop's body, through an `and` chain, as an `if` condition does
  in its `then` branch ([Loops](../tour/loops)).
- A `for` loop that yields, in `seq { ... }` or `list.build { ... }`, walks any `Iterable` collection, not only a
  sequence ([Workflows](../advanced/workflows)).

**Tools**

- The official linter's `repeatedPulls` rule warns when a sequence whose steps require contexts, such as
  `[Log] seq(int)`, is pulled more than once, and offers to collect it into a list
  ([Official linter](../standard-tools/official-linter#sequence-with-effects-pulled-more-than-once)).
- `use` of a context that is misspelt or not imported is NYX0108, an unknown context, with a "did you mean" or the
  import to add, instead of NYX0249 ([Errors](../standard-tools/errors)).
- Hover at a call leaves out a context variable that resolved to no contexts: `list.select` shows no `[d]`.

**Performance**

- A sequence block makes fewer steps: a `seq { for 1..n | i -> yield i }` allocates 11 blocks per element, down from 20
  ([Sequences and queries](../advanced/sequences-and-queries)).
- A nested type is parsed once per level: `list(list(…))`, tuples, function types and tags 20 deep took minutes, and
  now take a fraction of a second.
- Checking a module after a type error no longer solves the whole module again for each type looked up: a large
  package with one error is checked in seconds, not minutes.

**Fixes**

- A `def` or `mut` in a lambda that shadows an outer name can read that name in its own value, as
  `mut state = #continue(state)` in a `memory` block does.
- A recursive structural record can be built by its type's name: `S(next = ...)` for
  `type S = (next: () -> #next(int, S) | #done)`.
- A context member generic in its own type variables takes a tuple whole: `proc { return (try num(x), try num(y)) }`
  runs instead of trapping.
- A comment before a lambda's `}` is never a syntax error, whether after its last arm or after a one-line body, and the
  formatter keeps it inside the lambda ([Formatter](../standard-tools/formatter)).

# 0.35.0

*23 November 2026*

A release about memory and reflection. A `memory` block now frees the mutable objects made in it when it ends,
cycles included, and the escape checks behind that are stated as a guarantee. Code that walks a type's description
handles recursive types, and `Result` is gone in favour of failures as tags of their own. Programs can now call
other WebAssembly components and be called by them.

**Language**

- `Result` and its functions are removed, and the standard library no longer wraps failures in `#error(...)`: a
  failure is a tag of its own, named for what went wrong, such as `#invalidPattern(RegexError)`, and a union alias can
  name a group of them, as `IoError` and `HttpError` do. **This breaks code** that uses `Result`, or that matches
  `#error(e)` from the standard library or the shipped packages ([Error handling](../tour/error-handling)).
- The sequence type is `Sequence(a)`, not `Seq(a)`. The lowercase `seq(a)`, `seq.` and `seq[1, 2, 3]` are unchanged,
  and `Sequence[1, 2, 3]` is a sequence too. **This breaks code** that names `Seq`
  ([Collections](../tour/collections)).
- A tag's payload may be positional types followed by named fields, as a record type writes them:
  `#rect(string, width: float, height: float)` ([Tags](../tour/tags)).
- A `try`, `yield` or `return` that is an argument's value ends at the argument's `,`, so
  `P(a = try num(x), b = try num(y))` works on one line, and a one-line builder body such as
  `proc { return try num(x) }` works ([Workflows](../advanced/workflows)).
- A private type can't be taken apart, read or updated outside its module: its fields, destructuring, spreads and
  `with` are NYX0212 there. A private type gets no `==`, `<` or hashing derived from its hidden representation, and
  nor does a structure holding one ([Nominal and protected types](../advanced/nominal-and-protected-types)).
- A scoped context may have members, and a `use` of an instance of it supplies it
  ([Associated types](../advanced/contexts#associated-types)).
- A `memory` block frees the mutable objects made in it when it ends: its references (`MRef`), the boxes of cells a
  lambda captures, and `MArray`s, cycles through them included. Each block has a region of its own; a mutable object
  stored into an outer block's object, or given back from the block, moves to the outer region
  ([Memory](../advanced/memory)).
- NYX0233, a value of a `memory` block escaping it, is now a guarantee the runtime relies on, with the routes the red
  team found closed: a callback's result, an outer block's cell or `MRef`, a named `Memory`, a captured reference, a
  `use`'s instance, and a context member named as a value ([Memory](../advanced/memory)).

**Standard library**

- `string.toUtf8` and `string.fromUtf8`, between a string and its UTF-8 bytes ([text](../stdlib/text)).
- `Slice` gets the core collection functions, with `list`'s names: `filter`, `select`, `find`, `any`, `all`, `sort`,
  `take`, `skip`, `zip` and more. `Slice.ofArray` is renamed `Slice.fromArray`, so `Slice[1, 2, 3]` builds a slice.
  **This breaks code** that calls `Slice.ofArray` ([Slice](../stdlib/slice)).
- `MList.add` makes one allocation per element, not two.
- `use Log(log = println)`: a generic function given as a context member finds its instances
  ([Associated types](../advanced/contexts#associated-types)).

**Tools**

- Components: a program can import functions another component exports with `@import`, naming their parameters, and
  build a library component with no `@entry`. An exported function that needs contexts runs under the ones its host
  provides. A Nanyx component and Rust components call each other in CI ([Attributes](../tour/attributes)).
- `nanyx yank` is now `nanyx unlist`, and the index records `unlisted`. A command that reads the index for a locked or
  pinned version that is unlisted warns, NYX0051 ([Packages](../tour/packages)).
- The package index is at `https://packages.nanyx.dev/`, where each package has a page with its versions, README and
  install line ([Packages](../tour/packages)).
- The formatter breaks a long signature's contexts, parameters and result union over lines
  ([Formatter](../standard-tools/formatter)).
- A type is displayed with a union alias's name when it holds every tag of the alias: `#some(string) | FsError`.
- Unused and unreachable code is drawn faint in the editor ([Official linter](../standard-tools/official-linter)).
- Building the compiler from source no longer needs Rust: the componentizer is committed.

**Performance**

- A long `else if` chain is checked and compiled in time that grows with its length: 10,000 branches take about
  10 seconds to run, from about 2 minutes. Long chains no longer overflow the stack in the backend, the WAT
  assembler or `nanyx parse`.

**Fixes**

- Walking a recursive type's description reads the right payload; a match on a `Type` value tells `set(int)` from
  `list(int)`; `map.map` compiles at a type known only at run time; and a `[Typed(a)]` function whose result names a
  type of an import under an alias finds `Typed` ([Functions](../tour/functions#type-arguments)).
- `dbg` of an open union prints it, and an error in a `dbg` printer is reported at the `dbg`.
- A private non-record type can be unwrapped by pattern inside a `module` block.

# 0.34.0

*22 November 2026*

A release that brings the playground up to date with the tour, which now uses `is` anywhere. It also finishes WASI 0.3
components for both of Nanyx's hosts, lets a program export functions of its own as a component, and gives every
collection the same `at`.

**Language**

- `x is <pattern>` is a `bool` expression anywhere, not only in an `if` condition, and the names a pattern binds are in
  scope for the rest of an `and` chain: `x is #some(v) and v > 3`. `is` binds tighter than `and` and `or`, and `not`
  tighter than `is`, so a negated test is written `not (x is P)` ([Pattern matching](../tour/pattern-matching)).

**Standard library**

- `at` is the indexed read on every collection, and gives `#some(a) | #notFound`. **This breaks code** that calls
  `list.get` or `seq.get`, now `list.at` and `seq.at`, or that matches `#none` or `#outOfRange` from an `at`
  ([Lists](../stdlib/prelude-lists)).
- `set` and `map` get `any`, `all` and `filterMap`, and `set` gets `select` ([Maps and sets](../stdlib/prelude-maps)).
- `list.toList`, `list.fromList`, `seq.fromList` and `seq.fromArray` ([Lists](../stdlib/prelude-lists)).

**Tools**

- `nanyx build` writes an HTTP-host program as a `wasi:http/service` component, and a console program that uses
  `Http` as a component of `nanyx:console/command`, which adds `wasi:http/client` to `wasi:cli/command`
  ([Hosts](../advanced/hosts)).
- A program can export functions of its own from its component: `@component export def` puts a def in the WIT
  interface its module names, with numbers, strings, records, tuples, lists and tag unions crossing the boundary, and
  `nanyx build` writes the WIT to `out/wit/` ([Attributes](../tour/attributes)).
- A shipped host library, `nanyx.wasi`, holds the WASI code the console and HTTP hosts share; a host's package and
  the host libraries it depends on may use `HostRuntime` ([Hosts](../advanced/hosts)).
- The tour's examples that only declare things no longer show a Run button, only "Open in the playground".

# 0.33.0

*22 November 2026*

A release about running Nanyx in more places. The docs site gets a playground, and the tour's examples run and can be
edited where they are. `nanyx build` writes a WASI 0.3 component for a console program, which runs on any host that
runs WASI 0.3, such as `wasmtime run`. Packages build faster from the cache, and `nanyx publish` is safer to run again.

**Language**

- A range works for any type with an `Enumerable` (its `succ`) and an `Ord`: `a..b` is no longer only for `int`s
  ([Ranges](../tour/ranges)).
- An exported scoped context is written `export scoped context`. **This breaks code** that writes
  `scoped export context`: it is now `NYX0050`, with a fix that rewrites it, and `nanyx format` rewrites it too
  ([Errors](../standard-tools/errors)).

**Tools**

- The [playground](../standard-tools/playground) at `/playground`: an editor, Run and Stop, output that keeps each
  run, every tour example in its Examples menu, input from a line in the page, and share links. Each runnable example
  in the tour has a Run button, can be edited in place, and opens in the playground.
- `nanyx build` writes a WASI 0.3 component of `wasi:cli/command` for a program under the console host, with its
  `Console`, `Env`, `Clock`, `Random`, `Async` and `FileSystem` on the standard `wasi:*` interfaces; `--core` writes a
  core module as before. `nanyx run`, `test`, the debugger and the profiler are unchanged
  ([Command line](../standard-tools/command-line), [Hosts](../advanced/hosts)).
- A package from the cache is checked once and its checked modules kept in the cache, so a later build reads them
  instead of checking the package again.
- `nanyx pack` gives the same bytes on every machine, whatever its line endings; a file that isn't UTF-8 is
  `NYX0049`. `nanyx publish` checks access before it makes a release, registers through a branch of the index when it
  can push to it, and run again finishes a publish that stopped half way ([Command line](../standard-tools/command-line)).
- An unknown record field suggests the closest one, with a fix: `'lsat' is not a field of P: did you mean 'last'?`
  ([Errors](../standard-tools/errors)).
- The official linter's new `unusedContexts` rule warns on a context a def requires but doesn't use, with a fix, and
  the editor draws it faint ([Official linter](../standard-tools/official-linter)).
- The language server marks a name it can't resolve with an `unresolved` semantic token, drawn in the theme's error
  colour.

# 0.32.0

*21 November 2026*

A small release about packages. `nanyx.json` is now a package published to the index rather than one the compiler
ships, a script can use a package from the index by naming its exact version, and `nanyx publish` can publish a
package's first version.

**Standard library**

- `nanyx.json` is published from [nanyx-lang/json](https://github.com/nanyx-lang/json) at 0.1.x instead of shipping
  with the compiler. **This breaks code** that uses it without declaring it: a package adds
  `(package = "nanyx.json", version = "0.1")` to its dependencies (or runs `nanyx install nanyx.json`), and a script
  writes `::dependency nanyx.json 0.1.1` ([JSON](../stdlib/json)).
- **This breaks code** that calls `reduce`: it starts from the first element and gives `#none` for an empty
  collection, instead of starting from `Default(a)`'s value, on every collection type.

**Tools**

- A script names a package from the index at an exact version, `::dependency nanyx.json 0.1.0`, and that version is
  its pin, so a script needs no lockfile. `nanyx run` and `nanyx pull script.nyx` download it, and a build reads the
  cache alone. A dependency with no version, or a range, is `NYX0009`, with a quick fix that writes in the newest
  version ([Files and projects](../getting-started/files-and-projects), [Packages](../tour/packages)).

**Fixes**

- `nanyx publish` no longer fails on a package's first version, and `install`, `pull` and resolution now explain that
  the index doesn't list a package instead of reporting a missing file
  ([The command line](../standard-tools/command-line)).

# 0.31.0

*20 November 2026*

A release about packages and errors. A package can now depend on published packages by name and version: `nanyx
install` adds one, the lockfile is written for you, and `nanyx publish` releases a new version, refusing a version
bump too small for what changed. Every error now has a short headline that names what it's about, with the details
below it. Programs can run in a web page, under a new playground host, and the old parser is gone.

**Language**

- An error now shows a short headline, its code's title and the one name it's about, such as `Missing context
  'Console'`, with the details on the next line, in the editor and in the terminal. Every error and linter message has
  been rewritten to fit ([Compiler errors](../standard-tools/errors)).
- **This breaks** anything that relied on the old parser behind `NANYX_PARSER=fparsec`: FParsec and the switch are
  gone. After a syntax error, the parser carries on at the next top-level item, so the rest of the file is still
  checked.

**Standard library**

- `nanyx/clock`: a `Clock` context with `now` (Unix milliseconds) and `ticks` (milliseconds that never go
  backwards), provided by the console and HTTP hosts ([Clock](../stdlib/clock)). **This breaks code** that declares
  its own context named `Clock`.
- `nanyx.playground`, a host that stands in for the console host in a web page, providing `Console`, `Random` and
  `Clock`, with a runner that runs a program in a web worker ([Hosts](../advanced/hosts)).

**Tools**

- `nanyx install <name>` adds a dependency from the package index at its newest usable version, and `nanyx pull`,
  `build` and `run` write `nanyx.lock` when the manifest asks for something it doesn't lock. Versions are chosen with
  PubGrub, and a conflict (`NYX0047`) is explained step by step. `nanyx build --locked` fails on a stale lockfile, for CI
  ([Package dependencies](../tour/packages#package-dependencies), [`nanyx install`](../standard-tools/command-line#nanyx-install)).
- `nanyx publish` checks, packs and releases a package on its GitHub repository, refusing a version bump too small
  for what changed, and registers its first version with the index. `nanyx yank` withdraws a version. A manifest
  names its repository with `repository = "owner/name"` ([Publishing](../tour/packages#publishing)).
- `nanyx api-check` compares two versions of a package's API, as the index does for each release
  ([`nanyx api-check`](../standard-tools/command-line#nanyx-api-check)).
- `NYX0048` (Dependency not locked) replaces the old error for a dependency the lockfile doesn't lock, and says to
  run `nanyx pull`.
- The formatter keeps a union type written over several lines, one case per line starting with `|`, and wraps a long
  type definition ([Formatter](../standard-tools/formatter)).

**Performance**

- The checked standard library is read with a typed reader per type, its maps built straight from their sorted items:
  `nanyx check` of a one-line program allocates about 70 MB, from 138 MB, and is faster to start.

# 0.30.0

*20 November 2026*

A release about types you can look at and a parser you can build on. Functions take types as arguments, a `Type` can
be matched on, and records and unions can be built from their descriptions, which is enough to write a generic JSON
encoder and decoder in Nanyx. `dbg` says where it was called and goes to the host, crashes print a stack with file and
line, and `nanyx run --profile` writes a profile. The parser is new: a lexer, a layout pass and a recursive-descent
parser replace FParsec. Floats are no longer boxed, and the first compile of a program is faster. Several changes break
existing code; they are marked below.

**Language**

- Type arguments: a function can take a type, as `type a`, and inspect it with a `match` on a `Type`; a record or a
  union case can be built from its description with `build` ([Type arguments](../tour/functions#type-arguments),
  [Inspecting a type](../tour/functions#inspecting-a-type), [Building a value](../tour/functions#building-a-value)).
- `Typed(a)`: the compiler gives an instance for every type ([Typed(a)](../advanced/contexts#typeda)).
- An associated type is also a type argument, `type Iter(c).elem`, and signatures write associated types by name, as
  `Iter(c, elem = string)` ([Associated types](../advanced/contexts#associated-types)).
- `Iterable(c)` in the prelude: a `for` loop walks anything `Iterable`, and a slice, a set, a `seq` or anything
  `Iterable` can be spread into a collection literal ([Loops](../tour/loops)).
- A structural type can be protected or private, with a constructor
  ([Protected types](../advanced/nominal-and-protected-types#protected-types)).
- A def that writes its type can call itself at other types
  ([Type inference](../tour/type-inference-and-annotations)).
- `export m` re-exports a whole module, and a file can re-export one of its own `module name =` blocks, which can
  also be nested ([Re-exporting](../tour/modules#re-exporting)).
- An `@extern` function can be passed as a value.
- **This breaks code** that calls a parameter needing a scoped context without supplying it: that is now `NYX0211`,
  unless the def loads an instance with `use` ([Associated types](../advanced/contexts#associated-types)).
- **This breaks code** with a match arm for a tag the matched union doesn't have: it is now a type error, with a fix
  that removes the arm ([Pattern matching](../tour/pattern-matching)).
- **This breaks code** that imports a block's names selectively and relies on getting the rest: only the named ones
  come in, and an unknown one is `NYX0104`.
- Parse errors come from the new parser. Where the old one had a focused message, the text and place are the same;
  elsewhere, an error names what was expected and what was found, as ``Expected `]`, found `xs` ``.

**Standard library**

- `nanyx.regex`, a linear-time regular expression engine written in Nanyx, with `#Matches` and `#MatchesRegex` for
  regexes in match arms ([Regex](../stdlib/regex)).
- A `Random` context, supplied by the hosts and seedable ([Random](../stdlib/random)).
- `seq` has every function `list` has. **This breaks code** that calls `concatMap`: it is `flatMap`
  ([Sequences](../stdlib/prelude-sequences)).

**Tools**

- `dbg` prints the file and line it was called from, and release builds strip it. It goes to the host: the console
  host writes it to stderr, the HTTP host to its log with the request. **This breaks** anything that read `dbg`
  output from stdout ([Debug and release builds](../tour/error-handling#debug-and-release-builds)).
- A crash, a deferred error or a runtime error prints the stack, with each frame's file and line.
- `nanyx run --profile <file>` samples the run and writes a profile for the Firefox profiler, with each function's
  file and line ([`nanyx run`](../standard-tools/command-line#nanyx-run)).
- The linter reports a value that a `for` loop's body ends with as unused
  ([Official linter](../standard-tools/official-linter)).
- Rename a `module name =` block.
- `NANYX_PARSER=fparsec` switches back to the old parser, for this release only.

**Performance**

- A `float` is an `f64` and an `F32` an `f32`, not a box on the heap: float arithmetic allocates nothing.
- The checked standard library is read a module at a time, only when it is imported, and carries its exports: the
  first compile of a one-line program allocates 146 MB instead of 261 MB, and `nanyx check` of it is about 25% faster.

**Fixes**

- A function that requires a parameterised context, named as a value, finds its instance when only the def's
  annotation settles its type, instead of crashing the backend.
- A match whose arms join a tag with a named union type checks whichever arm comes first, and no longer leaks memory
  when a `map.get` match is followed by a call with a lambda.
- A module block nested in a module block parses, and the outer block's later items stay in the outer module.
- A package module with a parse error reports that error.

# 0.29.0

*17 November 2026*

Packages arrive: a manifest written in Nanyx, path and GitHub dependencies, a lock file, and shipped packages for
files, JSON and HTTP, including a host that serves a web handler. The standard library gains arrays, slices and
mutable collections, the language gains custom patterns and associated types, and the editor gains a set of
refactorings. Several changes break existing code; they are marked below.

**Language**

- Custom patterns: declare total and partial patterns, give them arguments, and compose them with `&`
  ([Custom patterns](../advanced/custom-patterns)).
- Associated types: a context can have a member of kind type, as `FromString(a)` does for its failure type; generic
  values can be context members, and a type can be generic in contexts ([Associated types](../advanced/contexts#associated-types)).
- Square-bracket literals build any collection type through `fromArray`, and an array can be called: `xs(i)` is
  `array.at(xs, i)` ([Collections](../tour/collections)).
- `seq { }` with a bare `yield`, and a `for` loop walks a `seq` ([Sequences and queries](../advanced/sequences-and-queries)).
- `Async` marks a function that can wait; the console and HTTP hosts provide it ([Async](../stdlib/async)).
- Foreign functions are declared with `@extern`, and hosts get typed access to linear memory ([Hosts](../advanced/hosts)).
- A type can be declared inside a block, and `+=` is a spare operator (`MList` attaches it to append).
- **This breaks code** that separates contexts with `&`: contexts are separated with `,`, as in `[Eq(a), Hash(a)]`.
- **This breaks code** that writes a context as a type or holds an instance in a def: a context's instance is written
  only in a `use`. A scoped context must be protected or private.
- **This breaks code** that requires `Add(a)` for `-`: `Add(a)` has `zero` and `+`, and the new `Sub(a)` has `-` and
  `negate`.
- **This breaks code** that lists `publicModules` in a manifest: a module is made public with `export module`.
- Errors are rewritten in one house style across the parser, the type checker and the backend, and a look-alike
  character such as U+2212 for `-` is named, with a fix ([Errors](../standard-tools/errors)).
- A program that crashes says why: integer overflow, division by zero, a float that can't be an int, a negative
  power, running out of stack (naming the function) or out of memory.

**Standard library**

- `Array`, `Slice`, `MSlice` and `StringSlice`, and the mutable `MRef`, `MArray`, `MStack` and `MList`
  ([Array](../stdlib/array), [Slice](../stdlib/slice), [MArray](../stdlib/marray), [MList](../stdlib/mlist)).
- Immutable `Stack`, `Queue`, `Trie` and `StringTrie` ([Stack](../stdlib/stack), [Queue](../stdlib/queue),
  [Trie](../stdlib/trie)).
- `seq` has a runtime form; `seq.zip`, `set.toSeq`, `map.toSeq`, and `fromSeq`, `build` and `reduce` on every
  collection type ([Sequences](../stdlib/prelude-sequences)).
- `MArray.sort` and its family sort in place, stably.
- `list.zipWith`, `intersperse`, `chunks`, `windows`, `scan`, `sortDescending`, `sortByDescending` and `sortWith`;
  `allSome`; `float.format`; `Default(a)` ([Lists](../stdlib/prelude-lists)).
- Trigonometry, base-10 and base-2 logarithms, `infinity`, `nan` and its tests, and bitwise functions on ints
  ([Math](../stdlib/math)).
- Shipped packages: `nanyx.fs` for files and directories (`file.lines` reads lazily), `nanyx.json` with decoders and
  encoders, and `nanyx.http.core` with an HTTP client ([File system](../stdlib/filesystem), [JSON](../stdlib/json),
  [HTTP](../stdlib/client)).
- **This breaks code** that calls `panic`: it is `crash`, and `orCrash` joins it.
- **This breaks code** that calls `count` for a size: maps, sets, `MList` and `MStack` have `length`, as every other
  collection does.
- **This breaks code** that imports `nanyx/console`: `Console` and `Env` come from the console host's
  `nanyx.console.core` ([Console](../stdlib/console)).

**Tools**

- The package manifest is a `.nyxp` file holding a Nanyx record, not TOML. **This breaks** every `.toml` manifest,
  which the compiler recognises and reports ([Packages](../tour/packages)).
- Dependencies on a directory, a file or a GitHub repository pinned to a commit; `nanyx.lock`, `.nyxpkg` packs and a
  package cache, with `nanyx pull` and `nanyx install`; `nanyx migrate` turns scripts into a package
  ([Packages](../tour/packages)).
- Any package can be a host. The HTTP host serves a `Request -> Response` handler with `nanyx run`
  ([Hosts](../advanced/hosts), [HTTP server](../walkthroughs/http-server)).
- Scripts name their host and dependencies with `::host` and `::dependency` lines
  ([Files and projects](../getting-started/files-and-projects)).
- `nanyx bump` compares a package's API with its last version and picks the next one; `nanyx search` finds library
  functions by name and type; `nanyx format --stdin`; `nanyx run --memory`; and the compiler writes `.wasm` binary
  ([The nanyx command](../standard-tools/command-line)).
- The linter has `@allow(rule, ...)` and the rules `uselessExpressions`, `unreachableCode` and an unexported nominal
  type ([Official linter](../standard-tools/official-linter)).
- In the editor: rename and find references across a package, workspace symbols, semantic tokens, expand selection,
  format a range, and refactorings that introduce a local, a function or a type alias, inline one, write an inferred
  type, convert between a call and a pipe, a match and an if, a lambda and its shorthand, and `++` and an
  interpolated string, organise imports, and write stubs for a context's missing definitions
  ([VS Code extension](../standard-tools/vs-code-extension)).

**Performance**

- The standard library and shipped packages are checked when the compiler is built, and a module is checked in
  linear time.
- The inliner reaches only what the start reaches, takes a function called once whatever its size, and specialises a
  function on a lambda it is given ([Compiler optimisations](../meta/compiler-optimisations)).
- Functions borrow what they only read, cells taken apart by a pattern are reused, and `MList.set` allocates nothing.
- Small blocks have free lists, and large ones boundary tags, so freeing never walks the heap.
- A program imports only the WASI functions it uses.

**Fixes**

- Many type-checker fixes around contexts: point-free functions, lambdas that require contexts, imported aliases,
  recursive sequence types, and errors that no longer cascade after an earlier one.
- A literal is checked against the type expected of it, through tags, lists and maps.
- Derived `ToString` and `==` work for a type seen only under an import's alias.

# 0.28.0

*14 November 2026*

Programs now run under a host: the console host supplies `Console` and the new `Env`, and a package can choose its
host. The backend gained an inliner and a smaller, faster heap.

**Language**

- Workflow builders are contexts: `proc { ... }` is `proc({ ... })` under `use Proc(...)`
  ([Workflows](../advanced/workflows)).
- Protected types are declared with `protected` after the `=`, and a `$` before a type's name is a syntax error
  ([Nominal and protected types](../advanced/nominal-and-protected-types)).
- `;` separates statements on one line.
- Functions that require contexts compose, and a point-free value carries the contexts its parts need
  ([Associated types](../advanced/contexts#associated-types)).
- A record that names a field twice is an error.

**Standard library**

- `Env` gives a program its arguments, environment variables and exit code ([Env](../stdlib/env)).
- `Console` only comes from the host now; `nanyx/console` has no ambient instance ([Console](../stdlib/console)).
- `string.take`, `skip`, `codePoints` and `fromCodePoint`, and `list.init` and `list.replicate`
  ([Text](../stdlib/text), [Lists](../stdlib/prelude-lists)).
- Maps and sets have a derived `toString`.
- The standard library's pages on this site are generated from its doc comments
  ([Standard library](../stdlib/standard-library)).

**Tools**

- A package picks its host with `[host]` in its manifest or `--host` on the command line ([Hosts](../advanced/hosts)).
- `nanyx --version` prints the release version.
- Scripts run their statements under the console host.
- `--timings` works with `nanyx run` in development mode.
- In the editor, double-clicking an inlay hint inserts the type annotation, nominal types are shown in italics, and
  the outline lists local defs ([VS Code extension](../standard-tools/vs-code-extension)).

**Performance**

- Calls are inlined in the core IR, and closures and matches it makes known are simplified away
  ([Inlining](../deep-dives/inlining)).
- The allocator joins and splits freed blocks and gives back the top of the heap.
- A record held once is updated in place by `with`.
- Only the functions a program reaches are emitted, and a top-level value is built on its first read.
- Strings are joined with one allocation, and bytes are copied with `memory.copy`.

# 0.27.0

*13 November 2026*

Open record types, a reference page for every compiler error, and a live `--timings` tree.

**Language**

- Open record types are written with `...` and `...r` ([Records](../tour/records)).
- A type's name starts with a capital letter; lowercase names in types are reserved
  ([Naming conventions](../tour/naming-conventions)).
- A def that writes its contexts can be defined point-free.

**Tools**

- The [compiler errors page](../standard-tools/errors) explains each diagnostic, and every diagnostic's code links to
  its section.
- The command line shows each diagnostic's line of source with the span underlined.
- `--timings` shows a live tree of module checks, with cached imports ([Command line](../standard-tools/command-line)).
- A standard-library file open in the editor is checked as the library module it is.

**Performance**

- Closures that capture nothing are static data.
- A function that requires contexts is specialised on the members known where it is called.

**Fixes**

- Hashing a structure goes through its parts' own `Hash`, and an open union's payload compares with its type's `==`.
- A call to a context member generic in its own type variables is reported instead of trapping.

# 0.26.0

*13 November 2026*

Mutable cells take shape, imports get finer control, and the type checker gets much faster on large inputs.

**Language**

- Cells are declared with `mut x = e`, passed to functions with `mut`, and a memory block names its instance:
  `memory { m -> ... }` ([Memory](../advanced/memory)).
- Selective imports, `as (a, b)` and `as m & (a, b)`, and re-exports, `export m (a, b)` ([Modules](../tour/modules)).
- `scoped context`, for contexts that must stay inside the call that supplies them ([Associated types](../advanced/contexts#associated-types)).
- `[]` says a function requires no contexts; `use C(T)(members)` loads an instance written out in place.
- A lambda can annotate its result, `{ (x: int): int -> x * 2 }`, and `f()(args)` calls the result of a call
  ([Lambdas and higher-order functions](../tour/lambdas-and-higher-order-functions)).
- Optional fields and types (`name?: T`, `T?`) are gone.
- A local def that calls itself needs `rec`.
- A `for` loop whose body uses `try` or `return` runs through the builder's `for` member
  ([Workflows](../advanced/workflows)).

**Standard library**

- `map.union` and `map.unionWith`, `string.splitOnce`, and `fromString` on the sized number types
  ([Maps](../stdlib/prelude-maps), [Sized numbers](../stdlib/prelude-sized-numbers)).
- `int.fromString` gives back `#invalidInt` for a number out of range.

**Tools**

- The [info view](../standard-tools/vs-code-extension) is organised by scope and refreshes when a compile finishes.

**Performance**

- The type checker solves only the constraints added since its last solve, and checks a chain of 10,000 operators
  in linear time.
- Small integer types are stored at their own width in fields, list cells and payloads.

# 0.25.0

*13 November 2026*

Sized numbers, `while` loops and partial modules, with the editor showing where each context comes from.

**Language**

- The sized integer types `I8` to `U64`, and `F32`, with conversions between the number types and wrapping
  arithmetic ([Sized numbers](../advanced/sized-numbers)).
- A number literal takes the type the code around it expects.
- `while` loops ([Loops](../tour/loops)).
- Record spread: `(...a, f = v, ...b)` ([Records](../tour/records)).
- `??` unwraps an option-like value with a lazy fallback ([Option-like types](../advanced/option-like-types)).
- Operators are a closed list, now with `>>` and `<<` for composition; a binary operator needs a space on each side,
  and a pipe binds tighter than every operator ([Operators](../tour/operators)).
- `@partial module` splits a module across files, and a package imports its modules by their declared names
  ([Modules](../tour/modules)).
- Top-level values that need each other to be built are an error.

**Standard library**

- `list.distinctBy`, `minBy`, `maxBy` and `findIndex` ([Lists](../stdlib/prelude-lists)).
- The option helpers are named for the `#some` tag: `mapOption` is now `mapSome`.

**Tools**

- The info view shows where the call at the cursor finds each context, and the editor draws lines from a provider of
  contexts to the calls it serves ([VS Code extension](../standard-tools/vs-code-extension)).
- `nanyx` shows a stopwatch on stderr while it compiles.
- The editor compiles a changed document once you pause typing, and a package build checks each module once.

# 0.24.0

*12 November 2026*

Contexts become part of function types, `int` is a true 64-bit integer, and the editor gains an info view.

**Language**

- Function types carry their contexts, joined with `&`; lambdas get the contexts they use, and a lambda can't use a
  context outside the scope that supplies it ([Associated types](../advanced/contexts#associated-types)).
- The capitalised built-in names, `I64`, `F64` and `Boolean`, are the real types; `int`, `float` and `bool` are their
  aliases ([Types](../tour/types)).
- `int` compiles to a 64-bit integer.
- Memory blocks with `mut` cells and `:=` ([Memory](../advanced/memory)).
- A tag union alias can refer to itself, and `with` takes a bracketed block of updates.
- Type parameters are one letter long.

**Standard library**

- `list.filterMap`, `ignore`, `math.minMax`, `exp`, `ln`, `sign`, `pi` and `e` ([Math](../stdlib/math)).
- Maps and sets compare by their contents with `==`, and `dbg` prints any value, maps and sets included.

**Tools**

- The info view: a panel showing what the compiler knows at the cursor, with doc comments
  ([VS Code extension](../standard-tools/vs-code-extension)).
- Quick fixes add a missing context, fill in a match's missing arms, and suggest the closest name for an unknown one.
- The `unusedResults` and `unannotatedExports` linter rules, and a warning when a definition hides a prelude member
  ([Official linter](../standard-tools/official-linter)).
- Hover shows a definition's contexts.

# 0.23.0

*11 November 2026*

Doc comments, string escapes and digit separators.

**Language**

- `--|` starts a doc comment, and `---` a block comment ([Comments](../getting-started/basics#comments)).
- Backslash escapes in double-quoted strings, and digit separators such as `1_000_000`.
- `panic`, and `use ... in` with an indented block.
- A trailing lambda after several arguments is passed as the last one.
- A top-level name defined twice in a module is an error.

**Standard library**

- `string.chars` and `string.reverse`, by code point ([Text](../stdlib/text)).
- `isEmpty`, `fold`, `map` and `filter` on maps and sets, with `map.update` and `set.isSubset`
  ([Maps](../stdlib/prelude-maps)).
- Any value with a `ToString` can be printed.

**Tools**

- The formatter sorts imports ([Formatter](../standard-tools/formatter)).
- The `unreachableCode` linter rule.

# 0.22.0

*11 November 2026*

The well-known contexts arrive: operators go through `Add`, `Num`, `Eq`, `Ord` and `Hash`, and maps and sets join the
standard library.

**Language**

- `+` and `-` go through `Add`, `*`, `/` and `%` through `Num`, comparisons through `Ord`, and `**` is a generic
  power ([Operators](../tour/operators), [Contexts](../advanced/contexts)).
- `ToString`, `Eq` and `Hash` are derived for tags, tuples, records and lists from their parts.
- The `map(k, v)` type and map literals, and `set(a)` ([Collections](../tour/collections)).
- `do` blocks start a block anywhere an expression goes.
- A pipe chain can continue on more indented lines, and `\match` pipes into a match ([Piping](../tour/piping)).
- `undefined` is a bottom type, assignable to every type.

**Standard library**

- The `Map` and `Set` modules, `List.groupBy`, `sort`, `skipWhile`, `partition`, `unzip`, `get`, and the search and
  slicing helpers ([Maps](../stdlib/prelude-maps), [Lists](../stdlib/prelude-lists)).
- `parse` is renamed `fromString`, with a `FromString` context; `Float.fromString` is new.
- `math.abs`, `min`, `max` and `clamp` are generic.

**Tools**

- The `unusedPrivateDefinitions` linter rule ([Official linter](../standard-tools/official-linter)).

**Fixes**

- Floats print with the fewest digits that read back.
- A top-level value is evaluated once.

# 0.21.0

*10 November 2026*

Structural equality, inferred parameterised contexts, and stack-safe list functions.

**Language**

- `==` compares records, tuples, lists and tag payloads by structure, and requires `Eq`.
- An unannotated def infers the parameterised contexts it needs ([Associated types](../advanced/contexts#associated-types)).
- `use <expr>` loads an instance; `use C(T) = ...` is gone.
- A record pattern names every field or ends in `...`, and a closed record rejects extra or missing fields
  ([Records](../tour/records)).
- A `for` loop walks several iterables in step, and ranges can be unbounded ([Loops](../tour/loops)).
- `_` in a type is inferred, and a name in backticks can be any text.

**Standard library**

- `Option.toList`, `Option.values`, `Result.mapOr`, `Result.toOption`, `Result.orElse`, `Int.toFloat` and
  `math.truncate`.
- `List.map`, `List.filter` and the other walks are stack-safe.

**Tools**

- `nanyx run --check-memory` checks reference counts ([Command line](../standard-tools/command-line)).
- `dbg` prints bools as `true` and `false`, and functions.

# 0.20.0

*10 November 2026*

Types are shown with `--ascii` instead of `--latin-type-vars`, and a union's lone rest is hidden. A lambda with
several parameters is rejected where its input isn't a record.

# 0.19.0

*9 November 2026*

Memory is reference counted, and `nanyx new` starts a package.

**Language**

- Every heap object is reference counted, with cells reused in place
  ([Reference counting](../deep-dives/reference-counting)).
- And-patterns, `n & { > 100 }`, any predicate lambda as a guard, and patterns as lambda parameters
  ([Pattern matching](../tour/pattern-matching)).
- The except operator handles some cases of a union.
- `def x, y = value` without brackets.

**Standard library**

- `toString` on `int`, `float`, `bool` and `string`; `Bool.parse`; `List.distinct`, `sortBy` and `unfold`;
  `math.sqrt`, `floor`, `ceil` and `round` ([Math](../stdlib/math)).

**Tools**

- `nanyx new`, and `nanyx check` on a package ([Command line](../standard-tools/command-line)).
- The manifest's extension is `.nyxp` ([Files and projects](../getting-started/files-and-projects)).
- Unused imports are reported, with a fix that removes them, and a quick fix adds a missing standard-library import.
- Types are shown in Unicode by default.

# 0.18.0

*9 November 2026*

Errors no longer stop a debug build: the compiler reports every error and turns the broken code into a trap. Code is
now compiled through a monomorphising core IR.

**Language**

- `???` is the placeholder for code not written yet ([Error handling](../tour/error-handling)).
- Any pattern on the left of a def, unit patterns such as `#some()`, and bracketed lambda parameters.
- `#:` directives let a script say what a manifest would.
- Tail calls use no stack ([Tail calls](../deep-dives/tail-calls)).
- Strings and lists have a built-in `length` property.

**Tools**

- `run`, `build` and `wasm` make debug builds that defer errors to run time; `--release` refuses them
  ([Deferred errors](../tour/error-handling#deferred-errors)).
- Every type error in a module is reported, not just the first.
- Analyzers are now linters, off unless something turns them on ([Configuring linters](../advanced/linters#configuring-linters)).

**Performance**

- An allocator that can free memory replaces the bump allocator.
- Match exhaustiveness is checked by usefulness over rows of patterns.

# 0.17.0

*8 November 2026*

A fuller language server: go to definition across types, context members and the standard library, find references,
document outline and quick fixes. A package builds and runs from its manifest, and unused locals are reported.

# 0.16.0

*7 November 2026*

The formatter breaks lines that don't fit the line width, reads its settings from the manifest, and formats documents
on save in VS Code ([Formatter](../standard-tools/formatter)).

# 0.15.0

*7 November 2026*

`nanyx format`, with `--check` and `--write`, completion of names, record fields, module exports and import paths in
the editor, and the first analyzers.

# 0.14.0

*7 November 2026*

A record type is inferred from the fields a function reads.

# 0.13.1

*7 November 2026*

Fields of a record bound by a match pattern can be read.

# 0.13.0

*7 November 2026*

`typeof x` as a type, a piped value goes in front of the written arguments, and signatures can mix positional and
named parameters.

# 0.12.0

*6 November 2026*

The automatically imported prelude, with the `List` functions, `Int.parse` and more `Console` functions, and
structured diagnostics with codes and spans ([Prelude](../stdlib/prelude)).

# 0.11.0

*6 November 2026*

A name exported by two imports is ambiguous, pipes resolve left to right, and only the imported definitions a module
reaches are compiled.

# 0.10.0

*6 November 2026*

Attached definitions on built-in types, and module blocks that keep what they don't export private
([Attached definitions](../advanced/attached-definitions)).

# 0.9.0

*6 November 2026*

`indexOf` and more string functions in `nanyx/text`.

# 0.8.0

*6 November 2026*

The `proc` result workflow, which collects the failure of each `try` ([Workflows](../advanced/workflows)).

# 0.7.0

*6 November 2026*

`try x` is a workflow bind, record fields and arguments can go one per line, and type aliases keep their names in
displayed types.

# 0.6.2

*6 November 2026*

You choose where the editor shows top-level defs' types.

# 0.6.1

*6 November 2026*

A union's rest closes when nothing can add tags to it.

# 0.6.0

*6 November 2026*

The editor shows inferred types in lenses and inlay hints, and goes to definitions; tags print in interpolated
strings.

# 0.5.3

*6 November 2026*

A union's rest variable is named from the end of the alphabet.

# 0.5.2

*6 November 2026*

Inferred type variables are named with Greek letters, and a match's scrutinee can be any expression.

# 0.5.1

*5 November 2026*

Types print as they are written.

# 0.5.0

*5 November 2026*

Hovering in the editor shows inferred types.

# 0.4.1

*5 November 2026*

The language server starts from the VS Code extension again.

# 0.4.0

*5 November 2026*

Multi-branch `if` with `is` tests, rigid type variables in annotations, and `nanyx hello`.

# 0.3.0

*4 November 2026*

Closures, functions as values, `for` loops over ranges and lists, `rec` local functions, floats, record update,
or-patterns, guard patterns, `if ... is` and tuple destructuring.

# 0.2.0

*4 November 2026*

A language server for diagnostics, and the start of the standard library: `nanyx/console` and `nanyx/text`.

# 0.1.0

*4 November 2026*

The first release: `nanyx run` compiles a program to WebAssembly and runs it on an embedded Wasmtime.
