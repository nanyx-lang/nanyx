---
title: "WebAssembly"
description: "How Nanyx uses WebAssembly: one module per program, how values and functions map onto it, which features it uses and why, how a program talks to its host, and where the module runs"
order: 1.5
---

Nanyx compiles to WebAssembly and to nothing else. The same module runs a script under `nanyx run`, a test under
`nanyx test`, a server under the HTTP host and a program in the [playground](./playground). As a
[component](./components), it also runs under any runtime that implements WASI 0.3. This page gives the overall picture:
what the compiler makes of a program, how it maps the language onto WebAssembly, and where the module runs. The pages
it links to have the detail.

# Why WebAssembly

- **One target.** A command-line program, a web server, a page in a browser and a plugin in someone else's runtime all
  run the same kind of module. The compiler has one backend, and its bugs and optimisations apply everywhere.
- **Nothing escapes the imports.** A module can only reach the world through the functions it imports. That is the
  same boundary [contexts](../language-guide/contexts) draw in the language: a program can touch only what its host
  provides. So a function's type says what it can do, and so does the module's list of imports. [Hosts](./hosts)
  provide contexts on imports, and [recording](./recording) records a run at the same boundary.
- **Runs are reproducible.** A WebAssembly function does the same thing given the same imports, so a recorded run
  replays exactly, and a test can count the work a call does rather than time it.

# One module per program

The backend writes one core module for a program ([Compilation](./compilation#what-the-backend-compiles)):

1. **Inlining.** A module's imports, the standard library and its host included, are inlined into it, so the backend
   sees the whole program, and every generic function's body is there to specialise.
2. **Core IR.** It lowers the typed module to the core IR ([Memory management](./memory-management#core-ir)), where
   generic code is monomorphised and reference counts are inserted. A debug build of the compiler writes it as text
   with `nanyx wasm --ir` ([`nanyx wasm`](../standard-tools/command-line#nanyx-wasm)): each function the program runs,
   after inlining and reference counting, as `CoreIr.Print` shows it, with every intermediate value named by a `let`.
3. **WebAssembly text.** It writes WebAssembly text from the core IR, only for the functions the start function
   reaches through calls and closures.
4. **The binary format.** The compiler's own assembler, `WasmBinary.fs`, turns the text into the binary format for
   `nanyx build` and `nanyx wasm`. It is the compiler's own rather than a library's, so the compiler can write `.wasm`
   in a browser too ([The binary format](./compilation#the-binary-format)). `--wat` writes the text instead, which is
   what to read when you want to see what a program compiled to.

Top-level expressions and the `@entry` definition run from the module's start function. Other top-level `def`s are
exported as functions. A module whose start function is exported as `__nanyx_start`, rather than run when it is
instantiated, lets an embedder such as the playground's page reach the module's memory first.

# Values

Every value is a WebAssembly number, at its own width, and nothing is boxed behind the program's back
([Value representation](./memory-management#value-representation)):

| Nanyx | WebAssembly |
|-------|-------------|
| `int`, `UInt64` | `i64` |
| `float` | `f64` |
| `Float32` | `f32` |
| `Int8` to `Int32`, `UInt8` to `UInt32` | `i32`, sign- or zero-extended |
| everything else | `i32`: a pointer into linear memory, or a tag's code |

A tag without a payload is its own code, an odd number, so it is never on the heap, and so is a tag whose payload is
unit, `#some()`, or one that packs a small payload above its code, `#some(true)`
([Value representation](./memory-management#value-representation)). Everything else on the heap (strings, lists, records, tuples, tags with payloads, arrays and closures) is a block of linear memory with a
reference count in front of it. Memory is `memory32`. A 64-bit address space only matters past 4 GB of heap, and it
would double the size of every pointer.

# Memory

A Nanyx program manages its own linear memory: an allocator of its own (`WasmAllocator.fs`), with free lists by size,
and [reference counting](./reference-counting) in the style of Perceus. The compiler inserts each `dup` and `drop`, so
a block is freed as soon as nothing refers to it. When a function takes apart a value it holds the only reference to
and builds one of the same size, it reuses the block in place. An array that nothing else holds is mapped, filtered and
sorted in its own block.

It doesn't use WasmGC, the host's garbage collector. Reuse in place and freeing at a known point are what make
functional code fast here, and a garbage collector gives up both. It would also need a runtime with GC support, which
the console runtimes and some embedders don't have. [Memory management](./memory-management) gives the layouts, the
object header and the allocator.

# Functions and closures

- **Direct calls.** A call of a known function is a `call`, and a call in tail position is a `return_call`, from
  WebAssembly's tail-call extension, or, when a function calls itself, a jump back to its start. So a recursive loop runs in constant stack, and so does a loop of functions that
  call each other ([Tail calls](./tail-calls)).
- **Closures.** A function value is a block holding the slot of its function in the module's function table, then
  the values it captured. A call through it is a `call_indirect` (a `return_call_indirect` in tail position), typed
  by the values it passes. A closure that captures nothing is the same block every time, so it lives in the data
  segment and is never counted.
- **Contexts.** A function that requires contexts takes their members as closures. Most calls pass members known when
  the call is compiled, so the function is specialised on them and calls them directly ([Context calls](./context-calls)).

# Matches

A `match` is a chain of `if`s, one for each arm, each testing the arm's patterns
(`CoreIrEmit`, with `CoreIrEmitArms`). An arm whose patterns always match, such as `| _ ->` or a name, is taken without
a test, and the arms after it, which can never be reached, aren't emitted.

The parser makes each alternative of an arm, `| "a" | "e" -> body`, an arm of its own with the body they share. Arms
next to each other with the same body, whose patterns bind nothing, are tested together with one condition, an
`i32.or` of theirs, and the body is emitted once. When they test one scrutinee against int or `char` literals, the
test is one comparison where that is less work:

- **A range**, when the literals are every value from the least to the greatest: `value - least <= greatest - least`,
  compared unsigned, so a value below the least wraps round to a large one.
- **A bit of a mask**, when there are at least four of them, all less than a word's width apart: the value is in the
  mask's range, and bit `value - least` of the mask is set. `| "a" | "e" | "i" | "o" | "u"` is one such test.

Alternatives that bind names ([#4044](https://github.com/nanyx-lang/nanyx/issues/4044)), and a `br_table` for a match on many distinct literals ([#4045](https://github.com/nanyx-lang/nanyx/issues/4045)), are not done yet.

# Which features it uses

The backend writes WebAssembly 2.0's numeric, variable, memory and control instructions, plus `return_call` and
`return_call_indirect`. It writes no SIMD, no reference-type instructions, no passive segments, no exceptions and no
GC types. Fewer features means more runtimes run the module, and the compiler's own assembler stays small.

Two things that other features could have given are built another way:

- **Async without stack switching.** A function that can wait is compiled to a state machine: its frame is a block on
  the heap, and it has an entry that carries on from where it stopped ([Async](./async)). WebAssembly's stack
  switching could replace that once runtimes widely support it
  ([#2164](https://github.com/nanyx-lang/nanyx/issues/2164)).
- **Crashes are traps.** A crash, a deferred error the program reaches, and running out of memory each stop the
  program with a trap. The runtime then reads the stack from markers the code keeps, and maps it back to the source
  through a table of places ([Crash stacks](./crash-stacks)).

# Talking to the host

Whatever a program reads from or writes to the world goes through an import:

- **The runtime's own imports**, under `nanyx run`, `nanyx test` and the HTTP host: `nanyx:async` to wait,
  `nanyx:http` for requests, `nanyx:tcp` for connections, and `nanyx:debug` for `dbg`. The runtime writes and exits
  through WASI preview 1's `fd_write` and `proc_exit`.
- **A host's own imports.** A host package declares foreign functions with `@extern` and provides contexts on them
  ([Foreign functions](./foreign-functions), [Hosts](./hosts)).
- **WASI 0.3, in a component.** The console host's and the HTTP host's component roots provide the same contexts on
  `wasi:cli`, `wasi:http` and the rest, so the program itself is the same either way ([Components](./components)).

Recording a run, replaying a trace, and the debugger's probes all hook in at this boundary or just inside it
([Recording](./recording), [Debug probes](./debug-probes)).

# Where it runs

| What | Runtime |
|------|---------|
| `nanyx run`, `nanyx test`, the HTTP host under `nanyx run` | [Wasmtime](https://wasmtime.dev), embedded in the .NET runtime through wasmtime-dotnet |
| The [playground](./playground) | The browser's own WebAssembly engine. The compiler runs there too, as .NET compiled to WebAssembly (`browser-wasm`) |
| `nanyx build`, `nanyx wasm` | Whatever runtime you give the `.wasm` file to. It has no debug probes, and writes `dbg` itself |
| A component | Any WASI 0.3 runtime, such as `wasmtime run` and `wasmtime serve` |
| `nanyx build --native` | The native runner, a Wasmtime of its own that the component, compiled ahead of time, is appended to ([Native executables](../work-in-progress/native-executables)) |

A component starts as the same core module with a component root, and the componentizer, a Rust crate compiled to
WebAssembly and run on the Wasmtime the runtime already embeds, wraps it. So building a component needs no Rust
toolchain ([The componentizer](./components#the-componentizer)).

Under `nanyx run` the runtime also turns a trap into a message (`WasmRunner.describeFault`), can profile a run with
Wasmtime's guest profiler (`--profile`), and can check a program's memory as it runs (`--check-memory`), stopping at a
block freed twice or used after it was freed ([The `nanyx` command](./command-line)). The tests run every program with
those checks, so a leak fails a test, and compare the work programs do rather than the time they take.
