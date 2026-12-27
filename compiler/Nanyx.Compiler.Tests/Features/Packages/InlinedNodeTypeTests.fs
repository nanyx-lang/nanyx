module Nanyx.Compiler.Tests.Features.Packages.InlinedNodeTypes

open System.IO
open Xunit
open Parser.Program
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// The types of the nodes of the definitions a program inlines are gathered for the definitions a build has that the
// build before didn't, or whose module was checked again (see `InlinedTypes.ofProgram`, and Step 4.3.2, in The
// compiler's architecture): what the backend reads of a node is its type as its module's check has it now.

let private manifest = $"""(package = (name = "demo", version = "0.1.0"), {consoleHostEntry})"""

let private mainSource =
    withFinalNewline """module main

import util

@entry
def main = {
  println("{held}")
}"""

let private utilSource =
    withFinalNewline """module util

import deep

export def held = [zero]"""

let private deepSource (value: string) = withFinalNewline $"""module deep

export def zero = {value}"""

/// A package whose main.nyx imports util.nyx, which imports deep.nyx.
let private package () =
    new TempPackage(
        [ "demo.nyxp", manifest
          "src/main.nyx", mainSource
          "src/util.nyx", utilSource
          "src/deep.nyx", deepSource "0" ])

/// The type the program of main.nyx has for the value of `name`, a definition it inlines, by the definition's node.
let private inlinedTypeOf (package: TempPackage) (name: string) : Ty =
    let main = package.Path "src/main.nyx"
    let result = Package.compileSourceReading (SeededPackages.user ()) (Recording()) File.ReadAllText Linters.none main (File.ReadAllText main)
    Assert.True(result.TypeChecked, sprintf "%A" result.Diagnostics)
    let typed = result.Typed.Value
    let value = typed.Module |> List.pick (function Kind (Def (ValueDef(_, found, _, value))) when found = name -> Some value | _ -> None)
    typed.InlinedExprTypes.Value.[value.Id]

[<Fact>]
let ``A build after another has the types it had for the nodes of a module it didn't check again`` () =
    use package = package ()
    let before = inlinedTypeOf package "demo/util:held"
    Assert.Equal(before, inlinedTypeOf package "demo/util:held")

[<Fact>]
let ``An edit to a body gives its definition's nodes their types, and a module that imports it keeps its own`` () =
    use package = package ()
    let held = inlinedTypeOf package "demo/util:held"
    let zero = inlinedTypeOf package "demo/deep:zero"
    File.WriteAllText(package.Path "src/deep.nyx", deepSource "10")
    Assert.Equal(zero, inlinedTypeOf package "demo/deep:zero")
    Assert.Equal(held, inlinedTypeOf package "demo/util:held")

[<Fact>]
let ``A module checked again for what an import shows has the types its new check gave its nodes`` () =
    use package = package ()
    let before = inlinedTypeOf package "demo/util:held"
    // util.nyx reads as it did, and its `held` is a list of strings now.
    File.WriteAllText(package.Path "src/deep.nyx", deepSource "\"none\"")
    let after = inlinedTypeOf package "demo/util:held"
    Assert.NotEqual(before, after)
    Assert.Equal(after, inlinedTypeOf package "demo/util:held")
