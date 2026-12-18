/// The official linter's package, `nanyx.lint`, shipped with the compiler and run as any linter package is (see the
/// Linters page in Deep dives).
module Nanyx.Compiler.Tests.Features.Linters.OfficialLinterPackage

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``A manifest's nanyx.lint entry is the shipped package, read offline`` () =
    use package =
        new TempPackage(
            [ "demo.nyxp",
              $"""(package = (name = "demo", version = "0.1.0"), linters = [(package = "nanyx.lint", from = #version("{Toolchain.version}"), settings = (rules = (unusedBindings = #error)))])"""
              "main.nyx", "export module main\n\nexport def answer = 42\n" ]
        )
    match Package.findIn (SeededPackages.user ()) package.Root with
    | Result.Ok found ->
        let linter = Assert.Single(found.LinterPackages)
        Assert.Equal("default", linter.Declaration.Name)
        Assert.Equal(Some(Some Severity.Error), linter.Severities |> Map.tryFind "default/unusedBindings")
        Assert.Equal(Toolchain.version, linter.Package.Manifest.Version)
    | Result.Error errors -> failwith (String.concat "\n" errors)

[<Fact>]
let ``A manifest's nanyx.lint entry may leave out its version, which is the compiler's`` () =
    use package =
        new TempPackage(
            [ "demo.nyxp", """(package = (name = "demo", version = "0.1.0"), linters = [(package = "nanyx.lint")])"""
              "main.nyx", "export module main\n\nexport def answer = 42\n" ]
        )
    match Package.findIn (SeededPackages.user ()) package.Root with
    | Result.Ok found -> Assert.Equal(Toolchain.version, (Assert.Single(found.LinterPackages)).Package.Manifest.Version)
    | Result.Error errors -> failwith (String.concat "\n" errors)

[<Fact>]
let ``A script's ::linter nanyx.lint is the shipped package's seeded copy`` () =
    let directives = Script.readFrom (SeededPackages.user ()) "" "::linter nanyx.lint\n\nprintln(\"hi\")\n"
    Assert.Empty(directives.Diagnostics)
    let linter = Assert.Single(directives.LinterPackages)
    Assert.Equal(LinterPackages.official, linter.Package.Manifest.Name)
    Assert.Equal(Toolchain.version, linter.Package.Manifest.Version)

[<Fact>]
let ``Where the package can't be made, the official linter fails each module, saying why`` () =
    let directives = Script.readFrom (SeededPackages.user ()) "" "::linter nanyx.lint\n\nprintln(\"hi\")\n"
    let options = Script.linterOptions (fun _ -> Result.Error "not here") directives
    Assert.Equal<string list>([ "default" ], options.Linters |> List.map _.Name)
    let result = Compiler.compileWith options "println(\"hi\")\n"
    let failed = Assert.Single(result.Diagnostics)
    Assert.Equal(("default/linterFailed", "The linter 'default' failed: not here"), (failed.Code, failed.Message))

[<Fact>]
let ``The official linter runs as its package`` () =
    let result = Compiler.compileWith { Linters = [ officialLinter.Value ]; Severities = Map.empty } "def unused = 1\n\nprintln(\"hi\")\n"
    Assert.Equal<string list>([ "default/unusedPrivateDefinitions" ], result.Diagnostics |> List.map _.Code)

[<Fact>]
let ``A shipped linter is made once a process, so a compile that asks for it again reads none of its files`` () =
    officialLinter.Value |> ignore
    let store = SeededPackages.user ()
    let directives = Script.readFrom store "" "::linter nanyx.lint\n\nprintln(\"hi\")\n"
    let linter = Assert.Single(directives.LinterPackages)
    let runner = Transpiler.Wasm.LintBuild.runner Nanyx.Runtime.WasmLinter.load
    let first = okOf (LintBuilds.make store runner linter |> Result.mapError List.singleton)
    let again = okOf (LintBuilds.make store runner linter |> Result.mapError List.singleton)
    Assert.Same(first, again)
