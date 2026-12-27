[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.KeptLifting

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

// Lambda lifting keeps each definition as it lifted it, with the definition, and a build that lifts the same
// definition, the same object, takes it as it was where what lifting it reads of the program is the same (see
// `LambdaLifting.lift`, and Step 4.3.2, in The compiler's architecture). A module no build checks again gives the same
// definitions at each build, so only the definitions of the modules an edit reached are lifted again.

/// A program whose `describe` passes the library's `list.map` a lambda, with `suffix` after it.
let private program (suffix: string) =
    $"""def describe = {{ values: list(int) -> values \ list.map({{ value -> "<{{value}}>" }}) \ string.join(", ") }}

def main = {{ -> println(describe([3, 1, 2])) }}
{suffix}"""

/// `compile ()`, with how many definitions its lifting took as they were, and how many it lifted.
let private counting (compile: unit -> 'T) =
    let kept, afresh = LambdaLifting.LiftCounts.Kept, LambdaLifting.LiftCounts.Afresh
    let result = compile ()
    result, LambdaLifting.LiftCounts.Kept - kept, LambdaLifting.LiftCounts.Afresh - afresh

[<Fact>]
let ``Kept lifting - a program checked again has its own definitions lifted again, and the library's as they were`` () =
    transpileWat (program "") |> ignore
    let _, kept, afresh = counting (fun () -> transpileWat (program "-- a comment at the end\n"))
    Assert.True(kept > 0, "No definition of the library's was taken as it was lifted")
    // `describe` and `main`.
    Assert.Equal(2, afresh)

[<Fact>]
let ``Kept lifting - a program compiled after another is the program compiled first`` () =
    // The second program's lifting reads other answers of the program than the first's did: the library's definitions
    // that read them are lifted again, and the rest are taken as they were.
    let other = "def main = { -> println(\"{[1, 2] \\ list.map({ n -> n + 1 })}\") }\n"
    let first = transpileWat (program "")
    transpileWat other |> ignore
    Assert.Equal(first, transpileWat (program ""))

[<Fact>]
let ``Kept lifting - the lambdas of definitions taken as they were are not walked to see that they are the same`` () =
    // Each build makes the value that holds a lifted lambda anew, around the lambda lifting kept: only the program's own
    // code, which is checked again, is compared and walked side by side by the cache of the lowering.
    let options = { WasmOptions.Default with Places = true }
    LowerCache.Enabled <- true
    try
        transpileWatWith options (program "") |> ignore
        let walked = LowerReads.Walked
        transpileWatWith options (program "-- a comment at the end\n") |> ignore
        // `describe`, its lambda, and `main`.
        Assert.Equal(3, LowerReads.Walked - walked)
    finally
        LowerCache.Enabled <- false