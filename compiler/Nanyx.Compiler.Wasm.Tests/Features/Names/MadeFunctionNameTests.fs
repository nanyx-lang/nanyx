/// The names of the functions the backend makes for a definition (see `Nanyx.MadeFunctions`), and what a stack shows
/// for each (see `Nanyx.Runtime.FunctionNames`).
module TranspilerWasmTests.Features.Names.MadeFunctionNames

open Xunit
open Nanyx
open Nanyx.Runtime

[<Fact>]
let ``A made function is named by its definition's name and what it was made as`` () =
    Assert.Equal("total$lambda0", MadeFunctions.lambda "total" 0)
    Assert.Equal("count$rec1_go", MadeFunctions.recursive "count" 1 "go")
    Assert.Equal("double$fn", MadeFunctions.wrapper "double")
    Assert.Equal("total$lambda0$owned", MadeFunctions.owned "total$lambda0")
    Assert.Equal("half$parts", MadeFunctions.parts "half")
    Assert.Equal("copy$into", MadeFunctions.filling "copy")
    Assert.Equal("id#int", MadeFunctions.at [ "int" ] "id")
    Assert.Equal("compose#int#list_string$known", "compose" |> MadeFunctions.at [ "int"; "list_string" ] |> MadeFunctions.known)

[<Theory>]
[<InlineData("total", "total")>]
[<InlineData("total$lambda0", "total")>]
[<InlineData("count$rec1_go#int", "count")>]
[<InlineData("id#int#string$known", "id")>]
[<InlineData("app/core.money:total$lambda2$owned", "app/core.money:total")>]
// An operator has neither a `#` nor a `$`, so it is no made part.
[<InlineData("Int_<=", "Int_<=")>]
let ``A made function's definition is read back from its name, whatever the definition is called`` (name: string, definition: string) =
    Assert.Equal(definition, MadeFunctions.definitionOf name)
    Assert.Equal(name <> definition, MadeFunctions.isMade name)

[<Fact>]
let ``A second version is told from its name, and names the function it is of`` () =
    Assert.Equal(Some "half", MadeFunctions.ofParts "half$parts")
    Assert.Equal(Some "half#int", MadeFunctions.ofParts "half#int$parts")
    Assert.Equal(None, MadeFunctions.ofParts "half")
    Assert.Equal(None, MadeFunctions.ofParts "half$parts$owned")

[<Theory>]
[<InlineData("count", "count")>]
[<InlineData("list_fold#unit#int", "list_fold")>]
[<InlineData("println#string$known", "println")>]
[<InlineData("double$fn", "double")>]
[<InlineData("half$parts", "half")>]
[<InlineData("copy#int$into", "copy")>]
// A local function that calls itself is shown by the name it was written with.
[<InlineData("count$rec0_go", "go")>]
[<InlineData("count$rec0_go_on#int", "go_on")>]
[<InlineData("main$lambda0", "<lambda>")>]
[<InlineData("main$lambda0#int$owned", "<lambda>")>]
[<InlineData("__script", "<top level>")>]
[<InlineData("__script$fn", "<top level>")>]
[<InlineData("__script$lambda1", "<lambda>")>]
// A def known by its one name is shown as its module names it.
[<InlineData("tested/checks:perimeter", "perimeter")>]
[<InlineData("tested/core_checks:perimeter#int$known", "perimeter")>]
[<InlineData("tested/checks:perimeters$rec0_go", "go")>]
let ``A stack shows a function by its definition, a local function by its own name, and a lambda as one`` (name: string, shown: string) =
    Assert.Equal(Some shown, FunctionNames.shown name)

[<Theory>]
[<InlineData("__nanyx_alloc")>]
[<InlineData("__nanyx_drop_env__string")>]
[<InlineData("__toString_1")>]
// A def the compiler adds to a module to run its tests, known by its one name.
[<InlineData("tested/checks:__tests")>]
[<InlineData("tested/checks:__cases1#int")>]
[<InlineData("")>]
let ``A stack leaves out a function the compiler made that is no definition's`` (name: string) =
    Assert.Equal(None, FunctionNames.shown name)

[<Fact>]
let ``A lambda and a helper have no name in the source, and a local function has its own`` () =
    Assert.Equal(None, FunctionNames.source "main$lambda0")
    Assert.Equal(None, FunctionNames.source "__nanyx_alloc")
    Assert.Equal(Some "go", FunctionNames.source "count$rec0_go")
    Assert.Equal(Some "count", FunctionNames.source "count#int")