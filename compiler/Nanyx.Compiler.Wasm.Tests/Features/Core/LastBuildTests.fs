[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.LastBuild

open Xunit
open NyxCompiler
open Transpiler.Wasm
open Transpiler.Wasm.Backend

let private source = "def main = { -> println(\"Hello\") }\n"

let private typedOf (source: string) = (Compiler.compile source).Typed.Value

let private textOf (options: WasmOptions) (typed: TypedModule) : string =
    match CodeGen.tryTranspileTypedModuleWith options typed with
    | Ok text -> text
    | Error diagnostic -> failwith diagnostic.Message

[<Fact>]
let ``Last build - a module compiled again with the same options is not compiled again, nor its text assembled`` () =
    let typed = typedOf source
    let places = { WasmOptions.Default with Places = true }
    let afresh = textOf places typed
    Assert.NotSame(afresh, textOf places typed)
    LastBuild.Enabled <- true
    try
        let first = textOf places typed
        let hits = LastBuild.Hits
        let again = textOf places typed
        Assert.Equal(hits + 1, LastBuild.Hits)
        Assert.Same(first, again)
        Assert.Equal(afresh, again)
        Assert.Same(WasmBinary.assemble first, WasmBinary.assemble again)
        // Other options give another program, and so does another check of the same source: neither is the kept one.
        let plain = textOf WasmOptions.Default typed
        Assert.Equal(hits + 1, LastBuild.Hits)
        Assert.NotEqual<string>(first, plain)
        textOf places (typedOf source) |> ignore
        Assert.Equal(hits + 1, LastBuild.Hits)
        // Each stays kept beside the other.
        Assert.Same(first, textOf places typed)
        Assert.Same(plain, textOf WasmOptions.Default typed)
    finally
        LastBuild.Enabled <- false
