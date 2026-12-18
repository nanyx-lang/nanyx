---
title: "Releases"
description: "How the compiler is built for each platform, released on GitHub, and picked up by Scoop, Homebrew and the VS Code extension"
order: 21
---

How to install the compiler is on [Installation](../getting-started/installation). This page says how a release is
made and how it reaches users. The package managers still to come are issues: an apt repository
([#2734](https://github.com/nanyx-lang/nanyx/issues/2734)) and an install script
([#2737](https://github.com/nanyx-lang/nanyx/issues/2737)), and so is signing the binaries
([#2740](https://github.com/nanyx-lang/nanyx/issues/2740)).

# The binaries

The `Compiler` workflow (`.github/workflows/compiler.yml`) publishes `nanyx` for five runtime identifiers:
`win-x64`, `linux-x64`, `linux-arm64`, `osx-x64` and `osx-arm64`. It builds them on a push to `main`, and on a run of
a branch only when the branch's version is new, with no `compiler/<version>` tag yet, as a release PR's is. Its
`Version` job reads the version and looks for the tag, and the publish jobs wait for it. Each build is self-contained and a single file, so
no .NET runtime is needed. It is compiled ahead of time with ReadyToRun, so that a command doesn't spend its first
second JIT-compiling the compiler; in a single-file publish the SDK makes that one composite image of the framework and
the compiler, which starts faster than one image per assembly. It is trimmed, but only the framework, as the
[playground's](./playground) is (`TrimMode` `partial`): the checked library is read by reflection over the compiler's
and FSharp.Core's types, so those, and the other packages' assemblies, are kept whole. Trimming takes about 19 MB off
the download and costs no startup. It also turns off System.Text.Json's reflection-based `JsonSerializer`, so the
compiler and its runtime read and write JSON with `JsonDocument`, `JsonNode` and `Utf8JsonWriter` instead. The sizes, and
what other ways of shrinking the binary would cost, are on [Executable size](../work-in-progress/executable-size). It is packed as `nanyx-<version>-<rid>.zip` on Windows and `nanyx-<version>-<rid>.tar.gz`
elsewhere. An archive holds the executable, `nanyx.exe` or `nanyx` (with its executable bit set), and beside it the
files the compiler reads from there: the checked standard library and `packages/`, the
[packages the compiler ships](../standard-tools/hosts#packages-the-compiler-ships) as source directories
([Shipped packages](./shipped-packages)).

Each archive also holds the native runner, `nanyx-native-runner.exe` or `nanyx-native-runner`, which
`nanyx build --native` appends a program to ([Native executables](../work-in-progress/native-executables)). It is Rust,
not .NET, so the publish jobs can't build it: the `Native runner` jobs build it on a machine of each platform, and each
publish job puts its platform's beside `nanyx`. Each of those jobs first checks its runner, by writing the greeter
example as an executable and running it, with the component and what `nanyx run` prints for it from the
`Native runner sample` job. `osx-x64`'s is built on an Apple silicon machine for Intel, and run under Rosetta.

The workflow smoke-tests the `linux-x64` binary: it runs `--help`, a one-line script, and a package `nanyx new` made,
and the package again as a native executable, so an archive without its packages or its runner, or whose embedded
Wasmtime library didn't survive single-file publishing, fails.

# The release

What a push to `main` with a new version runs. The tests (`Test`, `Wasm tests`) and the `Browser test`, which builds
`nanyx-browser.zip` and `nanyx-demos.zip`, run beside these jobs, and `Release` waits for them too.

```mermaid
flowchart TD
  bump["New version merged to main<br/>(Directory.Build.props)"] --> version["Version untagged, notes from the changelog<br/>(Version)"]
  runner["The native runner, built on each platform<br/>(Native runner)"] --> publish
  version --> publish["Five archives and the shipped .nyxpkg files<br/>(Publish)"]
  publish --> wait["Wait for the tests and the browser test<br/>(Release)"]
  wait --> check["Stop if the tag exists<br/>(Release)"]
  check --> release["Tag compiler/&lt;version&gt;, attach the assets and the notes<br/>(Release)"]
```

Merging a change to the compiler's `<Version>` on `main` is the release. The `Release` job, which runs only on `main`
and after the tests, the browser test, the `Version` job and the publish jobs, tags the commit `compiler/<version>` and attaches the
archives it has just built and tested to a GitHub release named `Compiler <version>`, with the browser build,
`nanyx-browser.zip`, that the docs site's playground runs ([Playground](./playground#the-measurement)), and the demos
it serves, `nanyx-demos.zip`. When that tag
already exists, it does nothing, and releases are queued, not raced, so a second push of the same version sees the
first one's tag. Nothing is rebuilt for a release.

The release's notes are the version's section of the [Changelog](../meta/changelog), with its relative links made
absolute. The `Version` job reads the section on every run whose version is new, on a branch as on `main`, so a version
bump without its section fails before it is merged. What a release PR must change is in `AGENTS.md`, under "Releasing the compiler".

The binaries aren't signed, so macOS quarantines a browser download until the user removes the flag.

## Release timing

The `Release timing` workflow (`.github/workflows/release-timing.yml`) times how long each of the last dozen compiler
releases takes to run `nanyx hello`, as a user would get it: it downloads each release's `linux-x64` archive onto a
fresh `ubuntu-latest` runner of its own, so nothing of the release is cached, and runs it twice: cold, seeding the
shipped packages as a new install does, and then warm. It records both times, and the sizes of the binary and of the
whole install beside it. Its summary has a table of the releases, newest first, and its artifact, `release-timing.csv`,
the same as CSV. It runs after every Compiler run on
`main` that released: a release made with the Actions token fires no `release` event, so it is started by the Compiler
run, and goes on only if the newest release is of the commit that run built. `gh workflow run "Release timing"` runs it
whenever.

Each release runs on a different runner, so the times carry the runners' noise. A change of a few percent between two
releases is within it; what the table shows is the trend, and steps such as ReadyToRun's.

# The shipped packages

Each release also publishes the [packages the compiler ships](./shipped-packages) to the
[package index](./package-index), as any package is published: the publish job packs each directory under `packages/`
with the `nanyx` it has just built, `nanyx pack`, and the release attaches each `<name>-<version>.nyxpkg` beside the
binaries. The job fails, before anything is released, if a package doesn't pack or if fewer packages are packed at the
compiler's version than `packages/` holds.

The index registers each shipped package with this repository, and its sync reads the version from the release's tag
after its `compiler/` prefix, records each package's asset, its SHA-256 and its manifest's `nanyx`, and runs the same
checks as on any release. So a release reaches the index within the hour, and needs no token for the index's
repository. Each shipped manifest gives `repository = "nanyx-lang/nanyx"`, which the sync checks against the
registration, and a `nanyx`: the compiler's major and minor version for a library, `0.85`, and the compiler's version
only for a host or a host library, `=0.85.0`, since they use the compiler's internals. The resolver never chooses one
of those for another compiler.

# Scoop

The bucket is the [`nanyx-lang/scoop-nanyx`](https://github.com/nanyx-lang/scoop-nanyx) repository, with one
manifest, `bucket/nanyx.json`, pointing at the `win-x64` zip.

The bucket's `excavator.yml` workflow runs Scoop's `checkver` every day. When it finds a newer `compiler/<version>`
release, it updates the manifest's `version`, `url` and `hash` and commits the change, so the bucket needs no editing by
hand on a release. A new release reaches Scoop users within a day.

# Homebrew

The tap is the [`nanyx-lang/homebrew-nanyx`](https://github.com/nanyx-lang/homebrew-nanyx) repository, with one
formula, `Formula/nanyx.rb`, pointing at the `osx-arm64`, `osx-x64`, `linux-arm64` and `linux-x64` archives. It installs
an archive whole into the formula's `libexec`, since the binary reads its packages from beside itself, and puts a script
in `bin` that runs it there. On macOS it signs the binary ad hoc as it installs it: the archives are built on Linux,
which can't sign a macOS binary, and Apple silicon runs no unsigned code.

The tap's `Update` workflow runs every day. Its `update-formula.sh` writes the formula for the highest
`compiler/<version>` release, with each archive's SHA-256 as the GitHub releases API gives it, so nothing is downloaded
to write it. The workflow then installs `nanyx` from it and runs a program, on Apple silicon, Intel macOS and Linux, and
commits the formula only if all three pass. The compiler's `Release` job needs no token for the tap. A new release
reaches Homebrew users within a day; `gh workflow run Update --repo nanyx-lang/homebrew-nanyx` brings it sooner.

# The VS Code extension

The extension lists the `compiler/<version>` releases, downloads the archive for the user's platform into its own
storage, and checks at most once a day for a newer one. See
[VS Code extension](../standard-tools/vs-code-extension#finding-the-compiler).
