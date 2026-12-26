---
title: "Components"
description: "Design: `nanyx build` writes WASI 0.3 components, and the console and HTTP hosts target the standard wasi:* interfaces"
order: 4
---

> **Stages 0 to 5 are built** and described on [Components](../deep-dives/components) in Deep dives: the core module,
> the componentizer, both hosts' component roots, the callback ABI and a program's own exports and imports. What is left
> here is the research and design that the last stage, one root per host, still rests on, and what is still open.

This page is the design for [#2182](https://github.com/nanyx-lang/nanyx/issues/2182): emitting WebAssembly components
that target WASI 0.3, so that what `nanyx build` writes runs under Wasmtime, or any runtime that implements WASI 0.3, and
not only under `nanyx`'s own runtime. The page sets out what was found, the [design](#design) the maintainer settled on
2026-11-21, what is still [open](#open-questions), and the [plan](#plan).

# What was found

All of this was checked on 2026-11-21, from the sources linked and from a spike that wasn't merged.

## WASI 0.3

- **0.3 is out, and on a release train.** [v0.3.0](https://github.com/WebAssembly/WASI/releases/tag/v0.3.0) was tagged
  on 2026-06-11, then 0.3.1 on 2026-08-11 and 0.3.2 on 2026-10-13. A new 0.3.x comes every two months
  ([Release.md](https://github.com/WebAssembly/WASI/blob/main/docs/Release.md)).
  - 0.3.1 adopted the component model's `map<K, V>` and made no change to WIT beyond a doc comment.
  - 0.3.2 changed only version numbers.
  - The interfaces a host needs have been stable since 0.3.0.
- **It has six proposals:** cli, clocks, filesystem, http, random and sockets.
- **WASI 0.3 is built on the component model's own async.** It uses `async func`, `stream<T>` and `future<T>`.
  - Each I/O operation is one `async func`, where 0.2 had a `pollable` and pairs of start and finish calls.
  - Bytes move through streams. For example, `wasi:cli/stdout` is `write-via-stream: func(data: stream<u8>) -> future<result<_, error-code>>`.
- **Wasmtime runs it by default.**
  - Wasmtime 46 is the first release that supports WASI 0.3.0 and enables the component model's async by default
    ([RELEASES.md](https://github.com/bytecodealliance/wasmtime/blob/release-46.0.0/RELEASES.md)).
  - The latest release is 51.0.0 (2026-11-20). It still vendors the WIT at `@0.3.0`. Its linker matches `0.3.x`
    versions semver-compatibly, so a component built against `@0.3.0` runs on any later 0.3 host.
  - `wasmtime run` looks for 0.3's `wasi:cli/run` export first. `wasmtime serve` runs the `wasi:http/service` world.
    Neither needs a flag.
  - Wasmtime 43 to 45 implement only a release candidate and can't run a 0.3.0 component
    ([component-docs](https://github.com/bytecodealliance/component-docs/blob/main/component-model/src/running-components/wasmtime.md)).

## Running components from .NET

**The embedding we use can't run a WASI 0.3 component, and the next version can't either.**

- **wasmtime-dotnet 48.0.2**, which `Nanyx.Compiler.Runtime` referenced when this was written (it references 51.0.2 now), has no component API.
  - Its `Config` has only `WithComponentModel`.
  - The native library it ships does export Wasmtime's component C API (`wasmtime_component_*`), but it contains no
    WASI 0.3 at all. Every `wasi:` interface name in it is `@0.2.12`.
- **wasmtime-dotnet 50.0.1**, the latest on NuGet (2026-11-05), adds `Component`, `ComponentLinker`,
  `ComponentInstance`, `ComponentFunction` and `ComponentValue`.
  - `ComponentLinker` offers `AddWasiPreview2()` and nothing for 0.3.
  - Host functions are synchronous callbacks over `ComponentValue`, which has no stream or future.
  - The binding turns the component model's async off in every `Config`, because "Wasmtime's async implementation isn't
    compatible with .NET" ([commit 4aac1a5](https://github.com/bytecodealliance/wasmtime-dotnet/commit/4aac1a5958f4da2dadca4ae84e16004516372dd6)).
- **Wasmtime's C API (v51)** has components, `*_async` calls (Rust async on fibers, not the component model's streams),
  and `wasmtime_component_linker_add_wasip2` and `add_wasi_http`, both preview 2.
  - It has no WASI 0.3 adder, and no API for stream or future values
    ([headers](https://github.com/bytecodealliance/wasmtime/tree/v51.0.0/crates/c-api/include/wasmtime/component)).
  - Calling the C API directly instead of through wasmtime-dotnet would gain nothing for 0.3.
- **The `wasmtime` CLI** runs 0.3 components today, with no flags.

So, inside one .NET process, `nanyx run` can run core modules, and preview 2 components synchronously on
wasmtime-dotnet 50. Running a 0.3 component in-process would take one of these:

- adding WASI 0.3 to Wasmtime's C API and to wasmtime-dotnet, upstream;
- a native library of our own, in Rust on the `wasmtime` and `wasmtime-wasi` crates;
- the `wasmtime` CLI as a child process.

# Design

## Scope: components from `nanyx build` only

**`nanyx build` writes components; every other tool keeps core modules.** `nanyx run`, `nanyx test`, the debugger and
the profiler run core modules on wasmtime-dotnet, as today, keeping probes, the profiler, named crash stacks, `dbg`
interleaving and a fresh instance per test or request. No embedding runs WASI 0.3 in a .NET process yet
([Running components from .NET](#running-components-from-net)), and this is the one choice that works today.

**Each host has two roots.** Its manifest names a component root and its world beside the core root:

```nanyx fragment
host = (
  root = "cli.host"
  prelude = "cli.prelude"
  component = (root = "cli.host.wasi", world = "nanyx:console/command", library = "nanyx:console/library")
)
```

- **The component root is written against `wasi:*`.** It provides no context the core root doesn't, which the compiler
  checks (`NYX0275`), and may provide fewer, until a runtime serves their WASI interface (`KeyValue`,
  [#3406](https://github.com/nanyx-lang/nanyx/issues/3406)). Programs and libraries see only contexts, so they never know which root they ran on.
- **`nanyx build` writes a component** when the host has a component root, and `--core` writes a core module.
  `nanyx run` always runs the core root.
- **CI tests the component roots** by building the examples as components and running them under `wasmtime run` (46 or
  later) in the Compiler workflow. That is the one place a native Wasmtime CLI is needed.
- **The core roots go once an embedding runs 0.3 in process** (stage 6). Whether Wasmtime's C API and wasmtime-dotnet
  will add WASI 0.3 is a question for upstream; if the answer is no, or slow, a native library of our own on the `wasmtime` and
  `wasmtime-wasi` crates is the fallback.

Two alternatives were rejected: running components everywhere through the `wasmtime` CLI loses every in-process tool
and makes each user install Wasmtime, and a component-model runtime of our own in .NET duplicates Wasmtime.

## Which hosts, and which imports

Each import of the console and HTTP hosts maps onto a WASI 0.3 interface, or onto nothing:

| Import today | In a component | Notes |
|---|---|---|
| `fd_write`, `fd_read` on 0, 1, 2 (`Console`) | `wasi:cli/stdin`, `stdout`, `stderr` | Streams of bytes: write by `stream.write`, read by `stream.read` |
| `args_*`, `environ_*` (`Env`) | `wasi:cli/environment` | `get-arguments`, `get-environment` |
| `proc_exit` (`Env`, crashes) | `wasi:cli/exit` | `exit-with-code` |
| `path_open`, `fd_pread`, `fd_readdir`, … (`FileSystem`) | `wasi:filesystem/types`, `preopens` | `descriptor` is a resource. `read-via-stream`, and `read-directory` is a `stream<directory-entry>` |
| `clock_time_get` (`Clock`) | `wasi:clocks/monotonic-clock`, `system-clock` | `wait-for` is the `sleep` that `Clock` lacks |
| `random_get` (`Random`) | `wasi:random/random` | `get-random-bytes` |
| `nanyx:http` `send`, `receive` (`Http`) | `wasi:http/client` | `send: async func(request) -> result<response, error-code>`. Bodies are streams |
| `nanyx:serve` (HTTP host's entry) | export `wasi:http/handler` (world `wasi:http/service`) | `handle: async func(request) -> result<response, error-code>`. `wasmtime serve` runs it |
| `nanyx:debug` probes | none | Only a debug build the runtime runs has them, so never a component |
| `nanyx:debug` `dbg` | `wasi:cli/stderr` | A build written to a file already writes `dbg` to stderr itself |
| a terminal's raw mode and size (`Terminal`, not built) | none | WASI 0.3's `terminal-*` interfaces only say whether a stream is a terminal |

- **The console host's component root uses `wasi:*` alone.** Everything it provides has an equivalent. `dbg` writes to
  stderr, and probes never apply.
- **A context with no WASI equivalent is a compile error in a component build.** The component root doesn't provide
  it, so a program that needs it, such as `Terminal` once it is built, is an error naming the context when it is built
  as a component. That is the capability check doing its job, as for the browser host's missing `FileSystem`. There is
  no `nanyx:*` WIT interface for it, which would make the component non-portable without saying so.
- **The HTTP host's component root is in the world `wasi:http/service`,** with `Log` on stderr. It doesn't provide
  `Env`: the `service` world has no `wasi:cli/environment`, and importing it beyond the world would tie the component to
  hosts that happen to provide it. Configuration comes in through `init` (see [Serving HTTP](./hosts#serving-http)).
- **One request at a time per instance, and instances reused in turn.** `wasmtime serve` lets a 0.3 component handle
  up to 16 requests at once in one instance, which would have them share its memory, and so its crashes. So the
  component raises backpressure (`backpressure.inc`) while it serves a request, and the host gives it no second one
  until it is done. It doesn't stop the host reusing the instance for the next request, which `wasmtime serve` does up
  to 128 times: the program runs afresh for each, its cached values set up and torn down by its start function, so
  nothing it computes carries over, but a request that crashes ends the instance. That is the default; strict isolation
  is `wasmtime serve --max-instance-reuse-count 1`, a fresh instance per request, as `nanyx run` gives (settled
  2026-11-22).
- **The runtime's own imports follow the target.** On a component, the compiler's crash, deferred-error and `dbg` writes
  use `wasi:cli/stderr`, and its exits use `wasi:cli/exit`, not `fd_write` and `proc_exit`.
- **The console host's world is its own, `nanyx:console/command`:** `wasi:cli/command@0.3.0` with
  `wasi:http/client@0.3.0`, which `wasi:cli/command` doesn't import. A component imports only what the program uses, so
  one that makes no requests is a `wasi:cli/command` component; one that does needs a runtime with `wasi:http`, as
  `wasmtime run -S http` is.
- **The WIT is `@0.3.0`.** Every 0.3 host accepts it, since later 0.3.x versions are compatible, and nothing a host needs
  changed after it.
- **The playground keeps its own host.** Browsers don't run components, so `nanyx.playground.host` is unaffected
  ([#2150](https://github.com/nanyx-lang/nanyx/issues/2150)).

# Open questions

- **Contexts for a user component's exports under the HTTP host.** User components (stage 5) are built and described in
  [A program's own exports](../deep-dives/components#a-programs-own-exports). The HTTP host's component roots have no
  `provide` yet, so under that host an export that requires a context is `NYX0237`.

- **`Console` and `FileSystem` in a component wait by blocking** (settled 2026-11-26). Their functions don't require
  `Async`, so a write to stdout, a read of stdin and a file's calls block the instance, as they block its thread on the
  core root. Letting them run while other tasks do waits for async streams
  ([Concurrency and crash boundaries](./concurrency-and-crash-boundaries)).
- **Requests at once in one instance.** An instance serves one request at a time, and others in turn. Whether requests
  may interleave in one instance, and so share its memory and crashes, once the callback ABI lets them, belongs with
  tasks and processes on [Concurrency and crash boundaries](./concurrency-and-crash-boundaries#3-tasks-and-processes).
- **Running 0.3 in process (stage 6).** Whether Wasmtime's C API and wasmtime-dotnet will add WASI 0.3, or we build a
  native library of our own.

# Plan

Each stage is an issue. Stages 0 to 5, the componentizer ([#2236](https://github.com/nanyx-lang/nanyx/issues/2236)),
console components and files in them ([#2237](https://github.com/nanyx-lang/nanyx/issues/2237)), the HTTP client
([#2238](https://github.com/nanyx-lang/nanyx/issues/2238)) and service ([#2239](https://github.com/nanyx-lang/nanyx/issues/2239)),
async components ([#2240](https://github.com/nanyx-lang/nanyx/issues/2240)) and user components
([#2241](https://github.com/nanyx-lang/nanyx/issues/2241), [#2326](https://github.com/nanyx-lang/nanyx/issues/2326)),
are done ([Components](../deep-dives/components)). One is left:

| Stage | What it builds | What users can do then |
|---|---|---|
| 6. One root per host ([#2242](https://github.com/nanyx-lang/nanyx/issues/2242)) | Run 0.3 components in `nanyx run`, once an embedding supports it (upstream or our own), and delete the core roots | One implementation of each host |
