module Nanyx.Compiler.Tests.Features.PackageImports

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private manifest =
    $"""(package = (name = "acme.web", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""

let private greetings (name: string) =
    $"""
module {name}

export def greet: string -> string = {{ name -> "Hello, " ++ name }}
"""

let private main (import: string) =
    $"""
module main

import {import}

@entry
def main = {{
  println(greet("Ada"))
}}
"""

/// An `@entry` that imports nothing of the package's.
let private plainMain =
    """
module main

@entry
def main = {
  println("hi")
}
"""

/// The package's diagnostics, each as its code, the file it is in and its message.
let private buildOf (files: (string * string) list) =
    use package = new TempPackage(("acme.web.nyxp", manifest) :: files |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    match Package.findIn (SeededPackages.user ()) package.Root with
    | Result.Ok found ->
        (Package.build found).Diagnostics
        |> List.map (fun diagnostic ->
            let file = diagnostic.Span |> Option.map (fun span -> Path.GetRelativePath(package.Root, span.File).Replace('\\', '/'))
            diagnostic.Code, file, diagnostic.Message)
    | Result.Error errors -> failwith (String.concat "\n" errors)

[<Theory>]
[<InlineData("greetings")>]
[<InlineData("acme.web/greetings")>]
let ``A package imports its own module by its name, wherever its file is`` (import: string) =
    Assert.Empty(buildOf [ "src/deep/er/greetings.nyx", greetings "greetings"; "src/main.nyx", main import ])

[<Fact>]
let ``A module is found by the name it declares, not its file's name`` () =
    Assert.Empty(buildOf [ "src/hello.nyx", greetings "greetings"; "src/main.nyx", main "greetings" ])

[<Fact>]
let ``Importing a module by a name its file does not declare names both names`` () =
    let code, file, message = Assert.Single(buildOf [ "src/greetings.nyx", greetings "salutations"; "src/main.nyx", main "greetings" ])
    Assert.Equal(DiagnosticCodes.ImportNotFound.Code, code)
    Assert.Equal(Some "src/main.nyx", file)
    Assert.Equal(
        "The package 'acme.web' has no module 'greetings', but 'src/greetings.nyx' declares the module name 'salutations', not 'greetings'",
        message)

/// Two modules that import each other.
let private cycle =
    [ "src/numbers.nyx",
      """module numbers

import sums as (two)

export def one = 1
def three = two + one
"""
      "src/sums.nyx",
      """module sums

import numbers as (one)

export def two = one + one
export def four = two + two
""" ]

[<Fact>]
let ``Two modules that import each other are an import cycle at each import`` () =
    let diagnostics = buildOf cycle
    Assert.Equal<(string * string option) list>(
        [ DiagnosticCodes.ImportCycle.Code, Some "src/numbers.nyx"; DiagnosticCodes.ImportCycle.Code, Some "src/sums.nyx" ],
        diagnostics |> List.map (fun (code, file, _) -> code, file) |> List.distinct |> List.sort)

[<Fact>]
let ``A package compiled as an editor compiles it reports an import cycle at each import`` () =
    let library = """(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]))"""
    use package = new TempPackage(("app.nyxp", library) :: cycle |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    let results = (Package.compilePackageReading (SeededPackages.user ()) File.ReadAllText (package.Path "src/numbers.nyx")).Value
    // Each file's error is at its own import, the line after its `module` line and a blank one.
    let diagnostics =
        results
        |> List.collect (fun (file, result) ->
            result.Diagnostics
            |> List.map (fun diagnostic ->
                let span = diagnostic.Import |> Option.orElse diagnostic.Span
                Path.GetFileName file, diagnostic.Code, span |> Option.map (fun span -> Path.GetFileName span.File, span.StartLine), diagnostic.Message))
        |> List.distinct
        |> List.sort
    let cycleThrough file = $"'{Path.GetFullPath(package.Path file)}' imports this module, directly or through others, so the imports make a cycle"
    Assert.Equal<(string * string * (string * int) option * string) list>(
        [ "numbers.nyx", DiagnosticCodes.ImportCycle.Code, Some ("numbers.nyx", 2), cycleThrough "src/numbers.nyx"
          "sums.nyx", DiagnosticCodes.ImportCycle.Code, Some ("sums.nyx", 2), cycleThrough "src/sums.nyx" ],
        diagnostics)

[<Fact>]
let ``An unknown module of the package suggests close names`` () =
    let code, _, message = Assert.Single(buildOf [ "src/lib.nyx", greetings "greetings"; "src/main.nyx", main "greeting" ])
    Assert.Equal(DiagnosticCodes.ImportNotFound.Code, code)
    Assert.Equal("The package 'acme.web' has no module 'greeting': did you mean 'greetings'?", message)

[<Fact>]
let ``A module of another package cannot be imported`` () =
    let code, _, message = Assert.Single(buildOf [ "src/greetings.nyx", greetings "greetings"; "src/main.nyx", main "acme.core/greetings" ])
    Assert.Equal(DiagnosticCodes.ImportNotFound.Code, code)
    Assert.StartsWith("There is no package 'acme.core' to import from", message)

/// A module whose third line doesn't parse (#2025).
let private unparsed (name: string) =
    $"""
module {name}

export def = 1
"""

[<Fact>]
let ``A module of the package that doesn't parse is reported once, at its own file, not as declaring no name`` () =
    let code, file, _ = Assert.Single(buildOf [ "src/greetings.nyx", unparsed "greetings"; "src/main.nyx", main "greetings" ])
    Assert.Equal(DiagnosticCodes.SyntaxError.Code, code)
    Assert.Equal(Some "src/greetings.nyx", file)

[<Fact>]
let ``Compiling the file that imports a module that doesn't parse reports the module's parse error`` () =
    use package =
        new TempPackage(
            [ "acme.web.nyxp", manifest
              "src/greetings.nyx", (unparsed "greetings").ReplaceLineEndings "\n"
              "src/main.nyx", (main "greetings").ReplaceLineEndings "\n" ]
        )
    let mainFile = package.Path "src/main.nyx"
    let result = Package.compileSourceWith (SeededPackages.user ()) Linters.none mainFile (File.ReadAllText mainFile)
    let diagnostic = Assert.Single result.Diagnostics
    Assert.Equal(DiagnosticCodes.SyntaxError.Code, diagnostic.Code)
    Assert.Equal(Some (Path.GetFullPath(package.Path "src/greetings.nyx")), diagnostic.Span |> Option.map _.File)
    // `export def = 1`, the fourth line, after the blank one the text starts with.
    Assert.Equal(Some 3, diagnostic.Span |> Option.map _.StartLine)

[<Fact>]
let ``An unknown module names the package's files that don't parse`` () =
    let diagnostics = buildOf [ "src/shapes.nyx", unparsed "greetings"; "src/main.nyx", main "greetings" ]
    Assert.Contains(diagnostics, fun (code, file, _) -> code = DiagnosticCodes.SyntaxError.Code && file = Some "src/shapes.nyx")
    let _, file, message = Assert.Single(diagnostics |> List.filter (fun (code, _, _) -> code = DiagnosticCodes.ImportNotFound.Code))
    Assert.Equal(Some "src/main.nyx", file)
    Assert.Equal("The package 'acme.web' has no module 'greetings', though it may be declared by 'src/shapes.nyx', which doesn't parse", message)

[<Fact>]
let ``A source file of a package without a module name is an error naming the file`` () =
    let code, file, message = Assert.Single(buildOf [ "src/main.nyx", plainMain; "src/util.nyx", """export def one = 1""" ])
    Assert.Equal(DiagnosticCodes.ScriptInPackage.Code, code)
    Assert.Equal(Some "src/util.nyx", file)
    Assert.Equal("'src/util.nyx' is in the package 'acme.web', so it must declare a module name: start it with `module util`", message)

[<Fact>]
let ``A source file of a package that only holds a module block declares no module name`` () =
    let diagnostics = buildOf [ "src/main.nyx", plainMain; "src/util.nyx", """
module helpers =
  export def one = 1
""" ]
    let code, file, message = Assert.Single(diagnostics |> List.filter (fun (code, _, _) -> code = DiagnosticCodes.ScriptInPackage.Code))
    Assert.Equal(DiagnosticCodes.ScriptInPackage.Code, code)
    Assert.Equal(Some "src/util.nyx", file)
    Assert.Equal("'src/util.nyx' is in the package 'acme.web', so it must declare a module name: start it with `module util`", message)

[<Fact>]
let ``A source file of a package without a module name is an error even when its imports fail`` () =
    let diagnostics = buildOf [ "src/main.nyx", plainMain; "src/util.nyx", """
import missing

export def one = 1
""" ]
    Assert.Contains(diagnostics, fun (code, _, _) -> code = DiagnosticCodes.ImportNotFound.Code)
    let _, file, message = Assert.Single(diagnostics |> List.filter (fun (code, _, _) -> code = DiagnosticCodes.ScriptInPackage.Code))
    Assert.Equal(Some "src/util.nyx", file)
    Assert.Equal("'src/util.nyx' is in the package 'acme.web', so it must declare a module name: start it with `module util`", message)

[<Fact>]
let ``A source file of a package with top-level statements is an error naming the file`` () =
    let diagnostics = buildOf [ "src/main.nyx", plainMain; "src/extra.nyx", """
module extra

println("x")
""" ]
    let code, file, message = Assert.Single(diagnostics |> List.filter (fun (code, _, _) -> code = DiagnosticCodes.ScriptInPackage.Code))
    Assert.Equal(Some "src/extra.nyx", file)
    Assert.Equal("'src/extra.nyx' is in the package 'acme.web', so it cannot have top-level statements: put them in the package's `@entry` def", message)

[<Fact>]
let ``Two files that declare the same module are an error in each`` () =
    let diagnostics = buildOf [ "src/a.nyx", greetings "greetings"; "src/b.nyx", greetings "greetings"; "src/main.nyx", main "greetings" ]
    let duplicates = diagnostics |> List.filter (fun (code, _, _) -> code = DiagnosticCodes.DuplicateModule.Code)
    Assert.Equal<string option list>([ Some "src/a.nyx"; Some "src/b.nyx" ], duplicates |> List.map (fun (_, file, _) -> file) |> List.sort)
    let _, _, inA = duplicates |> List.find (fun (_, file, _) -> file = Some "src/a.nyx")
    Assert.Equal(
        "'src/a.nyx' declares the module 'greetings', which 'src/b.nyx' declares too: to split a module across files, start each with @partial module greetings, which 'src/a.nyx', 'src/b.nyx' do not",
        inA)

[<Fact>]
let ``A source file compiled on its own finds the package's modules`` () =
    use package =
        new TempPackage(
            [ "acme.web.nyxp", manifest
              "src/lib/greetings.nyx", (greetings "greetings").ReplaceLineEndings "\n"
              "src/main.nyx", (main "acme.web/greetings").ReplaceLineEndings "\n" ])
    let mainPath = package.Path "src/main.nyx"
    Assert.Empty((Script.compileSourceIn (SeededPackages.user ()) mainPath (File.ReadAllText mainPath)).Diagnostics)

[<Fact>]
let ``A file under a manifest but not among its sources is compiled as a script`` () =
    use package =
        new TempPackage(
            [ "acme.web.nyxp", manifest
              "src/main.nyx", plainMain.ReplaceLineEndings "\n"
              "scripts/util.nyx", """export def one = 1"""
              "scripts/run.nyx",
              """
import "./util" as util

def two = util.one + 1
""".ReplaceLineEndings "\n" ])
    let runPath = package.Path "scripts/run.nyx"
    Assert.Empty((Script.compileSourceIn (SeededPackages.user ()) runPath (File.ReadAllText runPath)).Diagnostics)
