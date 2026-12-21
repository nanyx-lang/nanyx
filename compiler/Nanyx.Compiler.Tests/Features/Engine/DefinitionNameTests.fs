module Nanyx.Compiler.Tests.Features.Engine.DefinitionNames

open Xunit
open Nanyx
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// The one name of each definition of a file (see Names, in The compiler's architecture), found from the file alone.

/// The name of the definition the compiler knows as `definition` in the file `source` is the text of, from `origin`.
let private nameIn (origin: ModuleOrigin) (source: string) (definition: string) =
    let result = Compiler.compile (normalized source)
    let package = match origin with SourceFile path -> Package.nameFor path | _ -> None
    string (DefinitionNames.nameOf (DefinitionNames.ofFile package origin result.ModuleName result.Syntax.Value) definition)

[<Fact>]
let ``A definition of a script is named by the module it declares, or its file's name, or main`` () =
    Assert.Equal("script/shop:total", nameIn InMemory "module shop\n\ndef total = 1" "total")
    Assert.Equal("script/main:total", nameIn InMemory "def total = 1" "total")
    use directory = new TempPackage([ "util.nyx", "def total = 1" ])
    Assert.Equal("script/util:total", nameIn (SourceFile(directory.Path "util.nyx")) "def total = 1" "total")

[<Fact>]
let ``A definition of a package's file is named by the package and the module the file declares`` () =
    let source = "module main\n\ndef total = 1"
    use package = new TempPackage([ "app.nyxp", consoleCoreApp; "src/main.nyx", source ])
    Assert.Equal("app/main:total", nameIn (SourceFile(package.Path "src/main.nyx")) source "total")

[<Fact>]
let ``A definition of the standard library is named by the library and its module`` () =
    Assert.Equal("nanyx/deque:Deque.pushBack", nameIn (StandardLibraryModule "deque") "module deque\n\ndef total = 1" "Deque.pushBack")

[<Fact>]
let ``An operator is in backticks, as its module writes it`` () =
    Assert.Equal("Deque.`==`", DefinitionNames.written "Deque.==")
    Assert.Equal("`++`", DefinitionNames.written "++")
    Assert.Equal("Deque.pushBack", DefinitionNames.written "Deque.pushBack")
    Assert.Equal("script/shop:Money.`+`", nameIn InMemory "module shop\n\ndef total = 1" "Money.+")

[<Fact>]
let ``A block's definition is named by the block's module, and written without it`` () =
    let declared = "module Root\nmodule Inner =\n  def x = 1\n  def y = x\n\ndef z = 2"
    Assert.Equal("script/Root.Inner:x", nameIn InMemory declared "Root.Inner.x")
    Assert.Equal("script/Root:z", nameIn InMemory declared "z")
    // A script that declares no module has none for the parser to put before its block's.
    let undeclared = "module Inner =\n  def x = 1\n\ndef z = 2"
    Assert.Equal("script/main.Inner:x", nameIn InMemory undeclared "Inner.x")
    Assert.Equal("script/main:z", nameIn InMemory undeclared "z")

[<Fact>]
let ``Each definition a file writes has a name that reads back as itself`` () =
    let source = "module shop\nmodule money =\n  export def zero = 0\n  export def double = { x -> x * 2 }\n\ndef total = money.zero"
    let result = Compiler.compile (normalized source)
    let file = DefinitionNames.ofFile None InMemory result.ModuleName result.Syntax.Value
    let names =
        result.Syntax.Value
        |> List.choose (fun item ->
            match item.Kind with
            | Parser.Program.Def (Parser.Program.ValueDef(_, name, _, _)) -> Some (DefinitionNames.nameOf file name)
            | _ -> None)
    Assert.Equal<string list>([ "script/shop.money:zero"; "script/shop.money:double"; "script/shop:total" ], names |> List.map string)
    for name in names do Assert.Equal(name, Name.ofText (string name))