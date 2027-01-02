module Nanyx.Compiler.Tests.Features.Packages.SourceNodes

open System.IO
open Xunit
open Parser.Program
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// What the check of a program's source module found of its nodes is read from the check, for the backend, which
// compiles a program a definition at a time (see N5 by definition, in The compiler's architecture): a node's type is
// the one the program's own tables hold for it, and the same object, since both are resolved once for the check.

let private manifest = $"""(package = (name = "demo", version = "0.1.0"), {consoleHostEntry})"""

let private mainSource =
    withFinalNewline """module main

import util

@entry
def main = {
  println("{total([1, 2, 3])}")
}"""

let private utilSource =
    withFinalNewline """module util

export def total: list(int) -> int = { items -> items \list.fold(0, { sum, item -> sum + item }) }"""

/// The program of a package whose main.nyx imports util.nyx, as its root holds it.
let private program (package: TempPackage) : TypedModule =
    let main = package.Path "src/main.nyx"
    let result = Package.compileSourceReading (SeededPackages.user ()) (Recording()) File.ReadAllText Linters.none main (File.ReadAllText main)
    Assert.True(result.TypeChecked, sprintf "%A" result.Diagnostics)
    result.Typed.Value

let private package () =
    new TempPackage([ "demo.nyxp", manifest; "src/main.nyx", mainSource; "src/util.nyx", utilSource ])

[<Fact>]
let ``A source module's nodes have the types the program's tables hold for them, the same objects`` () =
    use package = package ()
    let typed = program package
    let compared =
        typed.Sources
        |> List.sumBy (fun source ->
            let nodes = (ProgramSources.nodesOf typed source).Value
            typed.Module
            |> List.sumBy (fun item ->
                match item.Kind with
                | Def (ValueDef(_, name, _, value)) when source.Definitions.Contains name ->
                    SyntaxTree.expressionsWithin value
                    |> List.sumBy (fun expr ->
                        match nodes.ExprType expr.Id, typed.InlinedExprTypes.Value |> Map.tryFind expr.Id with
                        | Some ofCheck, Some ofProgram ->
                            Assert.Same(ofProgram, ofCheck)
                            1
                        | None, None -> 0
                        | ofCheck, ofProgram -> failwith $"'{name}' has a node with {ofCheck} in its check and {ofProgram} in the program")
                | _ -> 0))
    // `total`'s nodes among them, and those of the library's definitions it reaches.
    Assert.True(compared > 10, $"{compared} nodes were compared")

[<Fact>]
let ``A call's callee has the type the program's table holds for it`` () =
    use package = package ()
    let typed = program package
    let util = typed.Sources |> List.find (fun source -> Path.GetFileName source.Key = "util.nyx")
    let nodes = (ProgramSources.nodesOf typed util).Value
    let total =
        typed.Module
        |> List.pick (fun item -> match item.Kind with Def (ValueDef(_, "demo/util:total", _, value)) -> Some value | _ -> None)
    let calls =
        SyntaxTree.expressionsWithin total
        |> List.choose (fun expr -> nodes.CalleeType expr.Id |> Option.map (fun callee -> expr.Id, callee))
    // The pipe into `list.fold`, and the `+` of its lambda.
    Assert.NotEmpty calls
    for node, callee in calls do
        Assert.Same(typed.InlinedCalleeTypes.Value.[node], callee)

[<Fact>]
let ``A source this process made no check for has no nodes`` () =
    use package = package ()
    let typed = program package
    // The same source as data, as one read back from a file is: another object, which no check was made for.
    let readBack = { typed.Sources.Head with Key = typed.Sources.Head.Key }
    Assert.True((ProgramSources.nodesOf typed typed.Sources.Head).IsSome)
    Assert.True((ProgramSources.nodesOf typed readBack).IsNone)

[<Fact>]
let ``A call's instances are those the program's table holds for it`` () =
    use package = package ()
    let typed = program package
    // `println("{total(…)}")` in main is the root's own. The library's definitions the program reaches find instances:
    // each is asked of the module it is in.
    let compared =
        typed.Sources
        |> List.sumBy (fun source ->
            let nodes = (ProgramSources.nodesOf typed source).Value
            typed.Module
            |> List.sumBy (fun item ->
                match item.Kind with
                | Def (ValueDef(_, name, _, value)) when source.Definitions.Contains name ->
                    SyntaxTree.expressionsWithin value
                    |> List.sumBy (fun expr ->
                        match nodes.Instances expr.Id, typed.ContextInstances |> Map.tryFind expr.Id with
                        | Some ofCheck, Some ofProgram ->
                            Assert.Equal<ContextInstance option list>(ofProgram, ofCheck)
                            1
                        | None, None -> 0
                        | ofCheck, ofProgram -> failwith $"'{name}' has a call with {ofCheck} in its check and {ofProgram} in the program")
                | _ -> 0))
    Assert.True(compared > 0, "No call of a source module's found an instance")