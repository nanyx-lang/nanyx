namespace NyxCompiler

open System
open System.Collections.Concurrent
open System.IO
open System.Security.Cryptography
open System.Text
open System.Threading

/// What running a linter package needs of the WebAssembly backend and the runtime, which the compiler's core doesn't
/// reference: the CLI, which references both, gives it (see the Linters page in Work in progress).
type LintRunner =
    { /// The lint build whose root is the module `TypedModule`, which type-checked, in WebAssembly's binary format.
      Assemble: TypedModule -> byte array
      /// The lint build in WebAssembly's binary format, compiled once, as a function that lints a module: given the
      /// answers to its questions, it runs the build and gives the bytes of its reports, or why it gave none. Or why
      /// the build can't be run.
      Load: byte array -> Result<(byte array -> Result<byte array, string>) -> Result<byte array, string>, string> }

/// Lint builds of linter packages: a linter's `lint`, passed to the linter host's `run`, as a test build passes its
/// tests to the test host's. A lint build is built once, and kept in the package cache by the SHA-256 of the files it
/// is built from and the compiler's version; and compiled once per process, so that linting a module costs an instance
/// and a call, not a compile, however often the editor asks.
module LintBuilds =
    /// The name of the file a lint build's root is compiled as, in the linter package's directory: no file of its own.
    let rootFile = "__lint.nyx"

    /// The source of the root of a lint build of the linter `linter` declares: a module whose `@entry` is the `lint` its
    /// root module exports.
    let rootSource (linter: LinterDeclaration) =
        $"""import (
  {linter.Root} as linter
  {LinterPackages.analysisPackage}/analysis as (Report)
  {LinterPackages.analysisPackage}/syntax as (Module)
)

@entry
def lint: [Analysis] Module -> list(Report) = {{ m -> linter.lint(m) }}
"""

    /// The linter package of `linter` under the linter host, found in `store`, as its lint build is built; or why the host
    /// can't be read.
    let private underHost (store: PackageStore) (linter: LinterPackage) : Result<Package, string> =
        Package.withHost store linter.Package.Manifest.Root Hosts.lintPackage linter.Package

    /// The compile of the root of the lint build of `linter`, found in `store`, compiled as `rootFile` in its package's
    /// directory, so that its imports name the package's modules; or why the linter host can't be read.
    let rootResult (store: PackageStore) (linter: LinterPackage) : Result<CompileResult, string> =
        underHost store linter
        |> Result.map (fun package ->
            let path = Path.Combine(package.Manifest.Root, rootFile)
            let modules = Package.modules package
            Compiler.compileSourceIn { modules with Files = modules.Files @ [ path ] } Linters.none path (rootSource linter.Declaration))

    /// The SHA-256, in lower-case hexadecimal, of what the lint build of the linter `linter` declares, whose package under
    /// the linter host is `package`, is built from: its root's source, and the path of each source file of the package,
    /// of the packages it depends on and of its host's, relative to its package, with the file's text.
    let private fingerprint (linter: LinterDeclaration) (package: Package) =
        let rec files (package: Package) =
            let own = package.Sources |> List.map (fun file -> Path.GetRelativePath(package.Manifest.Root, file).Replace('\\', '/'), file)
            [ package.Manifest.Name, own ] @ (package.Dependencies @ Option.toList package.HostPackage |> List.collect files)
        let text = StringBuilder(rootSource linter)
        for name, own in files package |> List.distinctBy fst |> List.sortBy fst do
            for relative, file in own |> List.sortBy fst do
                text.Append(name).Append('/').Append(relative).Append('\n').Append(SharedFiles.readText file).Append('\u0000') |> ignore
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant()

    /// Where the lint build whose files have the SHA-256 `sha` is kept in the cache of `store`, for this compiler.
    let cacheFile (store: PackageStore) (sha: string) = Path.Combine(store.Cache, ".lint", Toolchain.version, sha + ".wasm")

    /// The directory beside the compiler that holds the lint builds it ships, each `<sha>.wasm` by the SHA-256 of its
    /// files (see `fingerprint`), and `build`, the build of the compiler that wrote them (`CheckedLibrary.build`). The
    /// compiler's build writes `nanyx.lint`'s there, with its checked library, so that the first lint with the official
    /// linter after an upgrade loads it rather than building it, seconds of work that grows with the rules it implements
    /// (#3261).
    let shippedDirectory = Path.Combine(AppContext.BaseDirectory, "lint-builds")

    /// The file in `directory` (see `shippedDirectory`) that says which build of the compiler wrote its lint builds.
    let private buildFile (directory: string) = Path.Combine(directory, "build")

    /// The lint build whose files have the SHA-256 `sha` in `directory` (see `shippedDirectory`), if it has one and this
    /// build of the compiler wrote it: one another build wrote may not run under this one's runtime.
    let shippedIn (directory: string) (sha: string) : byte array option =
        let file = Path.Combine(directory, sha + ".wasm")
        if File.Exists file && File.Exists(buildFile directory) && SharedFiles.readText(buildFile directory).Trim() = CheckedLibrary.build then
            Some(File.ReadAllBytes file)
        else None

    /// Where the lint build `wasmOf` gives came from.
    type internal Found =
        /// Shipped with the compiler (see `shippedDirectory`).
        | Shipped
        /// Built before, and kept in the package cache (see `cacheFile`).
        | Cached
        /// Built now, and kept in the package cache.
        | Built

    /// How many lint builds this process has built, rather than read from the cache: for tests, which count them.
    let mutable private built = 0

    /// How many lint builds this process has built (see `built`).
    let count () = Volatile.Read &built

    /// Each lint build this process has compiled, by the SHA-256 of its files: the linter it runs, or why it can't be.
    let private loaded = ConcurrentDictionary<string, Lazy<Result<(byte array -> Result<byte array, string>) -> Result<byte array, string>, string>>>()

    /// The lint build of `package`, a linter's package under the linter host, whose files have the SHA-256 `sha`, with
    /// where it came from: shipped with the compiler, the cache of `store`, or built with `runner` and kept there. Or why
    /// it can't be built.
    let internal wasmOf (store: PackageStore) (runner: LintRunner) (linter: LinterPackage) (sha: string) : Result<byte array * Found, string> =
        let file = cacheFile store sha
        match shippedIn shippedDirectory sha with
        | Some wasm -> Result.Ok(wasm, Shipped)
        | None ->
        if File.Exists file then
            Result.Ok(File.ReadAllBytes file, Cached)
        else
            match rootResult store linter with
            | Result.Error reason -> Result.Error reason
            | Result.Ok root ->
                match root.Typed, root.Diagnostics |> List.filter Diagnostics.isError with
                | Some typed, [] ->
                    let wasm = runner.Assemble typed
                    Interlocked.Increment &built |> ignore
                    Directory.CreateDirectory(Path.GetDirectoryName file) |> ignore
                    // Written beside it first, so that another process never reads half of it.
                    let partial = $"{file}.{Guid.NewGuid():N}"
                    File.WriteAllBytes(partial, wasm)
                    File.Move(partial, file, true)
                    Result.Ok(wasm, Built)
                | _, errors ->
                    let shown = errors |> List.truncate 3 |> List.map Manifest.describe |> String.concat "; "
                    Result.Error $"its lint build has errors: {shown}"

    /// The linters this process has made from packages that never change, by the store's cache, the package's directory
    /// and its name (see `make`).
    let private made = ConcurrentDictionary<string * string * string, Linter>()

    /// `make`, with the package read under the linter host and its files read and hashed again: what a linter found by
    /// its `path` is made with each time, since its files may have changed.
    let private makeAfresh (store: PackageStore) (runner: LintRunner) (linter: LinterPackage) : Result<Linter, string> =
        underHost store linter
        |> Result.bind (fun package ->
            let sha = fingerprint linter.Declaration package
            loaded.GetOrAdd(sha, fun sha -> lazy (wasmOf store runner linter sha |> Result.bind (fst >> runner.Load))).Value)
        |> Result.map (fun run ->
            { Name = linter.Declaration.Name
              Package = linter.Entry.Package
              Rules = linter.Declaration.Rules
              Lint = LintAnswers.lintWith run })

    /// The linter `linter` declares, which runs its lint build, built with `runner` and kept in the cache of `store` (see
    /// `wasmOf`); or why it can't be made, which its `linterFailed` reports. The language server asks for it on every
    /// compile. A linter from the package index, from GitHub or shipped with the compiler is in a directory that never
    /// changes, so it is made once a process; one found by its `path` is made each time, which reads its package under
    /// the linter host and hashes its files, so that an edit to it is linted with, and builds only what changed.
    let make (store: PackageStore) (runner: LintRunner) (linter: LinterPackage) : Result<Linter, string> =
        match linter.Entry.Path with
        | Some _ -> makeAfresh store runner linter
        | None ->
            let key = store.Cache, linter.Package.Manifest.Root, linter.Entry.Package
            match made.TryGetValue key with
            | true, found -> Result.Ok found
            | false, _ ->
                let result = makeAfresh store runner linter
                result |> Result.iter (fun found -> made.TryAdd(key, found) |> ignore)
                result

    /// The entry that names the official linter's package, `nanyx.lint`, at this compiler's version, as `::linter
    /// nanyx.lint` does.
    let officialEntry : LinterEntry =
        { Package = LinterPackages.official
          Path = None
          Version = VersionRequirement.tryParse Toolchain.version
          Span = Parser.Program.SourceSpan.none
          Settings = None }

    /// The SHA-256 of the files the lint build of `linter`, found in `store`, is built from (see `fingerprint`), or why
    /// the linter host can't be read.
    let internal shaOf (store: PackageStore) (linter: LinterPackage) : Result<string, string> =
        underHost store linter |> Result.map (fingerprint linter.Declaration)

    /// The file in `directory` (see `shippedDirectory`) that says what its lint build was made from, for the compiler's
    /// build only: the builds of the compiler, the parser and the backend (`runnerBuild`), and the SHA-256 of the linter's
    /// files.
    let private inputsFile (directory: string) = Path.Combine(directory, "inputs")

    /// Writes the lint build of `linter`, found in `store`, assembled with `runner`, into `directory`, with the build of the
    /// compiler that wrote it (see `shippedDirectory`): what the compiler's build does for the official linter, with its
    /// checked library. Or why it can't be built. The build is deterministic, so a change elsewhere, as the formatter's,
    /// often leaves the compiler's assemblies as they were: when they, the backend's (`runnerBuild`, its
    /// `ModuleVersionId`) and the linter's files all are, the lint build is kept, and only its files' times move on.
    let writeShipped (directory: string) (store: PackageStore) (runnerBuild: string) (runner: LintRunner) (linter: LinterPackage) : Result<unit, string> =
        shaOf store linter
        |> Result.bind (fun sha ->
            let parserBuild = typeof<Parser.Program.SourceSpan>.Assembly.ManifestModule.ModuleVersionId.ToString()
            let inputs = String.Join("\n", [ CheckedLibrary.build; parserBuild; runnerBuild; sha ])
            let wasmFile = Path.Combine(directory, sha + ".wasm")
            let unchanged =
                File.Exists wasmFile && File.Exists(buildFile directory) && File.Exists(inputsFile directory)
                && SharedFiles.readText(inputsFile directory) = inputs
            if unchanged then
                for file in [ wasmFile; buildFile directory; inputsFile directory ] do
                    File.SetLastWriteTimeUtc(file, DateTime.UtcNow)
                Result.Ok()
            else
                rootResult store linter
                |> Result.bind (fun root ->
                    match root.Typed, root.Diagnostics |> List.filter Diagnostics.isError with
                    | Some typed, [] ->
                        Directory.CreateDirectory directory |> ignore
                        for stale in Directory.GetFiles(directory, "*.wasm") do
                            File.Delete stale
                        File.WriteAllBytes(wasmFile, runner.Assemble typed)
                        File.WriteAllText(buildFile directory, CheckedLibrary.build)
                        File.WriteAllText(inputsFile directory, inputs)
                        Result.Ok()
                    | _, errors ->
                        let shown = errors |> List.truncate 3 |> List.map Manifest.describe |> String.concat "; "
                        Result.Error $"its lint build has errors: {shown}"))
