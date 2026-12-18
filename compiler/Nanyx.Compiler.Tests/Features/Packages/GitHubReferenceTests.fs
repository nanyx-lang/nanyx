module Nanyx.Compiler.Tests.Features.Packages.GitHubReferences

open System
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A package or a script that depends on a file, or a whole package, in a GitHub repository, pinned to a commit (#1472).
// The repositories are directories on disk here, read by `GitHub.inDirectory`: `github/acme/web/<commit>` is the tree of
// acme/web at that commit.

let private commit = "1f8ae8b3c9d04e5f6a7b8c9d0e1f2a3b4c5d6e7f"

/// The repositories: a file of snippets, and a package, each at `commit`. Their tag `v1.0` points at `commit`.
let private repositories =
    [ $"github/acme/snippets/{commit}/retry.nyx", withFinalNewline """export def twice = { n: int -> n * 2 }"""
      $"github/acme/snippets/{commit}/named.nyx", withFinalNewline """export module named

export def three = 3"""
      $"github/acme/snippets/{commit}/importing.nyx",
      withFinalNewline """import helpers

export def four = 4"""
      $"github/acme/web/{commit}/web.nyxp", withFinalNewline """(package = (name = "acme.web", version = "1.2.0"))"""
      $"github/acme/web/{commit}/http.nyx",
      withFinalNewline """export module http

export def status = 200""" ]

let private fetcherFor (package: TempPackage) =
    GitHub.inDirectory (package.Path "github") (Map.ofList [ "acme/snippets@v1.0", commit; "acme/web@v1.0", commit ])

/// A store whose GitHub is `fetcher`, with an empty cache in `package`.
let private storeWith (package: TempPackage) (fetcher: GitHubFetcher) =
    { Cache = package.Path "cache"; Index = package.Path "index"; GitHub = fetcher; Seed = SeededPackages.seed }

let private storeFor (package: TempPackage) = storeWith package (fetcherFor package)

/// `entries` as a manifest lists them: a module's, `(name = ...)`, in `modules`, and a package's in `dependencies`.
let private listed (entries: string list) =
    let modules, packages = entries |> List.partition (fun entry -> entry.StartsWith "(name =")
    $"""dependencies = [{String.concat ", " packages}], modules = [{String.concat ", " modules}]"""

/// The app's manifest, depending on `entries`, each as the manifest writes it, run by the console host.
let private app (entries: string list) =
    "app/app.nyxp",
    withFinalNewline $"""(
  package = (name = "app", version = "0.1.0")
  {listed entries}
  {consoleHostEntry}
)"""

let private mainImporting (import: string) (body: string) =
    "app/main.nyx",
    withFinalNewline $"""module main

import {import}

@entry
def run = {{ () -> {body} }}"""

let private retry = $"""(name = "retry", from = #github(repo = "acme/snippets/retry.nyx", commit = "{commit}"))"""
let private web = $"""(package = "acme.web", from = #github(repo = "acme/web", commit = "{commit}"))"""

let private manifestWith (entries: string list) =
    $"""(package = (name = "app", version = "0.1.0"), {listed entries})"""

/// The one error checking the manifest that lists `entry` reports.
let private manifestError (entry: string) =
    match errorsOf (Manifest.check "app.nyxp" (manifestWith [ entry ])) with
    | [ error ] -> error
    | errors -> failwith $"Expected one error, got {errors}"

[<Fact>]
let ``A file and a package on GitHub are read with the commit they are pinned to`` () =
    let manifest = okOf (Manifest.check "app.nyxp" (manifestWith [ retry; web ]))
    let file = manifest.Files |> List.exactlyOne
    Assert.Equal("retry", file.Module)
    Assert.Equal($"acme/snippets/retry.nyx", string file.Reference)
    Assert.Equal(commit, file.Reference.Commit)
    let dependency = manifest.Dependencies |> List.exactlyOne
    Assert.Equal("acme.web", dependency.Name)
    Assert.Equal(OnGitHub { Repository = { Owner = "acme"; Name = "web" }; File = None; Commit = commit }, dependency.Source)

[<Fact>]
let ``A reference with no commit is not pinned`` () =
    let error = manifestError """(name = "retry", from = #github(repo = "acme/snippets/retry.nyx"))"""
    Assert.Equal(DiagnosticCodes.GitHubReferenceNotPinned.Code, error.Code)
    Assert.Contains("'acme/snippets/retry.nyx' has no `commit`", error.Message)

[<Theory>]
[<InlineData("main")>]
[<InlineData("v1.0")>]
[<InlineData("1f8ae8b")>]
let ``A commit that is a tag, a branch or a short SHA is not pinned, since what it names can move`` (named: string) =
    let entry = $"""(package = "acme.web", from = #github(repo = "acme/web", commit = "{named}"))"""
    let error = manifestError entry
    Assert.Equal(DiagnosticCodes.GitHubReferenceNotPinned.Code, error.Code)
    Assert.Equal($"\"{named}\"", textAt (manifestWith [ entry ]) (spanOf error))
    Assert.Contains("not a full commit SHA, so what it names can move", error.Message)

[<Fact>]
let ``A module name must be a valid one`` () =
    let error = manifestError $"""(name = "Retry-Helpers", from = #github(repo = "acme/snippets/retry.nyx", commit = "{commit}"))"""
    Assert.Equal(DiagnosticCodes.InvalidManifestValue.Code, error.Code)
    Assert.Contains("must be a module name", error.Message)

[<Fact>]
let ``A package on GitHub is a repository, and a module a file of one`` () =
    let package = manifestError $"""(package = "acme.web", from = #github(repo = "acme/web/http.nyx", commit = "{commit}"))"""
    Assert.Contains("a whole repository", package.Message)
    let file = manifestError $"""(name = "retry", from = #github(repo = "acme/snippets", commit = "{commit}"))"""
    Assert.Contains("one file of a repository", file.Message)

[<Fact>]
let ``A module without a from is refused`` () =
    let error = manifestError """(name = "retry")"""
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, error.Code)
    Assert.EndsWith("has no 'from: #github(GitHubReference)'", error.Message)

[<Fact>]
let ``A package with a GitHub reference can't be packed or published`` () =
    let manifest = okOf (Manifest.check "app.nyxp" (manifestWith [ retry; web ]))
    let errors = Manifest.publishErrors manifest
    Assert.Equal<string list>(
        [ DiagnosticCodes.GitHubReferenceNotPublishable.Code; DiagnosticCodes.GitHubReferenceNotPublishable.Code ],
        errors |> List.map _.Code
    )
    Assert.Equal($"""#github(repo = "acme/web", commit = "{commit}")""", textAt (manifestWith [ retry; web ]) (spanOf errors.Head))
    Assert.Empty(Manifest.publishErrors (okOf (Manifest.check "app.nyxp" (manifestWith []))))

[<Fact>]
let ``A file from GitHub is a module of the package`` () =
    use package = new TempPackage(repositories @ [ app [ retry ]; mainImporting "retry" "ignore(twice(2))" ])
    let found = okOf (Package.ofManifestFrom (storeFor package) (package.Path "app/app.nyxp"))
    Assert.Equal<string list>([ "retry" ], found.ReferencedFiles |> List.map fst)
    let build = Package.build found
    Assert.Empty(build.Diagnostics)
    Assert.True((Package.entryResult build).Value.Typed.IsSome)

[<Fact>]
let ``A package from GitHub is imported as a path dependency is`` () =
    use package = new TempPackage(repositories @ [ app [ web ]; mainImporting "acme.web/http" "ignore(status)" ])
    let found = okOf (Package.ofManifestFrom (storeFor package) (package.Path "app/app.nyxp"))
    Assert.Equal<string list>([ "acme.web" ], found.Dependencies |> List.map _.Manifest.Name)
    Assert.Empty((Package.build found).Diagnostics)

[<Fact>]
let ``A file from GitHub that declares a module name is a package of one file, which its entry names`` () =
    let entry = $"""(name = "snippets", from = #github(repo = "acme/snippets/named.nyx", commit = "{commit}"))"""
    use package = new TempPackage(repositories @ [ app [ entry ]; mainImporting "snippets/named" "ignore(three)" ])
    let found = okOf (Package.ofManifestFrom (storeFor package) (package.Path "app/app.nyxp"))
    Assert.Empty((Package.build found).Diagnostics)

[<Fact>]
let ``A file from GitHub that declares a module name is named as a package is`` () =
    let entry = $"""(name = "Snippets", from = #github(repo = "acme/snippets/named.nyx", commit = "{commit}"))"""
    use package = new TempPackage(repositories @ [ app [ entry ]; mainImporting "Snippets/named" "ignore(three)" ])
    let error = errorsOf (Package.ofManifestFrom (storeFor package) (package.Path "app/app.nyxp")) |> List.exactlyOne
    Assert.Contains(DiagnosticCodes.InvalidReferencedFile.Code, error)
    Assert.Contains("so it is a package of one file, named 'Snippets', but a package's name must be lower case", error)

[<Fact>]
let ``A script imports a file from GitHub that declares a module name from the package its install names`` () =
    let source = withFinalNewline $"""::install snippets github:acme/snippets/named.nyx@{commit}

import snippets/named

println(three)"""
    use package = new TempPackage(repositories @ [ "script.nyx", source ])
    let directives = Script.readFrom (storeFor package) (package.Path "script.nyx") source
    Assert.Empty(directives.Diagnostics)
    let result =
        Script.compileSourceReading (SeededPackages.user ()) CompileListener.none System.IO.File.ReadAllText directives Linters.none (package.Path "script.nyx") source
    Assert.Empty(result.Diagnostics)

[<Fact>]
let ``A file from GitHub imports only the standard library`` () =
    let entry = $"""(name = "importing", from = #github(repo = "acme/snippets/importing.nyx", commit = "{commit}"))"""
    let helpers = "app/helpers.nyx", withFinalNewline "module helpers\n\nexport def one = 1"
    use package = new TempPackage(repositories @ [ app [ entry ]; helpers; mainImporting "importing" "ignore(four)" ])
    let found = okOf (Package.ofManifestFrom (storeFor package) (package.Path "app/app.nyxp"))
    let errors = (Package.build found).Diagnostics |> List.filter Diagnostics.isError
    Assert.Contains(errors, fun error -> error.Code = DiagnosticCodes.InvalidReferencedFile.Code && error.Message.Contains "can import only the standard library, not 'helpers'")

[<Fact>]
let ``A build reads GitHub only from the cache, and says to pull what isn't there`` () =
    use package = new TempPackage([ app [ retry; web ]; mainImporting "retry" "ignore(twice(2))" ])
    let store = storeWith package (GitHub.cachedWith (fun _ _ -> failwith "a build doesn't download") (package.Path "cache"))
    let errors = errorsOf (Package.ofManifestFrom store (package.Path "app/app.nyxp"))
    Assert.Equal(2, errors.Length)
    for error in errors do
        Assert.Contains(DiagnosticCodes.PackageNotDownloaded.Code, error)
        Assert.Contains("is on GitHub, but it isn't in the package cache: run `nanyx pull` to fetch it", error)

/// GitHub's addresses as `GitHub.downloadingWith` asks for them, answered from `repositories`: a file from
/// raw.githubusercontent.com, a repository's zip from codeload.github.com, in one folder as GitHub makes it, and the
/// commit a tag points at from api.github.com. Each address asked for is added to `asked`.
let private fakeGitHub (package: TempPackage) (asked: Collections.Generic.List<string>) : GitHub.Get =
    fun _ address ->
        asked.Add address
        let raw = $"https://raw.githubusercontent.com/acme/snippets/{commit}/"
        if address.StartsWith raw then
            let file = package.Path $"github/acme/snippets/{commit}/{address.Substring raw.Length}"
            Result.Ok(if System.IO.File.Exists file then Some(System.IO.File.ReadAllBytes file) else None)
        elif address = $"https://codeload.github.com/acme/web/zip/{commit}" then
            use stream = new System.IO.MemoryStream()
            (
                use zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true)
                for file in System.IO.Directory.GetFiles(package.Path $"github/acme/web/{commit}") do
                    use writer = new System.IO.StreamWriter(zip.CreateEntry($"web-{commit}/{System.IO.Path.GetFileName file}").Open())
                    writer.Write(System.IO.File.ReadAllText file)
            )
            Result.Ok(Some(stream.ToArray()))
        elif address = "https://api.github.com/repos/acme/web/commits/v1.0" then
            Result.Ok(Some(Text.Encoding.UTF8.GetBytes commit))
        else
            Result.Ok None

[<Fact>]
let ``Pull fetches a file and a package from GitHub into the cache, and the build uses them`` () =
    use package = new TempPackage(repositories @ [ app [ retry; web ]; mainImporting "acme.web/http" "ignore(status)" ])
    let asked = Collections.Generic.List<string>()
    let cache = package.Path "cache"
    let pulled = okOf (pullFrom (storeWith package (GitHub.downloadingWith (fakeGitHub package asked) cache)) (package.Path "app/app.nyxp"))
    Assert.Contains("acme.web 1.2.0 (", pulled |> String.concat "\n")
    Assert.True(System.IO.File.Exists(GitHub.fileIn cache { Owner = "acme"; Name = "snippets" } commit "retry.nyx"))
    Assert.True(System.IO.File.Exists(System.IO.Path.Combine(GitHub.treeIn cache { Owner = "acme"; Name = "web" } commit, "web.nyxp")))
    let fetched = asked.Count
    let store = storeWith package (GitHub.cachedWith (fakeGitHub package asked) cache)
    Assert.Empty((Package.build (okOf (Package.ofManifestFrom store (package.Path "app/app.nyxp")))).Diagnostics)
    // Pulling again finds both in the cache.
    okOf (pullFrom (storeWith package (GitHub.downloadingWith (fakeGitHub package asked) cache)) (package.Path "app/app.nyxp")) |> ignore
    Assert.Equal(fetched, asked.Count)

[<Fact>]
let ``A tag is resolved through GitHub's API, once`` () =
    use package = new TempPackage([])
    let asked = Collections.Generic.List<string>()
    let fetcher = GitHub.cachedWith (fakeGitHub package asked) (package.Path "cache")
    let web = { Owner = "acme"; Name = "web" }
    Assert.Equal<Result<string, FetchFailure>>(Result.Ok commit, fetcher.Resolve web "v1.0")
    Assert.Equal<Result<string, FetchFailure>>(Result.Ok commit, fetcher.Resolve web "v1.0")
    Assert.Equal<string list>([ "https://api.github.com/repos/acme/web/commits/v1.0" ], List.ofSeq asked)
    Assert.Equal<Result<string, FetchFailure>>(Result.Error(FetchFailed "'acme/web' has no tag or branch 'v9'"), fetcher.Resolve web "v9")

[<Fact>]
let ``The editor offers to pin a tag to the commit it points at`` () =
    let text = manifestWith [ """(package = "acme.web", from = #github(repo = "acme/web", commit = "v1.0"))""" ]
    use package = new TempPackage(repositories @ [ "app/app.nyxp", text; mainImporting "acme.web/http" "ignore(status)" ])
    let diagnostic =
        (Package.compileManifestFrom (storeFor package) (package.Path "app/app.nyxp") text).Diagnostics
        |> List.find (fun diagnostic -> diagnostic.Code = DiagnosticCodes.GitHubReferenceNotPinned.Code)
    let fix = diagnostic.Fixes |> List.exactlyOne
    Assert.Equal($"Pin to {commit}", fix.Title)
    let pinned = applyFix text fix
    Assert.Contains($"""repo = "acme/web", commit = "{commit}"))""", pinned)
    Assert.True((Manifest.check "app.nyxp" pinned).IsOk)

[<Fact>]
let ``The editor offers to pin a reference with no commit to its default branch's commit`` () =
    let text = manifestWith [ """(package = "acme.web", from = #github(repo = "acme/web"))""" ]
    use package = new TempPackage([])
    let store = storeWith package (GitHub.inDirectory "unused" (Map.ofList [ "acme/web@HEAD", commit ]))
    let diagnostic = (Package.compileManifestFrom store (package.Path "app.nyxp") text).Diagnostics |> List.exactlyOne
    Assert.Contains($"""repo = "acme/web", commit = "{commit}"))""", applyFix text diagnostic.Fixes.Head)

[<Fact>]
let ``No pin is offered when the commit can't be found`` () =
    let text = manifestWith [ """(package = "acme.web", from = #github(repo = "acme/web", commit = "v1.0"))""" ]
    use package = new TempPackage([])
    let store = storeWith package GitHub.unsupported
    let diagnostic = (Package.compileManifestFrom store (package.Path "app.nyxp") text).Diagnostics |> List.exactlyOne
    Assert.Equal(DiagnosticCodes.GitHubReferenceNotPinned.Code, diagnostic.Code)
    Assert.Empty(diagnostic.Fixes)

[<Fact>]
let ``A script's dependency directive names a file on GitHub`` () =
    let source = withFinalNewline $"""::install retry github:acme/snippets/retry.nyx@{commit}

import retry

println(twice(2))"""
    use package = new TempPackage(repositories @ [ "script.nyx", source ])
    let directives = Script.readFrom (storeFor package) (package.Path "script.nyx") source
    Assert.Empty(directives.Diagnostics)
    let result =
        Script.compileSourceReading (SeededPackages.user ()) CompileListener.none System.IO.File.ReadAllText directives Linters.none (package.Path "script.nyx") source
    Assert.Empty(result.Diagnostics)

[<Fact>]
let ``A script's dependency directive names a package on GitHub`` () =
    let source = withFinalNewline $"""::install acme.web github:acme/web@{commit}

import acme.web/http

println(status)"""
    use package = new TempPackage(repositories @ [ "script.nyx", source ])
    let directives = Script.readFrom (storeFor package) (package.Path "script.nyx") source
    Assert.Empty(directives.Diagnostics)

[<Fact>]
let ``A script's GitHub reference must be pinned to a commit`` () =
    let source = withFinalNewline """::install retry github:acme/snippets/retry.nyx@v1.0

println(twice(2))"""
    let directives = Script.readFrom (SeededPackages.user ()) "script.nyx" source
    let error = directives.Diagnostics |> List.exactlyOne
    Assert.Equal(DiagnosticCodes.GitHubReferenceNotPinned.Code, error.Code)

/// A script that installs `retry` and `acme.web` from GitHub, pinned to `commit`.
let private scriptOnGitHub =
    withFinalNewline $"""::install retry github:acme/snippets/retry.nyx@{commit}
::install acme.web github:acme/web@{commit}

import retry

println(twice(2))"""

[<Fact>]
let ``Pulling a script fetches the file and the package it installs from GitHub, and lists them`` () =
    use package = new TempPackage(repositories @ [ "script.nyx", scriptOnGitHub ])
    let asked = Collections.Generic.List<string>()
    let cache = package.Path "cache"
    let pull () =
        okOf (Script.pull (storeWith package (GitHub.downloadingWith (fakeGitHub package asked) cache)) (package.Path "script.nyx") scriptOnGitHub)
    Assert.Equal<string list>(
        [ "retry github:acme/snippets/retry.nyx@1f8ae8b (downloaded)"; "acme.web github:acme/web@1f8ae8b (downloaded)" ],
        (pull ()).Lines
    )
    Assert.True(System.IO.File.Exists(GitHub.fileIn cache { Owner = "acme"; Name = "snippets" } commit "retry.nyx"))
    Assert.True(System.IO.Directory.Exists(GitHub.treeIn cache { Owner = "acme"; Name = "web" } commit))
    let fetched = asked.Count
    Assert.Equal<string list>(
        [ "retry github:acme/snippets/retry.nyx@1f8ae8b (in the cache)"; "acme.web github:acme/web@1f8ae8b (in the cache)" ],
        (pull ()).Lines
    )
    Assert.Equal(fetched, asked.Count)

[<Fact>]
let ``Running a script fetches what it installs from GitHub first, so its build finds it`` () =
    use package = new TempPackage(repositories @ [ "script.nyx", scriptOnGitHub ])
    let asked = Collections.Generic.List<string>()
    let cache = package.Path "cache"
    okOf (Script.pullForRun (storeWith package (GitHub.downloadingWith (fakeGitHub package asked) cache)) (package.Path "script.nyx") scriptOnGitHub)
    |> ignore
    let store = storeWith package (GitHub.cachedWith (fun _ _ -> failwith "a build doesn't download") cache)
    Assert.Empty((Script.readFrom store (package.Path "script.nyx") scriptOnGitHub).Diagnostics)

[<Fact>]
let ``Pulling a script says which file from GitHub can't be fetched`` () =
    let source = withFinalNewline $"""::install gone github:acme/snippets/gone.nyx@{commit}

println(1)"""
    use package = new TempPackage(repositories @ [ "script.nyx", source ])
    let store = storeWith package (GitHub.downloadingWith (fakeGitHub package (Collections.Generic.List<string>())) (package.Path "cache"))
    let errors = errorsOf (Script.pull store (package.Path "script.nyx") source)
    Assert.Equal<string list>([ $"'gone', 'acme/snippets/gone.nyx', can't be fetched from GitHub: 'acme/snippets' has no file 'gone.nyx' at {commit}" ], errors)

[<Fact>]
let ``Bringing a package's lockfile up to date fetches what it reads from GitHub, as a run of it does`` () =
    use package = new TempPackage(repositories @ [ app [ retry; web ]; mainImporting "retry" "ignore(twice(2))" ])
    let asked = Collections.Generic.List<string>()
    let cache = package.Path "cache"
    match PackageDependencies.update (storeWith package (GitHub.downloadingWith (fakeGitHub package asked) cache)) (package.Path "app/app.nyxp") false with
    | Result.Ok _ -> ()
    | Result.Error failure -> failwith $"{failure}"
    let store = storeWith package (GitHub.cachedWith (fun _ _ -> failwith "a build doesn't download") cache)
    Assert.Empty((Package.build (okOf (Package.ofManifestFrom store (package.Path "app/app.nyxp")))).Diagnostics)

[<Fact>]
let ``Pulling a script with nothing to pull says so`` () =
    let source = withFinalNewline "println(1)"
    use package = new TempPackage([ "script.nyx", source ])
    let pulled = okOf (Script.pull (storeWith package GitHub.unsupported) (package.Path "script.nyx") source)
    Assert.Equal<string list>([ "script.nyx has no dependencies to pull" ], pulled.Lines)
