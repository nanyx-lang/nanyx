---
title: "Executable size"
description: "What the published nanyx is made of, what each way of shrinking it saves and costs in startup, and the order to try them in"
order: 41
---

A release of `nanyx` is 68–73 MB to download for each platform, and about 190 MB once unpacked. This page breaks that
down, measures each way of making it smaller against what it does to startup, and recommends an order. Nothing on it
is built yet: the publish step in `.github/workflows/compiler.yml` is unchanged, and the choice of what to do is open.

The publish is a self-contained, single-file executable with ReadyToRun and no trimming. ReadyToRun is there for
startup: a command lasts about a second, and without it the JIT spends much of that compiling the compiler. Every
option below is weighed against that.

# How it was measured

On 2026-12-03, at 0.70.0's sources, on a Windows 11 desktop with .NET SDK 10.0.404, for `win-x64`, publishing as the
workflow does (`--self-contained`, `PublishSingleFile`, `PublishReadyToRun`, `IncludeNativeLibrariesForSelfExtract`,
`DebugType=none`) and changing one property at a time. The download size is a zip of the publish folder without its
`.xml` files, which the workflow deletes. Startup is `nanyx check` and `nanyx run` on a one-line script that prints a
string, after one warm-up run: the median of 15 runs, with the variants interleaved so that background load falls on
them alike. The absolute times are this machine's and are higher than the workflow comment's; the differences between
rows are what matter, and differences under about 50 ms are noise.

The SDK doesn't count `PublishTrimmed`, `TrimMode` or the ReadyToRun properties as inputs of its incremental steps, so a
publish that changes only them reuses the last one's `obj/<config>/<tfm>/<rid>/R2R` and `linked` folders. Delete them
between publishes, or the numbers are the previous configuration's.

# What it is made of

| Part | On disk | Zipped | Notes |
| --- | ---: | ---: | --- |
| `nanyx.exe`, the bundle | 149.4 MB | 62.7 MB | everything below but the last three rows |
| — the .NET runtime | 74.9 MB | | framework assemblies and the CLR's native libraries, as the runtime pack has them |
| — Wasmtime's native library | 21.1 MB | 7.9 MB | `wasmtime.dll`, extracted to a temporary folder on first run |
| — the compiler's assemblies, FSharp.Core and Consolo | 27.4 MB | | 13 MB of it IL; ReadyToRun more than doubles each (`NanyxCompiler.dll` 5.6 → 13.1 MB) |
| — the language server's stack | 15.0 MB | 5.5 MB | OmniSharp, Newtonsoft.Json, System.Reactive, MediatR, Microsoft.Extensions.*: 24 assemblies, 7.2 MB of IL, used only by `nanyx lsp` |
| `checked-library.bin` | 40.2 MB | 13.1 MB | the checked standard library and shipped packages |
| `lint-builds/` | 1.8 MB | 0.2 MB | the official linter's lint build |
| `packages/` | 0.6 MB | | the shipped packages' sources |
| **Total** | **192 MB** | **76.2 MB** | |

The rows under the bundle are from a folder publish of the same build. Inside the bundle, ReadyToRun is not per
assembly: since .NET 7 the SDK turns `PublishReadyToRunComposite` on whenever `PublishSingleFile` and `PublishReadyToRun`
both are, so the bundle holds one composite image, `nanyx.r2r.dll` (75.8 MB of native code for the framework and the
compiler together), and every assembly's IL beside it. That is why per-assembly settings such as
`PublishReadyToRunExclude` change nothing in the bundle.

So the download is three things in roughly equal measure: the runtime and the native code ReadyToRun adds, Wasmtime, and
the checked library. The shipped packages and lint builds are too small to matter.

# The options, measured

| Configuration | `nanyx.exe` | On disk | Download | `check` | `run` |
| --- | ---: | ---: | ---: | ---: | ---: |
| Today: composite ReadyToRun | 149.4 MB | 192.0 MB | 76.2 MB | 1,092 ms | 1,289 ms |
| No ReadyToRun | 111.2 MB | 153.8 MB | 60.4 MB | 1,396 ms | 1,951 ms |
| Per-assembly ReadyToRun (`PublishReadyToRunComposite=false`) | 134.1 MB | 176.7 MB | 70.7 MB | 1,146 ms | 1,436 ms |
| Per-assembly, language server's stack left to the JIT | 126.4 MB | 169.0 MB | 67.3 MB | 1,194 ms | 1,378 ms |
| `EnableCompressionInSingleFile` | 65.6 MB | 108.2 MB | 73.6 MB | 1,285 ms | 1,513 ms |
| **Trimmed, `TrimMode=partial`** | **104.7 MB** | **147.3 MB** | **57.6 MB** | **1,049 ms** | **1,313 ms** |
| Trimmed partial, per-assembly ReadyToRun | 95.8 MB | 138.4 MB | 54.0 MB | 1,088 ms | 1,388 ms |
| Trimmed partial, per-assembly, language server's stack JIT | 90.3 MB | 132.9 MB | 51.4 MB | ≈ the row above | |
| Trimmed partial and compressed | 47.7 MB | 90.3 MB | 55.9 MB | 1,217 ms | 1,428 ms |
| Trimmed partial, per-assembly and compressed | 44.1 MB | 86.7 MB | 52.3 MB | ≈ the row above | |
| Trimmed, `TrimMode=full` | 87.5 MB | 130.1 MB | 50.6 MB | about 10 s | |

## Trimming

`TrimMode=partial` trims only the assemblies that declare themselves trimmable, which here means the framework: its IL
goes from 65 MB to 26 MB, and `System.Private.CoreLib` alone from 15.3 MB to 3.1 MB. The compiler, FSharp.Core and the
third-party assemblies are kept whole, so the reflection the checked library is read with still finds what it needs.
`Nanyx.Browser.csproj` trims the same way for the playground, for the same reason.

It is the one option that is smaller with no cost in startup: 18.6 MB off the download, 45 MB off the disk, and `check`
and `run` within noise of today. The trimmed build passed what the
workflow's smoke test does (a script runs, `nanyx new` makes a package that runs, a script with `::linter nanyx.lint`
checks), `nanyx format`, the fizzbuzz example, and a language-server session that initialized and published diagnostics
for an opened file.

The trimmer reports 46 warnings. Nine are `IL2104`s, one for each third-party assembly with trim warnings of its own
(FSharp.Core, Wasmtime.Dotnet, Newtonsoft.Json, MediatR, Microsoft.VisualStudio.Threading and four OmniSharp
assemblies), and four are `IL2040`s in FSharp.Core. Of the rest, 28 are in `BinaryData` (reflection and `MakeGenericType`
over the checked library's types), two in `Compiler`, two in `KeyValueImport.Store`
(System.Text.Json without a source-generated context) and one in `GuestProfilerApi`. In partial mode none of those
assemblies is trimmed, so the warnings describe risks that partial trimming doesn't take, but they need either fixing or
a `NoWarn` with a comment saying why.

`TrimMode=full` trims everything, including FSharp.Core and Nanyx's own assemblies. Everything still runs, but every
`check` takes about 10 s instead of about 1 s: the checked library no longer reads back, and the compiler quietly checks
the standard library from source instead. Rooting Nanyx's own assemblies (`TrimmerRootAssembly`) doesn't fix it, which
points at what the reader needs from FSharp.Core's collections. Full trimming waits on `BinaryData` declaring what it
reads by reflection.

## ReadyToRun

ReadyToRun stays. Without it the download is 16 MB smaller, but `check` is 300 ms slower and `run` 650 ms, as the
workflow comment says.

Today's composite image is the fastest ReadyToRun form here. Turning composite off, so that the framework keeps the
runtime pack's own precompiled code and only the compiler's assemblies are compiled, saves 5.5 MB of download and costs
about 50 ms on `check` and 150 ms on `run`. Leaving the language server's stack to the JIT on top of that saves another
3.4 MB and makes no difference to `check` or `run`, which never load it; it would make `nanyx lsp` start slower, once
per editor session.

## Compression

`EnableCompressionInSingleFile` compresses each assembly in the bundle and decompresses it into memory on every start.
It halves the executable on disk, but the release archives are compressed already, so the download only shrinks by
2.6 MB (1.7 MB on top of trimming), and every command starts 150–200 ms later. It is worth it only if the unpacked size
matters more than startup, which for a tool started once a command it doesn't.

## Native AOT

Native AOT would replace the runtime, the JIT and ReadyToRun with one natively compiled executable, and would be the
smallest and fastest-starting form. It isn't feasible today:

- `BinaryData`, which reads the checked library, builds its readers with `DynamicMethod` and `MakeGenericType` over types
  it finds at run time. Native AOT can't generate code at run time, so the reader has to become code written or
  generated ahead of time.
- The language server's stack is built on dependency injection and reflection (OmniSharp, MediatR, Newtonsoft.Json),
  which the trimmer already flags.
- Wasmtime.Dotnet reports trim warnings of its own, and its native library would still ship beside the executable.

The AOT publish itself couldn't be tried on the machine measured, which has no C++ linker, so this list comes from the
trimmer's warnings and the code, not from the AOT compiler.

# Large things that ship but are rarely needed

- **The checked library**, at 40 MB on disk and 13 MB of the download, is the largest file after the executable. Most of
  it is likely the copies of other modules' types that each module holds, since no part of the file refers into
  another (see `CheckedLibrary` in `CheckedLibrary.fs`). A format that shares them, or compresses each part, would make
  it smaller without touching the executable; it needs its own investigation, which should also measure how long the
  first import takes to read.
- **The language server's stack**, 15 MB on disk and 5.5 MB of the download, which only `nanyx lsp` uses. It is also
  the main source of trim warnings and one of the blockers for Native AOT. A language server written over
  System.Text.Json's JSON-RPC, without OmniSharp, would remove it; that is a large change for the size it saves.
- **Wasmtime's native library**, 21 MB on disk and 7.9 MB of the download, is the official build with every feature on.
  A build of Wasmtime's C API with only the features Nanyx uses (it does use the text format, through
  `Module.FromText`) could be smaller, but would mean building Wasmtime for each of the five platforms in CI. Not
  measured.

# Recommended order

1. **Trim with `TrimMode=partial`.** One property, 18.6 MB off the download (76 → 58 MB) and 45 MB off the disk, with
   no cost in startup. Deal with the trimmer's warnings, and keep the smoke test's linter check, which is what shows the
   checked library and lint build still load.
2. **Make the checked library smaller.** Up to 13 MB of the download and 40 MB of the disk, and the first import may
   get faster too. File an issue to find out what fills it.
3. **Leave ReadyToRun as it is.** Composite is the fastest form measured; per-assembly saves a few megabytes for a
   startup cost, and none saves more but costs more still.
4. **Don't compress the bundle.** Little off the download, a lot onto every start.
5. **Later, if size still matters:** replace the language server's stack, then look at a trimmed Wasmtime build. Native
   AOT comes after both, and after `BinaryData` stops generating code at run time.
