[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.EmitCache

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

/// A program whose functions call themselves, so none is inlined into `main`: `label`'s literal is `greeting`, and
/// `padding` comes before it all.
let private program (greeting: string) (padding: string) =
    $"""{padding}def count = {{ n: int -> if n == 0 then 0 else 1 + count(n - 1) }}

def label = {{ n: int -> if n == 0 then "{greeting}" else label(n - 1) }}

def main = {{ ->
  println(count(3))
  println(label(2))
}}
"""

[<Fact>]
let ``Emit cache - a program compiled again after an edit, from the cache, is the program compiled afresh`` () =
    let edited = program "Hello there" "-- a line that moves the rest down\n"
    let afresh = transpileWatWith { WasmOptions.Default with Places = true } edited
    EmitCache.Enabled <- true
    try
        transpileWatWith { WasmOptions.Default with Places = true } (program "Hello" "") |> ignore
        let hits = EmitCache.Hits
        let cached = transpileWatWith { WasmOptions.Default with Places = true } edited
        // The library's functions didn't change, though a literal before theirs grew and a line moved the program down.
        Assert.True(EmitCache.Hits > hits, "No function came from the cache")
        Assert.Equal(afresh, cached)
    finally
        EmitCache.Enabled <- false
