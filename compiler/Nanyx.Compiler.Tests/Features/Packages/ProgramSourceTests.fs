module Nanyx.Compiler.Tests.Features.Packages.ProgramSources

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A program's root tells the backend the modules it was gathered from, each with its check by a number that stays
// while the check is kept (see Step 4.3, in The compiler's architecture): what the backend keeps of a module, it
// keeps while the module and those it imports have the checks they had.

let private manifest = $"""(package = (name = "demo", version = "0.1.0"), {consoleHostEntry})"""

let private mainSource =
    withFinalNewline """module main

import util

@entry
def main = {
  println("{one}")
}"""

let private utilSource =
    withFinalNewline """module util

import deep

export def one = zero + 1"""

let private deepSource (value: string) = withFinalNewline $"""module deep

export def zero = {value}"""

/// A package whose main.nyx imports util.nyx, which imports deep.nyx.
let private package () =
    new TempPackage(
        [ "demo.nyxp", manifest
          "src/main.nyx", mainSource
          "src/util.nyx", utilSource
          "src/deep.nyx", deepSource "0" ])

/// The package's own modules that the program of main.nyx was gathered from, by file name, as the root tells the
/// backend of them.
let private sourcesOf (package: TempPackage) : Map<string, ProgramSource> =
    let main = package.Path "src/main.nyx"
    let result = Package.compileSourceReading (SeededPackages.user ()) (Recording()) File.ReadAllText Linters.none main (File.ReadAllText main)
    Assert.True(result.TypeChecked, sprintf "%A" result.Diagnostics)
    result.Typed.Value.Sources
    |> List.filter (fun source -> source.Key.StartsWith(Path.GetFullPath package.Root))
    |> List.map (fun source -> Path.GetFileName source.Key, source)
    |> Map.ofList

[<Fact>]
let ``A program's root names the modules it was gathered from, each with what it imports and defines`` () =
    use package = package ()
    let sources = sourcesOf package
    Assert.Equal<string list>([ "deep.nyx"; "util.nyx" ], sources |> Map.keys |> List.ofSeq)
    Assert.Contains(sources.["deep.nyx"].Key, sources.["util.nyx"].Imports)
    Assert.Contains("demo/util:one", sources.["util.nyx"].Definitions)
    Assert.Contains("demo/deep:zero", sources.["deep.nyx"].Definitions)

[<Fact>]
let ``A module's check keeps its number while it is kept`` () =
    use package = package ()
    let before = sourcesOf package
    let after = sourcesOf package
    Assert.Equal(before.["deep.nyx"].Check, after.["deep.nyx"].Check)
    Assert.Equal(before.["util.nyx"].Check, after.["util.nyx"].Check)

[<Fact>]
let ``An edit to a body gives its module's check a new number, and not that of a module that imports it`` () =
    use package = package ()
    let before = sourcesOf package
    File.WriteAllText(package.Path "src/deep.nyx", deepSource "10")
    let after = sourcesOf package
    Assert.NotEqual(before.["deep.nyx"].Check, after.["deep.nyx"].Check)
    Assert.Equal(before.["util.nyx"].Check, after.["util.nyx"].Check)

[<Fact>]
let ``An edit to what a module shows gives the modules that import it new numbers too`` () =
    use package = package ()
    let before = sourcesOf package
    File.WriteAllText(package.Path "src/deep.nyx", deepSource "\"none\"")
    File.WriteAllText(package.Path "src/util.nyx", utilSource.Replace("zero + 1", "zero ++ \"1\""))
    let after = sourcesOf package
    Assert.NotEqual(before.["deep.nyx"].Check, after.["deep.nyx"].Check)
    Assert.NotEqual(before.["util.nyx"].Check, after.["util.nyx"].Check)
