/// The packages the compiler ships, seeded into a package store (#2701): packed as the compiler's release packs them,
/// and listed in an index of their own beside the package index, so a build finds them offline
/// and locks them with the SHA-256 the package index records for the release's copies (see `SeededPackages`).
[<Xunit.Collection(Nanyx.Compiler.Tests.TestSupport.processState)>]
module Nanyx.Compiler.Tests.Features.Packages.SeededPackages

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The SHA-256 of the shipped package `name`, packed straight from the compiler's copy, as `nanyx pack` packs it.
let private packedSha256 (store: PackageStore) (name: string) =
    PackageArchive.sha256 (okOf (PackageApi.pack (okOf (Package.findIn store (ShippedPackages.directoryOf name)))))

/// The SHA-256 the listing of `store` gives each version of `name`, and its warnings' codes.
let private listedIn (store: PackageStore) (name: string) =
    let _, listed, warnings = okOf (PackageIndex.listing store name |> Result.mapError List.singleton)
    listed |> List.map (fun version -> string version.Version, version.Sha256), warnings |> List.map _.Code

/// `package`'s index, listing `name` at `version` with the SHA-256 `sha256`, as the package index records a release.
let private indexListing (package: TempPackage) (name: string) (versions: (string * string) list) =
    Directory.CreateDirectory(package.Path $"index/index/{PackageIndex.namespaceOf name}") |> ignore
    File.WriteAllText(package.Path "index/config.json", """{ "format": 1, "index": "index/" }""")
    let entries =
        versions
        |> List.map (fun (version, sha256) ->
            $$"""{ "version": "{{version}}", "url": "https://example.com/{{name}}-{{version}}.nyxpkg", "sha256": "{{sha256}}", "dependencies": {}, "unlisted": false, "available": true }""")
    File.WriteAllText(package.Path $"index/index/{PackageIndex.namespaceOf name}/{name}.json", $$"""{ "name": "{{name}}", "versions": [{{String.concat ", " entries}}] }""")

[<Fact>]
let ``Seeding packs each shipped package into an index in the cache, as the release packs it, and unpacks none`` () =
    use package = new TempPackage([])
    let store = storeOf package
    let index = (okOf (SeededPackages.seed store)).Index
    Assert.Equal(PackageStore.shippedIndex store, index)
    for name in ShippedPackages.names () do
        let version = SemanticVersion.tryParse Toolchain.version |> Option.get
        // Listed at the compiler's version, with the SHA-256 of the copy `nanyx pack` makes, which the release attaches.
        Assert.Equal<string * string>((Toolchain.version, packedSha256 store name), List.exactlyOne (fst (listedIn store name)))
        // A build reads it from the compiler's own copy: the cache's place for the version is a download's alone.
        Assert.False(Directory.Exists(PackageStore.directoryOf store name version), $"{name} is unpacked in the cache")
    // Seeding again finds it seeded, and packs nothing.
    let written = Directory.GetLastWriteTimeUtc index
    Assert.Equal(index, (okOf (SeededPackages.seed store)).Index)
    Assert.Equal(written, Directory.GetLastWriteTimeUtc index)

[<Fact>]
let ``A seeded package is listed though the package index can't be read, so a build offline finds it`` () =
    use package = new TempPackage([])
    // An index that isn't there can't be read, as one can't be offline.
    let store = { storeOf package with Index = package.Path "unreachable" }
    (okOf (SeededPackages.seed store)).Index |> ignore
    let listed, warnings = listedIn store "nanyx.cli"
    Assert.Equal<string list>([ Toolchain.version ], listed |> List.map fst)
    Assert.Empty(warnings)

[<Fact>]
let ``A seeded package is listed with the versions the package index has of it`` () =
    use package = new TempPackage([])
    let store = storeOf package
    (okOf (SeededPackages.seed store)).Index |> ignore
    let seeded = packedSha256 store "nanyx.cli"
    indexListing package "nanyx.cli" [ "0.1.0", String.replicate 64 "a"; Toolchain.version, seeded ]
    Assert.Equal<(string * string) list * string list>(([ "0.1.0", String.replicate 64 "a"; Toolchain.version, seeded ], []), listedIn store "nanyx.cli")
    // A package the compiler doesn't ship is the index's alone.
    Assert.Equal<(string * string) list * string list>(([], []), listedIn store "acme.web")

[<Fact>]
let ``Where the package index records the shipped version with another SHA-256, the seeded one is listed, with a warning`` () =
    use package = new TempPackage([])
    let store = storeOf package
    (okOf (SeededPackages.seed store)).Index |> ignore
    indexListing package "nanyx.cli" [ Toolchain.version, String.replicate 64 "b" ]
    let _, listed, warnings = okOf (PackageIndex.listing store "nanyx.cli" |> Result.mapError List.singleton)
    Assert.Equal(packedSha256 store "nanyx.cli", (List.exactlyOne listed).Sha256)
    let warning = List.exactlyOne warnings
    Assert.Equal(DiagnosticCodes.ShippedPackageDiffers.Code, warning.Code)
    Assert.Equal(Severity.Warning, warning.Severity)
    let shipped, indexed = packedSha256 store "nanyx.cli", String.replicate 64 "b"
    Assert.StartsWith(
        $"This compiler's nanyx.cli {Toolchain.version} isn't the one the package index has: the copy it ships packs to the SHA-256 {shipped}, and the index records {indexed}.",
        warning.Message
    )

/// The shipped version of a package the compiler ships.
let private shippedVersion = SemanticVersion.tryParse Toolchain.version |> Option.get

/// A package that runs under the console host the compiler ships.
let private demoUnderHost () =
    new TempPackage(
        [ "demo/demo.nyxp", $"""(package = (name = "demo", version = "0.1.0"), {consoleHostEntry})"""
          "demo/src/main.nyx", "module main\n\n@entry\ndef main = {\n  println(\"Hello, World!\")\n}\n" ])

/// Puts a copy of the console host in the cache of `store`, at the compiler's version, that is another than the compiler
/// ships, as a compiler of the same version built from other sources, or an older compiler's seeding, leaves it; and has
/// the next seed read the cache as a new process does.
let private staleHost (store: PackageStore) =
    let cached = PackageStore.directoryOf store Hosts.consolePackage shippedVersion
    Directory.CreateDirectory(Path.GetDirectoryName cached) |> ignore
    let rec copy (from: string) (into: string) =
        Directory.CreateDirectory into |> ignore
        for file in Directory.GetFiles from do
            File.Copy(file, Path.Combine(into, Path.GetFileName file))
        for directory in Directory.GetDirectories from do
            copy directory (Path.Combine(into, Path.GetFileName directory))
    copy (ShippedPackages.directoryOf Hosts.consolePackage) cached
    let file = Directory.GetFiles(Path.Combine(cached, "src"), "*.nyx") |> Array.sort |> Array.head
    File.AppendAllText(file, "\n-- stale\n")
    SeededPackages.forgetSeeding ()
    file

[<Fact>]
let ``Seeding leaves alone a cache's other copy of a shipped package's version, and a build uses the compiler's own`` () =
    // Two compilers of one version built from other sources, as a release and one built from source whose packages/
    // have changed since, each found the other's copy there and replaced it, on every run that followed the other's.
    use package = demoUnderHost ()
    let store = storeOf package
    let stale = staleHost store
    okOf (SeededPackages.seed store) |> ignore
    let found = okOf (Package.findIn store (package.Path "demo"))
    Assert.Equal(Some(ShippedPackages.directoryOf Hosts.consolePackage), found.HostPackage |> Option.map _.Manifest.Root)
    let build = Package.build found
    Assert.Empty(build.Diagnostics)
    Assert.EndsWith("-- stale\n", File.ReadAllText stale)

[<Fact>]
let ``A lockfile that locks a shipped package with a stale copy's SHA-256 builds with the compiler's own copy`` () =
    use package = demoUnderHost ()
    let store = storeOf package
    let resolved =
        match Resolution.resolve store (Manifest.tryReadIn (package.Path "demo")).Value Lockfile.empty with
        | Result.Ok resolved -> resolved.Lockfile
        | Result.Error error -> failwith $"%A{error}"
    // As a compiler of the same version built from other sources locks it.
    let stale =
        { resolved with
            Packages =
                resolved.Packages
                |> List.map (fun locked -> if locked.Name = Hosts.consolePackage then { locked with Sha256 = String.replicate 64 "1" } else locked) }
    File.WriteAllText(Lockfile.pathIn (package.Path "demo"), Lockfile.write stale)
    staleHost store |> ignore
    let found = okOf (Package.findIn store (package.Path "demo"))
    Assert.Equal(Some(ShippedPackages.directoryOf Hosts.consolePackage), found.HostPackage |> Option.map _.Manifest.Root)
    Assert.Empty((Package.build found).Diagnostics)

[<Fact>]
let ``A store that can't be seeded stops a build that reads a package from the index, with seeding's message`` () =
    use package = demoUnderHost ()
    let store = { storeOf package with Seed = fun _ -> Result.Error [ "the cache is read-only" ] }
    let path = package.Path "demo/demo.nyxp"
    let diagnostic = List.exactlyOne (Package.compileManifestFrom store path (File.ReadAllText path)).Diagnostics
    Assert.Equal(DiagnosticCodes.ShippedPackagesNotSeeded.Code, diagnostic.Code)
    Assert.Equal(
        $"'{Hosts.consolePackage}' can't be read, since the packages the compiler ships can't be seeded into the package cache, '{store.Cache}': the cache is read-only",
        diagnostic.Message
    )

[<Fact>]
let ``A shipped package whose manifest can't be read keeps its copies from being listed, and says why`` () =
    use package =
        new TempPackage(
            [ "good/good.nyxp", withFinalNewline $"""(package = (name = "good", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""
              "broken/broken.nyxp", "(package = (name = \"broken\", version = \n" ]
        )
    match SeededPackages.copiesIn [ "good", package.Path "good"; "broken", package.Path "broken" ] with
    | Result.Error [ error ] -> Assert.StartsWith(Path.GetFullPath(package.Path "broken/broken.nyxp") + ":", error)
    | other -> failwith $"%A{other}"
    Assert.Equal<string list>([ "good" ], okOf (SeededPackages.copiesIn [ "good", package.Path "good" ] |> Result.mapError (String.concat "\n" >> List.singleton)) |> List.map _.Name)

[<Fact>]
let ``A shipped linter that can't be read because the store can't be seeded says why, not that it isn't locked`` () =
    use package = new TempPackage([])
    let store = { storeOf package with Seed = fun _ -> Result.Error [ "a manifest has an error" ] }
    let linters, errors = Package.scriptLinters store Parser.Program.SourceSpan.none [ LintBuilds.officialEntry ]
    Assert.Empty(linters)
    let error = Assert.Single(errors)
    Assert.Equal(DiagnosticCodes.ShippedPackagesNotSeeded.Code, error.Code)
    Assert.EndsWith("a manifest has an error", error.Message)

[<Fact>]
let ``Listing a package seeds the store first, as the store it was made with says`` () =
    use package = new TempPackage([])
    let store = storeOf package
    Assert.False(Directory.Exists(PackageStore.shippedIndex store))
    Assert.Equal<string list>([ Toolchain.version ], fst (listedIn store "nanyx.cli") |> List.map fst)
    Assert.True(Directory.Exists(PackageStore.shippedIndex store))

[<Fact>]
let ``A store that can't be seeded can't list a package, and says why`` () =
    use package = new TempPackage([])
    let store = { storeOf package with Seed = fun _ -> Result.Error [ "the cache is read-only" ] }
    Assert.Equal(Result.Error "the cache is read-only", PackageIndex.listing store "acme.web" |> Result.map ignore)

[<Fact>]
let ``A process that finds a cache seeded for this compiler packs nothing`` () =
    use package = new TempPackage([])
    (okOf (SeededPackages.seed (storeOf package))).Index |> ignore
    Assert.Equal(1, SeededPackages.timesWritten (storeOf package))
    // A new process, with a store of its own over the same cache, as every `nanyx` run after the first is: it would
    // pack the packages only to write the index, which it finds written.
    SeededPackages.forgetSeeding ()
    let index = (okOf (SeededPackages.seed (storeOf package))).Index
    Assert.Equal(1, SeededPackages.timesWritten (storeOf package))
    Assert.Equal(PackageStore.shippedIndex (storeOf package), index)
    Assert.Equal<string list>([ Toolchain.version ], fst (listedIn (storeOf package) "nanyx.cli") |> List.map fst)

[<Fact>]
let ``Seeding one empty cache from several threads at once gives every thread the same seeded copies`` () =
    // As two processes seeding a fresh cache together, such as the language server and a `nanyx check`, do (#3263):
    // `seedOnce` is what each process runs, without the once-a-process memo that `seed` keeps.
    use package = new TempPackage([])
    let store = storeOf package
    SeededPackages.seed store |> okOf |> ignore
    Directory.Delete(store.Cache, true)
    let threads = 8
    use start = new System.Threading.Barrier(threads)
    let seeded =
        Array.init threads (fun _ ->
            System.Threading.Tasks.Task.Run(fun () ->
                start.SignalAndWait()
                SeededPackages.seedOnce store))
        |> Array.map _.Result
    let copiesOf (result: Result<Seeded, string list>) =
        match result with
        | Result.Ok seeded -> seeded.Copies |> List.map (fun copy -> copy.Name, string copy.Version, copy.Sha256)
        | Result.Error errors -> failwith (String.concat "\n" errors)
    let expected = copiesOf seeded[0]
    Assert.NotEmpty(expected)
    for result in seeded do
        Assert.Equal<(string * string * string) list>(expected, copiesOf result)
    // Nothing is left beside the index: every staging directory was moved into place or removed.
    let shipped = Path.GetDirectoryName(PackageStore.shippedIndex store)
    Assert.Equal<string list>([ Path.GetFileName(PackageStore.shippedIndex store) ], Directory.GetDirectories shipped |> Array.map Path.GetFileName |> Array.toList)

[<Fact>]
let ``A package under a shipped host is read from the compiler's own copy, so no shipped module is checked from its source`` () =
    use package =
        new TempPackage(
            [ "demo/demo.nyxp", $"""(package = (name = "demo", version = "0.1.0"), {consoleHostEntry})"""
              "demo/src/main.nyx", "module main\n\n@entry\ndef main = {\n  println(\"Hello, World!\")\n}\n" ])
    let store = storeOf package
    let found = okOf (Package.findIn store (package.Path "demo"))
    // The host is the copy the compiler seeded, whose files are its own, not the cache's.
    Assert.Equal(Some(ShippedPackages.directoryOf Hosts.consolePackage), found.HostPackage |> Option.map _.Manifest.Root)
    let recording = Recording()
    let build = Package.buildReporting recording found
    Assert.Empty(build.Diagnostics)
    let checkedFromSource =
        recording.Events
        |> List.filter (fun event -> event.StartsWith "start " && (event.Contains ShippedPackages.directory || event.Contains store.Cache))
    Assert.Empty(checkedFromSource)

[<Fact>]
let ``A seeded host is resolved with the shipped packages it was built with, though the index has newer ones`` () =
    let newer = string (SemanticVersion.nextPatch (SemanticVersion.tryParse Toolchain.version).Value)
    let cli = $"""dependencies = [(package = "nanyx.cli", from = #version("{Toolchain.version}"))]"""
    use package =
        new TempPackage(
            [ "app/app.nyxp", $"""(package = (name = "app", version = "0.1.0"), {consoleHostEntry}, {cli})"""
              "library/library.nyxp", $"""(package = (name = "library", version = "0.1.0"), {cli})""" ])
    let store = storeOf package
    // As the index is once the next release's libraries are on it, which this compiler, building with their `nanyx`, can
    // choose; its host, which builds with that compiler only, it can't.
    for name in [ "nanyx.cli"; "nanyx.fs"; "nanyx.http"; "nanyx.wasi" ] do
        indexListing package name [ newer, String.replicate 64 "c" ]
    let lockedOf (directory: string) =
        match Resolution.resolve store (Manifest.tryReadIn (package.Path directory)).Value Lockfile.empty with
        | Result.Ok resolved -> resolved.Lockfile.Packages |> List.map (fun locked -> locked.Name, string locked.Version)
        | Result.Error error -> failwith $"%A{error}"
    // A program under the host reads the libraries the host was built with, which define the types it runs them with.
    Assert.Equal<(string * string) list>(
        [ for name in [ "nanyx.cli"; Hosts.consolePackage; "nanyx.fs"; "nanyx.http"; "nanyx.wasi" ] -> name, Toolchain.version ]
        |> List.sort,
        lockedOf "app" |> List.sort)
    // A library, which no host runs, takes the newest.
    Assert.Equal<(string * string) list>([ "nanyx.cli", newer ], lockedOf "library")

/// This compiler's version with its minor version one less, as the release before it, if it has one.
let private olderMinor =
    if shippedVersion.Minor > 0 then Some $"{shippedVersion.Major}.{shippedVersion.Minor - 1}" else None

[<Fact>]
let ``A requirement on a shipped package accepts the compiler's own copy at a later minor version, but no other package's`` () =
    match olderMinor |> Option.bind VersionRequirement.tryParse with
    | None -> ()
    | Some older ->
        Assert.True(VersionRequirement.acceptsOf "nanyx.http" older shippedVersion)
        // Another package at the same version is read as semantic versioning says.
        Assert.Equal(VersionRequirement.accepts older shippedVersion, VersionRequirement.acceptsOf "acme.http" older shippedVersion)
        // A version other than the compiler's is read so too, as is a requirement for exactly one version.
        let later = SemanticVersion.nextMinor shippedVersion
        Assert.Equal(VersionRequirement.accepts older later, VersionRequirement.acceptsOf "nanyx.http" older later)
        Assert.False(VersionRequirement.acceptsOf "nanyx.http" (VersionRequirement.exactly older.Minimum) shippedVersion)
        // A newer major version, or a requirement newer than the compiler's copy, it doesn't accept.
        Assert.False(VersionRequirement.acceptsOf "nanyx.http" (VersionRequirement.at (SemanticVersion.nextMajor shippedVersion)) shippedVersion)
        Assert.False(VersionRequirement.acceptsOf "nanyx.http" (VersionRequirement.at later) shippedVersion)

[<Fact>]
let ``A package under the console host that asks for an older shipped library gets the copy the host runs against`` () =
    // As nanyx.surrealdb 0.1.1, published for compiler 0.84 and asking for nanyx.http 0.84, did under 0.85.0: it locked
    // the index's nanyx.http 0.84.0 beside the host's own 0.85.0, and the build reached nanyx.http by two paths.
    match olderMinor with
    | None -> ()
    | Some older ->
        let http = $"""dependencies = [(package = "nanyx.http", from = #version("{older}"))]"""
        use package =
            new TempPackage(
                [ "app/app.nyxp", $"""(package = (name = "app", version = "0.1.0"), {consoleHostEntry}, {http})"""
                  "app/src/main.nyx", "module main\n\n@entry\ndef main = {\n  println(\"Hello, World!\")\n}\n" ])
        let store = storeOf package
        indexListing package "nanyx.http" [ $"{older}.0", String.replicate 64 "c" ]
        let manifest = (Manifest.tryReadIn (package.Path "app")).Value
        let resolved =
            match Resolution.resolve store manifest Lockfile.empty with
            | Result.Ok resolved -> resolved.Lockfile
            | Result.Error error -> failwith $"%A{error}"
        Assert.Equal(Some Toolchain.version, Lockfile.tryFind "nanyx.http" resolved |> Option.map (fun locked -> string locked.Version))
        Assert.Empty(Resolution.unsatisfied (Resolution.requirements store manifest) resolved)
        File.WriteAllText(Lockfile.pathIn (package.Path "app"), Lockfile.write resolved)
        let found = okOf (Package.findIn store (package.Path "app"))
        let http = found.Dependencies |> List.find (fun dependency -> dependency.Manifest.Name = "nanyx.http")
        Assert.Equal(ShippedPackages.directoryOf "nanyx.http", http.Manifest.Root)
