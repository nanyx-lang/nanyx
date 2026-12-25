module Nanyx.Compiler.Tests.Features.SymbolsThatStay

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A definition's symbol is its name's (see Step 2.5, in The compiler's architecture): a module checked again declares
// the symbols it did, so what an importer holds of it still stands.

let private moduleSource =
    normalized """module mod

export type Price = (amount: int)

export def double = { n -> n * 2 }
"""

let private mainSource =
    normalized """module main

import mod

def twice = { n ->
  def once = double(n)
  double(once)
}
"""

/// The symbol the name at the `occurrence`th `text` of `source` refers to.
let private referredTo (source: string) (result: CompileResult) (text: string) (occurrence: int) : Symbol =
    Assert.True(result.Diagnostics.IsEmpty, sprintf "%A" result.Diagnostics)
    let typed = result.Typed.Value
    let offset = offsetOf source text occurrence 0
    let id = Hover.expressionsAt offset result.Syntax.Value |> List.pick (fun expr -> typed.References |> Map.tryFind expr.Id)
    typed.Symbols[id]

/// The one symbol of `result` of `kind` that is named `name`.
let private declared (result: CompileResult) (kind: SymbolKind) (name: string) : Symbol =
    Assert.Single(result.Typed.Value.Symbols.Values |> Seq.filter (fun symbol -> symbol.Kind = kind && symbol.Name = name))

[<Fact>]
let ``A module checked twice declares the same symbols for its definitions`` () =
    let first, second = Compiler.compile moduleSource, Compiler.compile moduleSource
    Assert.Equal((declared first TopLevelValue "double").Id, (declared second TopLevelValue "double").Id)
    Assert.Equal((declared first TypeDefinition "Price").Id, (declared second TypeDefinition "Price").Id)

[<Fact>]
let ``A value and a type of one name are two symbols`` () =
    let result = Compiler.compile (normalized "type Price = (amount: int)\n\ndef price = 1\n\ndef Price = 2\n")
    Assert.NotEqual((declared result TopLevelValue "Price").Id, (declared result TypeDefinition "Price").Id)

[<Fact>]
let ``An importer checked twice refers to the same symbol of what it imports`` () =
    let first, second = compileImporting moduleSource mainSource, compileImporting moduleSource mainSource
    Assert.Equal((referredTo mainSource first "double" 0).Id, (referredTo mainSource second "double" 0).Id)
    Assert.Equal(TopLevelValue, (referredTo mainSource first "double" 0).Kind)

[<Fact>]
let ``Two files of one name that declare no module keep their definitions apart`` () =
    withTempDir (fun dir ->
        for folder, value in [ "a", 1; "b", 2 ] do
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(dir, folder)) |> ignore
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, folder, "util.nyx"), $"export def value = {value}\n")
        let source = normalized "import \"./a/util.nyx\" as a\nimport \"./b/util.nyx\" as b\n\ndef both = a.value + b.value\n"
        let mainPath = System.IO.Path.Combine(dir, "main.nyx")
        System.IO.File.WriteAllText(mainPath, source)
        let result = Compiler.compileFile mainPath
        let first, second = referredTo source result "value" 0, referredTo source result "value" 1
        Assert.NotEqual(first.Id, second.Id)
        Assert.NotEqual<string>(first.Declaration.File, second.Declaration.File))

[<Fact>]
let ``A local's symbol is the check's own`` () =
    let first, second = compileImporting moduleSource mainSource, compileImporting moduleSource mainSource
    let local (result: CompileResult) = referredTo mainSource result "once" 1
    Assert.Equal(LocalValue, (local first).Kind)
    Assert.NotEqual((local first).Id, (local second).Id)
