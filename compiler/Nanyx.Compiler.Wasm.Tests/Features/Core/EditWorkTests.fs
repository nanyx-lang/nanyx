[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.EditWork

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

// What an edit costs the passes that keep what they make by function (`FunctionMemo`): a process that keeps its builds
// makes something of a function only where it is not the object it was, so a build after an edit to one function's
// body goes over that function and what follows from it, and no pass walks the rest. The numbers here are a budget,
// as the engine's are (see Guards, in The compiler's architecture): a change that makes an edit cost more, or less,
// changes them in the same pull request, and says why.

/// A program of twelve functions of its own, `f0` to `f11`, which `total` calls in turn, over the library's. Each
/// calls itself, so none is inlined into `total`; `f5` adds `added` as it goes.
let private program (added: int) =
    let functions =
        [ for index in 0..11 ->
            let adds = if index = 5 then added else index
            $"def f{index} = {{ n: int -> if n > {index + 20} then f{index}(n - {index + 1}) + {adds} else n - {index} }}" ]
    let calls = [ for index in 0..11 -> $"f{index}(seed)" ] |> String.concat " + "
    let written = String.concat "\n\n" functions
    $"{written}\n\ndef total = {{ seed: int -> {calls} }}\n\ndef main = {{ -> println(\"{{total(40)}}\") }}\n"

/// How many times the passes made something of a function building `first`, and then building `second` after it, in a
/// process that keeps its builds.
let private madeBuilding (first: string) (second: string) : int * int =
    let options = { WasmOptions.Default with Places = true }
    LowerCache.Enabled <- true
    InlineCache.Enabled <- true
    EmitCache.Enabled <- true
    try
        let before = FunctionMemo.Work.Made
        transpileWatWith options first |> ignore
        let afterFirst = FunctionMemo.Work.Made
        transpileWatWith options second |> ignore
        afterFirst - before, FunctionMemo.Work.Made - afterFirst
    finally
        LowerCache.Enabled <- false
        InlineCache.Enabled <- false
        EmitCache.Enabled <- false

/// What the passes make of one function that is new to them: one thing for each pass that keeps by function.
let private madeOfOne = 31

[<Fact>]
let ``Edit work - a build after an edit to one body makes something of that function and its caller, and of no other`` () =
    // The library's functions first, which another test may or may not have built in this process.
    madeBuilding (program 1) (program 2) |> ignore
    let _, afterEdit = madeBuilding (program 10) (program 20)
    // `f5`, and `total`, which calls it: lowering a call reads the callee's definition, body and all, so a caller is
    // lowered again and is a new function to every pass. The other eleven, and `main`, are the objects they were.
    Assert.Equal(2 * madeOfOne, afterEdit)

[<Fact>]
let ``Edit work - a build after an edit that changes no function makes nothing of any`` () =
    madeBuilding (program 1) (program 2) |> ignore
    let _, afterComment = madeBuilding (program 30) (program 30 + "-- a comment at the end\n")
    Assert.Equal(0, afterComment)
