---
title: "Native executables"
description: "nanyx build --native: a program as one executable that runs without nanyx, still in Wasmtime's sandbox, and what is left to do"
order: 47
---

`nanyx build --native` writes a program as a native executable: one file that runs without `nanyx`, .NET or Wasmtime
installed, and starts at once. The first step is built: the runner, the flag, and a CI check on Linux. A release
doesn't ship the runner yet, so only a `nanyx` built from source with it can write one. This page says how it works and
what is left.

# How it works

The executable is the **native runner**, a small Rust program on the `wasmtime`, `wasmtime-wasi` and
`wasmtime-wasi-http` crates (`compiler/Nanyx.NativeRunner`), with the program appended to it:

1. `nanyx build --native` writes the program's WASI 0.3 component as `nanyx build` does, to `out/<package name>.wasm`.
2. It runs `nanyx-native-runner bundle <component> <executable>`. The runner compiles the component with Cranelift, as
   `wasmtime compile` does, and writes a copy of itself with the compiled component after it, then its length and the
   marker `NYXNATV1`.
3. Run, the executable finds the marker at its own end, loads the compiled component with the same engine
   configuration, and calls its `wasi:cli/run`. Without a marker, it is the tool that writes executables.

So the program is the same component that `wasmtime run` runs, and nothing in the compiler's backend changes. Nanyx
still [compiles to WebAssembly and to nothing else](../deep-dives/webassembly).

The runner gives the program what `nanyx run` does: its arguments, environment and standard streams, and the current
directory as `.` and by its absolute path. It links the WASI 0.3 interfaces of `wasi:cli/command` and `wasi:http`'s
client, so it runs a program of the console host's world, `nanyx:console/command`. A crash writes its message and stack
itself, as it does in any component, and the executable exits with 1; another trap, such as running out of stack, is
one line on stderr.

# The sandbox is kept

The program is still WebAssembly in Wasmtime, so it can do nothing its imports don't let it:

- It reaches the file system only through the directories the runner opens for it, the current directory and those in
  it. A read of `/etc/hostname` gives `#permissionDenied`.
- It has no imports but WASI's, so it has no way to call native code or open a socket the runner doesn't give it.
- Its memory is its own linear memory, bounds-checked by Wasmtime as under `nanyx run`.

A backend that wrote native code itself, from the core IR, would lose this: the compiler would then have to enforce
what Wasmtime enforces now. That is one reason this step comes first.

# What it gains

Measured on 2026-12-18, on a Linux container with 4 cores, at `main` `accdca5`:

| | Native executable | `nanyx run`, compile server warm, build kept |
|---|---|---|
| `examples/racers` | 0.07 s | 0.32 s |
| `examples/greeter` | 0.015 s | |

It starts faster because there is no .NET to start and nothing to compile: under `nanyx run`, Wasmtime compiles the
module with Cranelift on every run. Once running, the code is the same Cranelift output as under `nanyx run`, so a
program that runs for long gains little. The executable is about 20 MB, almost all of it the runner, whatever the
program.

# What is left

1. **Ship the runner.** Build `nanyx-native-runner` for each of the five platforms a release publishes for
   (`win-x64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`), on a runner of each, and put it beside `nanyx` in
   the release archives. Until then, `--native` says this `nanyx` has no runner.
2. **macOS signing.** An Apple Silicon executable must be signed, and appending bytes after a signed one may break its
   signature. Either sign the executable ad hoc once written, or put the program in a section of its own, as
   `deno compile` moved to. To be tried on a Mac.
3. **A smaller runner, and other platforms' executables.** The runner carries Cranelift so that it can compile. A
   runner that only loads compiled components is much smaller ([Wasmtime's minimal
   build](https://docs.wasmtime.dev/examples-minimal.html)). With one such runner per platform shipped, the compiling
   runner could compile for any of them (`--target`), so one machine builds every platform's executable.
4. **Servers.** A program under the HTTP host is a component of `wasi:http/service`, which has no `wasi:cli/run`, and
   `--native` refuses it. The runner could serve it as `wasmtime serve` does.
5. **More directories.** `nanyx run --allow-dir` lets a program reach other directories. A native executable has no
   flags of its own, since its arguments are the program's: the directories could be fixed when it is built, or named
   in an environment variable.

# Open questions

- **How much faster would native code be?** The other ways to a native executable are to translate the module to C
  (`wasm2c`) or to add a second backend that writes C or LLVM from the core IR, as Koka and Lean write C. Both drop the
  sandbox, and the second means two backends. Before deciding, measure how far Cranelift's code under Wasmtime is from
  native code on programs that run for long.
- **The compiler's own speed** is a separate matter: the compiler is .NET, not a Nanyx program, so this doesn't change
  it. Native AOT for `nanyx` itself is on [Executable size](./executable-size).
