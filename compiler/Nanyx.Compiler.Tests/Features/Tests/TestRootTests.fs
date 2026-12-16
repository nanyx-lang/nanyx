/// The root of a package's test build (see `Package.testResult`), which imports each module with tests.
module Nanyx.Compiler.Tests.Features.TestRoots

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``A test build's root reuses the build's checks of the package's modules`` () =
    // The root was compiled with itself added to the package's files, which made it another package to the cache of
    // checked source files, so each module with tests, and each module those import, was checked a second time.
    let files =
        [ "app.nyxp", $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""
          "src/shared.nyx", "module shared\n\nexport def twice: int -> int = { n -> n * 2 }\n"
          "src/checks.nyx",
          "module checks\n\nimport shared\n\nexport def quadruple: int -> int = { n -> twice(twice(n)) }\n\n@test\ndef `quadruples` = {\n  assert(quadruple(1) == 4)\n}\n" ]
    use package = new TempPackage(files)
    let store = SeededPackages.user ()
    let found = Package.findIn store package.Root |> Result.defaultWith (String.concat "\n" >> failwith)
    let build = Package.testBuild store false found |> Result.defaultWith failwith
    let root = (Package.testResult build).Value
    Assert.Empty(build.Diagnostics @ root.Diagnostics |> List.map (fun d -> d.Code + " " + d.Message))
    let quadrupleIds (result: CompileResult) =
        result.Typed.Value.Symbols
        |> Map.values
        |> Seq.filter (fun symbol -> symbol.Name = "quadruple" && symbol.Declaration.File.EndsWith "checks.nyx")
        |> Seq.map _.Id
        |> Set.ofSeq
    let built = build.Results |> List.map (snd >> quadrupleIds) |> Set.unionMany
    Assert.Equal(1, built.Count)
    Assert.Equal<Set<int64>>(built, quadrupleIds root)

[<Fact>]
let ``A second test build in the process gives the test root it made, until a module it tests changes`` () =
    // The root is no file of the package's, so no check of it was kept: every test build checked and compiled it again,
    // and its typed module, made afresh, sent the backend through every function of the program again.
    let files =
        [ "app.nyxp", $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""
          "src/checks.nyx", "module checks\n\nexport def twice: int -> int = { n -> n * 2 }\n\n@test\ndef `doubles` = {\n  assert(twice(2) == 4)\n}\n" ]
    use package = new TempPackage(files)
    let store = SeededPackages.user ()
    let root () =
        let found = Package.findIn store package.Root |> Result.defaultWith (String.concat "\n" >> failwith)
        let build = Package.testBuild store false found |> Result.defaultWith failwith
        (Package.testResult build).Value.Typed.Value
    // The compiles of the modules it tests are given back from the build after the one that checked them (see
    // `KeptCompiles`), and the root with them.
    root () |> ignore
    let kept = root ()
    Assert.Same(kept, root ())
    System.IO.File.AppendAllText(package.Path "src/checks.nyx", "\n-- edited\n")
    let edited = root ()
    Assert.NotSame(kept, edited)
    Assert.Equal<string list>([ "doubles" ], edited.Tests |> List.map _.Name)
    root () |> ignore
    let keptAgain = root ()
    Assert.NotSame(kept, keptAgain)
    Assert.Same(keptAgain, root ())
