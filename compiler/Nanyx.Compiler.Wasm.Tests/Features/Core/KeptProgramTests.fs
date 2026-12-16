/// The program a compile server keeps with the typed module it was built from (see `CodeGen.keptPrograms`): a build that
/// changed nothing is given the very typed module it had before, and so the program, without building it again.
[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.KeptPrograms

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

let private typedModule (source: string) =
    let result = NyxCompiler.Compiler.compile source
    Assert.True(result.TypeChecked, $"Unexpected errors: %A{result.Diagnostics}")
    result.Typed.Value

let private okOf (result: Result<string, NyxCompiler.Diagnostic>) =
    match result with
    | Ok program -> program
    | Error diagnostic -> failwith diagnostic.Message

[<Fact>]
let ``Kept programs - the same typed module with the same options gives the program it was built into, and other options build it again`` () =
    let typed = typedModule "def main = { ->\n  println(\"kept\")\n}\n"
    let afresh = okOf (CodeGen.tryTranspileTypedModuleWith WasmOptions.Default typed)
    CodeGen.keepPrograms <- true
    try
        let built = okOf (CodeGen.tryTranspileTypedModuleWith WasmOptions.Default typed)
        let kept = okOf (CodeGen.tryTranspileTypedModuleWith WasmOptions.Default typed)
        Assert.Equal(afresh, built)
        Assert.Same(built, kept)
        let release = okOf (CodeGen.tryTranspileTypedModuleWith { WasmOptions.Default with Release = true } typed)
        Assert.NotSame(built, release)
        Assert.Equal(okOf (CodeGen.tryTranspileTypedModuleWith { WasmOptions.Default with Release = true } (typedModule "def main = { ->\n  println(\"kept\")\n}\n")), release)
    finally
        CodeGen.keepPrograms <- false
