module Nanyx.Compiler.Tests.Features.PackageBuilds

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private manifest =
    $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""

let private shared =
    """
module shared

export def twice: int -> int = { n -> n * 2 }
"""

let private user (name: string) =
    $"""
module {name}

import shared

export def run: int -> int = {{ n -> twice(n) }}
"""

[<Fact>]
let ``A package build checks each module once, however many of its files import it`` () =
    // #698: each file's compile checked again every module it imports. A module checked once gives each importer
    // the same symbols, which a second check would number afresh.
    let files =
        [ "app.nyxp", manifest; "src/shared.nyx", shared; "src/a.nyx", user "a"; "src/b.nyx", user "b"; "src/c.nyx", user "c" ]
    use package = new TempPackage(files |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    let build =
        match Package.findIn (SeededPackages.user ()) package.Root with
        | Result.Ok found -> Package.build found
        | Result.Error errors -> failwith (String.concat "\n" errors)
    Assert.Empty build.Diagnostics
    let twiceSymbols (result: CompileResult) =
        result.Typed.Value.Symbols
        |> Map.values
        |> Seq.filter (fun symbol -> symbol.Name = "twice" && symbol.Declaration.File.EndsWith "shared.nyx")
        |> Seq.map _.Id
        |> Set.ofSeq
    let seen = build.Results |> List.map (snd >> twiceSymbols)
    Assert.Equal(4, seen.Length)
    Assert.All(seen, fun ids -> Assert.Equal(1, ids.Count))
    Assert.Equal(1, (Set.unionMany seen).Count)

/// The package in `directory` of `package`, found as `nanyx build` finds it.
let private found (package: TempPackage) (directory: string) =
    match Package.findIn (SeededPackages.user ()) (package.Path directory) with
    | Result.Ok found -> found
    | Result.Error errors -> failwith (String.concat "\n" errors)

[<Fact>]
let ``A package build checks a dependency's module once, though another build checks it between the package's files`` () =
    // #3834: a later file of the build found the module its earlier file checked only in the process's cache of checked
    // source files, which keeps one check of each file. A build of another package in the process, meanwhile, put its own
    // check there, and the later file checked the module again: the program had two checks of it, its syntax from one and
    // its types from the other, and the backend found a definition without a type.
    let utilManifest = """(package = (name = "acme.util", version = "0.1.0"))"""
    let appManifest (name: string) =
        $"""(package = (name = "{name}", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry}, dependencies = [(package = "acme.util", from = #path("../util"))])"""
    let importer (name: string) =
        $"""
module {name}

import acme.util/numbers

export def run: int -> int = {{ n -> twice(n) }}
"""
    let files =
        [ "util/util.nyxp", utilManifest
          "util/numbers.nyx", "\nexport module numbers\n\nexport def twice: int -> int = { n -> n * 2 }\n"
          "app/app.nyxp", appManifest "app"
          "app/src/a.nyx", importer "a"
          "app/src/b.nyx", importer "b"
          "other/other.nyxp", appManifest "other"
          "other/src/c.nyx", importer "c" ]
    use package = new TempPackage(files |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    let other = found package "other"
    let between =
        { new CompileListener with
            member _.FileStarted file =
                if file.EndsWith "b.nyx" then Assert.Empty((Package.build other).Diagnostics)
            member _.ModuleStarted _ = ()
            member _.ModuleFinished(_, _) = ()
            member _.ModuleReused _ = () }
    let build = Package.buildReporting between (found package "app")
    Assert.Empty build.Diagnostics
    let twiceSymbols (result: CompileResult) =
        result.Typed.Value.Symbols
        |> Map.values
        |> Seq.filter (fun symbol -> symbol.Name = "twice" && symbol.Declaration.File.EndsWith "numbers.nyx")
        |> Seq.map _.Id
        |> Set.ofSeq
    let seen = build.Results |> List.map (snd >> twiceSymbols)
    Assert.Equal(2, seen.Length)
    Assert.Equal(1, (Set.unionMany seen).Count)

[<Fact>]
let ``A second build in the process checks only the files that changed, and those that import what shows something else`` () =
    // A file no other file imports was checked again by every build, though nothing it read had changed: a warm
    // `nanyx test` under the compile server spent most of its check on files nobody had touched.
    let files =
        [ "app.nyxp", manifest; "src/shared.nyx", shared; "src/a.nyx", user "a"; "src/lone.nyx", "\nmodule lone\n\nexport def one: int = 1\n" ]
    use package = new TempPackage(files |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    // Another package's build, as `lone.nyx`'s first check starts, keeps its own record of the console host's prelude,
    // which every file is offered: `lone.nyx` is kept all the same, since the record is of the same check.
    use other = new TempPackage([ "app.nyxp", manifest; "src/other.nyx", "\nmodule other\n\nexport def two: int = 2\n" ])
    let mutable buildOther = true
    let checks = System.Collections.Concurrent.ConcurrentQueue<string>()
    let listener =
        { new CompileListener with
            member _.FileStarted file =
                if buildOther && file.EndsWith "lone.nyx" then
                    buildOther <- false
                    Assert.Empty((Package.build (found other ".")).Diagnostics)
            member _.ModuleStarted key = checks.Enqueue(System.IO.Path.GetFileName key)
            member _.ModuleFinished(_, _) = ()
            member _.ModuleReused _ = () }
    let checked () =
        checks.Clear()
        let build = Package.buildReporting listener (found package ".")
        Assert.Empty build.Diagnostics
        checks |> Seq.filter (fun name -> name.EndsWith ".nyx") |> Seq.sort |> List.ofSeq
    Assert.Equal<string list>([ "a.nyx"; "lone.nyx"; "shared.nyx" ], checked ())
    Assert.Equal<string list>([], checked ())
    // A comment changes nothing the file shows the files that import it, so their checks stand (see `KeptModules`).
    System.IO.File.AppendAllText(package.Path "src/shared.nyx", "\n-- edited\n")
    Assert.Equal<string list>([ "shared.nyx" ], checked ())
    // An export does.
    System.IO.File.AppendAllText(package.Path "src/shared.nyx", "\nexport def another: int = 2\n")
    Assert.Equal<string list>([ "a.nyx"; "shared.nyx" ], checked ())
    System.IO.File.AppendAllText(package.Path "src/lone.nyx", "\n-- edited\n")
    Assert.Equal<string list>([ "lone.nyx" ], checked ())

[<Fact>]
let ``A second build in the process lints only the files it checked again`` () =
    // Every build ran every linter over every file of the package, the files whose checks it reused among them: a
    // warm check of a package nobody had touched spent most of its time linting.
    let files = [ "app.nyxp", manifest; "src/shared.nyx", shared; "src/a.nyx", user "a"; "src/lone.nyx", "\nmodule lone\n\nexport def one: int = 1\n" ]
    use package = new TempPackage(files |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    let linted = System.Collections.Concurrent.ConcurrentQueue<string>()
    let rule = { Id = "everyDef"; Title = "Every def"; DefaultSeverity = Severity.Warning; Unnecessary = false; Description = "" }
    let reporting (name: string) =
        { Name = name
          Package = $"{name}.lint"
          Rules = [ rule ]
          Lint =
            fun model ->
                linted.Enqueue(System.IO.Path.GetFileName model.File)
                model.Syntax
                |> List.choose (fun item ->
                    match item.Kind with
                    | Parser.Program.Def _ -> Some { Rule = "everyDef"; Span = item.Span; Message = "a def"; Related = []; Fixes = []; Subject = None }
                    | _ -> None) }
    let linter = reporting "test"
    let lintedWith (options: LinterOptions) =
        linted.Clear()
        let build = Package.build { found package "." with Linters = options }
        // What an earlier run reported of a file is reported again, whether or not the linter ran over it.
        Assert.Equal<string list>([ "test/everyDef"; "test/everyDef"; "test/everyDef" ], build.Diagnostics |> List.map _.Code)
        linted |> Seq.sort |> List.ofSeq
    let options = { Linters = [ linter ]; Severities = Map.empty }
    Assert.Equal<string list>([ "a.nyx"; "lone.nyx"; "shared.nyx" ], lintedWith options)
    Assert.Equal<string list>([], lintedWith options)
    // The file that imports it stands, so it isn't linted again either.
    System.IO.File.AppendAllText(package.Path "src/shared.nyx", "\n-- edited\n")
    Assert.Equal<string list>([ "shared.nyx" ], lintedWith options)
    // Another linter, though it is the same rules under the same name, may say something else, as may other severities.
    Assert.Equal<string list>([ "a.nyx"; "lone.nyx"; "shared.nyx" ], lintedWith { options with Linters = [ reporting "test" ] })
    linted.Clear()
    let off = Package.build { found package "." with Linters = { options with Severities = Map.ofList [ "test/everyDef", None ] } }
    Assert.Empty off.Diagnostics
    Assert.Equal(3, linted.Count)

[<Fact>]
let ``A second build in the process gives the typed module it made of each file it didn't check again`` () =
    // Every build resolved the types of every node of every file again, the files whose checks it reused among them.
    // The same compile is the same typed module, which the backend of a process that keeps builds knows it has compiled.
    let files = [ "app.nyxp", manifest; "src/shared.nyx", shared; "src/a.nyx", user "a"; "src/lone.nyx", "\nmodule lone\n\nexport def one: int = 1\n" ]
    use package = new TempPackage(files |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    let compiles () =
        let build = Package.build (found package ".")
        Assert.Empty build.Diagnostics
        build.Results |> List.map (fun (file, result) -> System.IO.Path.GetFileName file, result) |> Map.ofList
    let first = compiles ()
    let second = compiles ()
    let same (one: Map<string, CompileResult>) (other: Map<string, CompileResult>) =
        [ for file in [ "a.nyx"; "lone.nyx"; "shared.nyx" ] do if obj.ReferenceEquals(one[file].Typed.Value, other[file].Typed.Value) then file ]
    Assert.Equal<string list>([ "a.nyx"; "lone.nyx"; "shared.nyx" ], same first second)
    System.IO.File.AppendAllText(package.Path "src/shared.nyx", "\n-- edited\n")
    // An edit that changes nothing the file shows changes its check alone. A file that imports it stands, and one it
    // didn't reach inlines nothing from it and reads only its contexts, which are as they were: the compile of each
    // is given back.
    let third = compiles ()
    Assert.Equal<string list>([ "a.nyx"; "lone.nyx" ], same second third)
    // One that changes what it shows changes the check of each file that imports it too.
    System.IO.File.AppendAllText(package.Path "src/shared.nyx", "\nexport def another: int = 2\n")
    let fourth = compiles ()
    Assert.Equal<string list>([ "lone.nyx" ], same third fourth)
    Assert.Equal<string list>([ "a.nyx"; "lone.nyx"; "shared.nyx" ], same fourth (compiles ()))
