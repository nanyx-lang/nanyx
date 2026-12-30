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
    Assert.Equal<Set<SymbolId>>(built, quadrupleIds root)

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
    let first = root ()
    Assert.Same(first, root ())
    System.IO.File.AppendAllText(package.Path "src/checks.nyx", "\n-- edited\n")
    let edited = root ()
    Assert.NotSame(first, edited)
    Assert.Equal<string list>([ "doubles" ], edited.Tests |> List.map _.Name)
    Assert.Same(edited, root ())

[<Fact>]
let ``A second test build gives the test root it made when another compile has since read more of the library`` () =
    // The checks of the library's modules are shared by every compile in the process, and made when one asks for them. One
    // that the first build's compile never asked for, and another program's did after it, had the second build compile the
    // package's module again, though nothing it had read was different. A test run beside the one above did that to it.
    let files =
        [ "app.nyxp", $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""
          "src/checks.nyx", "module checks\n\nexport def twice: int -> int = { n -> n * 2 }\n\n@test\ndef `doubles` = {\n  assert(twice(2) == 4)\n}\n" ]
    use package = new TempPackage(files)
    let store = SeededPackages.user ()
    let root () =
        let found = Package.findIn store package.Root |> Result.defaultWith (String.concat "\n" >> failwith)
        let build = Package.testBuild store false found |> Result.defaultWith failwith
        (Package.testResult build).Value.Typed.Value
    let first = root ()
    let other =
        "module main\n\nimport nanyx/collections.mutable\nimport nanyx/collections\nimport nanyx.cli/console\n\n@entry\ndef main = {\n  println(memory { MArray.length(MArray.init(3, { i -> i })) })\n}\n"
    Assert.Empty((compileWithConsoleCore other).Diagnostics)
    Assert.Same(first, root ())

[<Fact>]
let ``A test build's root is checked again when what it imports shows something else, and not for an edit to a body`` () =
    // The root is checked in two parts (see `Compiler.typecheckKeptRoot`): its own check, which reads what the modules
    // it imports show, is kept, and its program is gathered onto it at each build. Its own definition is then the
    // object it was, where a root checked again has another.
    let checks (body: string) (tests: string) =
        $"module checks\n\nexport def twice: int -> int = {{ n -> {body} }}\n\n@test\ndef `doubles` = {{\n  assert(twice(2) == 4)\n}}\n{tests}"
    let files =
        [ "app.nyxp", $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""
          "src/checks.nyx", checks "n * 2" "" ]
    use package = new TempPackage(files)
    let store = SeededPackages.user ()
    let root () =
        let found = Package.findIn store package.Root |> Result.defaultWith (String.concat "\n" >> failwith)
        let build = Package.testBuild store false found |> Result.defaultWith failwith
        let root = (Package.testResult build).Value
        Assert.Empty(build.Diagnostics @ root.Diagnostics |> List.map (fun d -> d.Code + " " + d.Message))
        root.Typed.Value
    let own (typed: TypedModule) = List.last typed.Module
    let first = root ()
    System.IO.File.WriteAllText(package.Path "src/checks.nyx", checks "2 * n" "")
    let afterBody = root ()
    // The program is the edited one's, and the root's own check the one it had.
    Assert.NotSame(first, afterBody)
    Assert.NotEqual<Parser.Program.TopLevelItem list>(first.Module, afterBody.Module)
    Assert.Same(own first, own afterBody)
    // A test more is another root, which counts through the tests of each module.
    System.IO.File.WriteAllText(package.Path "src/checks.nyx", checks "2 * n" "\n@test\ndef `doubles again` = {\n  assert(twice(3) == 6)\n}\n")
    let afterTest = root ()
    Assert.NotSame(own afterBody, own afterTest)
    Assert.Equal<string list>([ "doubles"; "doubles again" ], afterTest.Tests |> List.map _.Name)