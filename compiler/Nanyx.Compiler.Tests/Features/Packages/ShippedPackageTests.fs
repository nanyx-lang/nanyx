/// The compiler ships the console host and its interface package as source directories beside it, at its own version
/// (#1342 and #1344, see docs/src/content/deep-dives/shipped-packages.md).
module Nanyx.Compiler.Tests.Features.Packages.ShippedPackages

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The manifest of the shipped package `name`, read.
let private manifestOf (name: string) =
    let path = Path.Combine(ShippedPackages.directoryOf name, name + Manifest.extension)
    match Manifest.check path (File.ReadAllText path) with
    | Result.Ok manifest -> manifest
    | Result.Error errors -> failwith (errors |> List.map Manifest.describe |> String.concat "\n")

[<Fact>]
let ``The console host is shipped beside the compiler, at the compiler's version`` () =
    let manifest = manifestOf Hosts.consolePackage
    Assert.Equal(Hosts.consolePackage, manifest.Name)
    Assert.Equal(Toolchain.version, manifest.Version)
    // `ShippedPackages` reads a shipped package's sources from its `src` directory.
    Assert.Equal<string list>([ "src/**/*.nyx" ], manifest.Sources)
    Assert.Equal<string list>([ "cli.host.memory"; "cli.host"; "cli.host.wasi"; "cli.prelude" ], (ShippedPackages.tryModules Hosts.consolePackage).Value.PublicModules)
    // It declares that it is a host, with its root module and its prelude.
    let host = manifest.Declares.Value
    Assert.Equal(("cli.host", Some "cli.prelude"), (host.Module, host.Prelude))
    // And the root `nanyx run --files-in-memory` builds a program from (see `Host.InMemory`).
    Assert.Equal(Some "cli.host.memory", host.FilesInMemory)
    Assert.Equal(host, HostPackages.console.Value)

[<Fact>]
let ``The console's interface package is shipped beside the compiler, and the console host depends on it`` () =
    let core = manifestOf "nanyx.cli"
    Assert.Equal(("nanyx.cli", Toolchain.version), (core.Name, core.Version))
    Assert.Equal<string list>([ "console"; "env" ], (ShippedPackages.tryModules "nanyx.cli").Value.PublicModules)
    Assert.Equal(None, core.Declares)
    let host = manifestOf Hosts.consolePackage
    Assert.Equal<string list>([ "nanyx.cli"; "nanyx.fs"; "nanyx.http"; "nanyx.wasi" ], host.Dependencies |> List.map _.Name)
    // A script's build reads the host's package with the shipped packages it depends on.
    let modules = (ShippedPackages.tryModules Hosts.consolePackage).Value
    Assert.Equal<string list>([ "nanyx.cli"; "nanyx.fs"; "nanyx.http"; "nanyx.wasi" ], modules.Dependencies |> List.map _.Package)
    Assert.Equal<string list>([ "console"; "env" ], modules.Dependencies.Head.PublicModules)

[<Fact>]
let ``The file system's interface package is shipped beside the compiler, with no dependencies`` () =
    let fs = manifestOf "nanyx.fs"
    Assert.Equal(("nanyx.fs", Toolchain.version), (fs.Name, fs.Version))
    Assert.Equal(None, fs.Declares)
    Assert.Empty(fs.Dependencies)
    Assert.Equal<string list>([ "dir"; "file"; "filesystem"; "path" ], (ShippedPackages.tryModules "nanyx.fs").Value.PublicModules |> List.sort)

[<Fact>]
let ``The HTTP interface package is shipped beside the compiler, with no dependencies`` () =
    let http = manifestOf "nanyx.http"
    Assert.Equal(("nanyx.http", Toolchain.version), (http.Name, http.Version))
    Assert.Equal(None, http.Declares)
    Assert.Empty(http.Dependencies)
    Assert.Equal<string list>([ "client"; "request"; "response"; "wire" ], (ShippedPackages.tryModules "nanyx.http").Value.PublicModules |> List.sort)

[<Fact>]
let ``The HTML views package is shipped beside the compiler, with no dependencies`` () =
    let html = manifestOf "nanyx.html"
    Assert.Equal(("nanyx.html", Toolchain.version), (html.Name, html.Version))
    Assert.Equal(None, html.Declares)
    Assert.Empty(html.Dependencies)
    Assert.Equal<string list>([ "attribute"; "html"; "key" ], (ShippedPackages.tryModules "nanyx.html").Value.PublicModules |> List.sort)

[<Fact>]
let ``The HTTP host is shipped beside the compiler, and takes a port, 3000 by default`` () =
    let host = (manifestOf "nanyx.http.host").Declares.Value
    Assert.Equal(("http.host", Some "http.prelude"), (host.Module, host.Prelude))
    Assert.Equal(3000, HostSettings.port (Some host) None)
    Assert.Equal<string list>([ "nanyx.http"; "nanyx.wasi" ], (manifestOf "nanyx.http.host").Dependencies |> List.map _.Name)

[<Fact>]
let ``The playground host is shipped beside the compiler, and depends only on the console's interface package`` () =
    let host = (manifestOf "nanyx.playground.host").Declares.Value
    Assert.Equal(("playground.host", Some "playground.prelude"), (host.Module, host.Prelude))
    // Its runner, the page's script and the worker's, is found as any host's is (#3680).
    Assert.Equal(Some(System.IO.Path.Combine(ShippedPackages.directoryOf "nanyx.playground.host", "runner")), host.Runner)
    Assert.True(System.IO.File.Exists(System.IO.Path.Combine(host.Runner.Value, "playground.js")))
    let manifest = manifestOf "nanyx.playground.host"
    Assert.Equal(("nanyx.playground.host", Toolchain.version), (manifest.Name, manifest.Version))
    Assert.Equal<string list>([ "nanyx.cli" ], manifest.Dependencies |> List.map _.Name)

[<Fact>]
let ``The browser host is shipped beside the compiler, with its runner, and depends on the HTML views and HTTP packages`` () =
    let host = (manifestOf "nanyx.browser.host").Declares.Value
    Assert.Equal(("browser.host", Some "browser.prelude"), (host.Module, host.Prelude))
    // The page reads the module's memory while the program runs, so the program's start is exported (#3679).
    Assert.True(host.ExportsStart)
    for file in [ "index.html"; "nanyx-page.js"; "nanyx-worker.js" ] do
        Assert.True(System.IO.File.Exists(System.IO.Path.Combine(host.Runner.Value, file)), file)
    let manifest = manifestOf "nanyx.browser.host"
    Assert.Equal(("nanyx.browser.host", Toolchain.version), (manifest.Name, manifest.Version))
    Assert.Equal<string list>([ "nanyx.html"; "nanyx.http" ], manifest.Dependencies |> List.map _.Name)

[<Fact>]
let ``The test host is shipped beside the compiler, and depends on the console's interface package, the file system's and the host library it runs @test(#io) tests with`` () =
    let host = (manifestOf Hosts.testPackage).Declares.Value
    Assert.Equal(("test.host", Some "test.prelude"), (host.Module, host.Prelude))
    // And the root `nanyx test --files-in-memory` builds a test build from (#3195).
    Assert.Equal(Some "test.host.memory", host.FilesInMemory)
    let manifest = manifestOf Hosts.testPackage
    Assert.Equal((Hosts.testPackage, Toolchain.version), (manifest.Name, manifest.Version))
    Assert.Equal<string list>([ "nanyx.cli"; "nanyx.fs"; "nanyx.wasi" ], manifest.Dependencies |> List.map _.Name)

[<Fact>]
let ``A library uses Console by depending on the console's interface package and importing it`` () =
    let library (dependencies: string) =
        [ "acme.greet.nyxp",
          $"""(package = (name = "acme.greet", version = "0.1.0", sources = ["src/**/*.nyx"]), dependencies = {dependencies})"""
          "src/greet.nyx",
          "module greet\n\nimport nanyx.cli/console\n\nexport def greet: [Console] string -> () = { name -> println(\"hello {name}\") }\n" ]
    let diagnosticsOf (dependencies: string) =
        use package = new TempPackage(library dependencies)
        let file = package.Path "src/greet.nyx"
        (Package.compileSourceWith (SeededPackages.user ()) Linters.none file (File.ReadAllText file)).Diagnostics
    Assert.Empty(diagnosticsOf $"""[(package = "nanyx.cli", from = #version("{Toolchain.version}"))]""")
    // A library sees no host's prelude, so without the dependency it can't name the package.
    let diagnostic = Assert.Single(diagnosticsOf "[]")
    Assert.Equal(DiagnosticCodes.ImportNotFound.Code, diagnostic.Code)

[<Fact>]
let ``The console host's module is one of the shipped package's`` () =
    let modules = (ShippedPackages.tryModules Hosts.consolePackage).Value
    Assert.True(modules.Modules.ContainsKey HostPackages.console.Value.Module, $"%A{modules.Modules}")

[<Fact>]
let ``A package the compiler doesn't ship has no modules`` () =
    Assert.Equal(None, ShippedPackages.tryModules "acme.nothing")

[<Fact>]
let ``A shipped package's file is named after its package, wherever the compiler is`` () =
    let file = Path.Combine(ShippedPackages.directoryOf Hosts.consolePackage, "src", "cli.host.nyx")
    Assert.Equal(Some "nanyx.cli.host/src/cli.host.nyx", ShippedPackages.tryDisplay file)
    Assert.Equal(None, ShippedPackages.tryDisplay (Path.GetFullPath "main.nyx"))

[<Fact>]
let ``Every shipped package is published from this repository, at the compiler's version, building with the compiler's release`` () =
    // A release publishes each one to the package index, whose sync records the releases of the repository a manifest
    // names, so each names this one. A host, and a host library hosts are written on, build with the compiler they ship
    // with only, since they use its internals; any other with it or a later one.
    let manifests =
        ShippedPackages.names ()
        |> List.map (fun name ->
            let manifest = manifestOf name
            name, manifest.Version, manifest.Repository |> Option.map string, manifest.Nanyx |> Option.map string)
    let expected =
        ShippedPackages.names ()
        |> List.map (fun name ->
            let manifest = manifestOf name
            let nanyx =
                if manifest.Declares.IsSome || manifest.HostLibrary then $"={Toolchain.version}"
                else NewPackage.nanyxOf Toolchain.version
            name, Toolchain.version, Some "nanyx-lang/nanyx", Some nanyx)
    Assert.Equal<(string * string * string option * string option) list>(expected, manifests)
    Assert.Equal(13, manifests.Length)

[<Fact>]
let ``The tests seed the shipped packages into a package cache of their own, not the user's`` () =
    let cache = PackageStore.defaultCache ()
    let home = System.Environment.GetFolderPath System.Environment.SpecialFolder.UserProfile
    Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), cache)
    Assert.NotEqual<string>(Path.Combine(home, ".nanyx", "packages"), cache)
    Assert.True(Directory.Exists cache)

[<Fact>]
let ``A shipped package reads no lockfile beside it, and nanyx pull writes none`` () =
    withTempDir (fun dir ->
        // A copy of the console host, with the lockfile another compiler's `nanyx test` left beside it, locking an
        // older interface package than this compiler ships.
        let root = Path.Combine(dir, Hosts.consolePackage)
        let source = ShippedPackages.directoryOf Hosts.consolePackage
        for file in Directory.GetFiles(source, "*", SearchOption.AllDirectories) do
            let copy = Path.Combine(root, Path.GetRelativePath(source, file))
            Directory.CreateDirectory(Path.GetDirectoryName copy) |> ignore
            File.Copy(file, copy)
        let stale =
            """(version = 1, packages = [(package = "nanyx.cli", version = "0.1.0", sha256 = "00", dependencies = [])])"""
        File.WriteAllText(Lockfile.pathIn root, stale)
        let store = SeededPackages.user ()
        match Package.findIn store root with
        | Result.Ok package -> Assert.Equal(Hosts.consolePackage, package.Manifest.Name)
        | Result.Error errors -> Assert.Fail(String.concat "\n" errors)
        let manifest = Path.Combine(root, Hosts.consolePackage + Manifest.extension)
        match PackageDependencies.update store manifest false with
        | Result.Ok pulled -> Assert.Empty(pulled.Lines)
        | Result.Error failure -> Assert.Fail $"%A{failure}"
        Assert.Equal(stale, File.ReadAllText(Lockfile.pathIn root)))