[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.LowerCache

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

/// A program that sorts and prints a list of `items`, written as `element`s, through the library's generic functions.
let private program (element: string) (items: string) =
    $"""def describe = {{ values: list({element}) -> values \ list.map({{ value -> "<{{value}}>" }}) \ string.join(", ") }}

def main = {{ -> println(describe([{items}])) }}
"""

/// `edited` compiled with lowering cached after `original` was, and afresh, and how many functions came from the cache.
let private cachedAndAfresh (original: string) (edited: string) =
    let options = { WasmOptions.Default with Places = true }
    let afresh = transpileWatWith options edited
    LowerCache.Enabled <- true
    try
        transpileWatWith options original |> ignore
        let hits = LowerCache.Hits
        let cached = transpileWatWith options edited
        cached, afresh, LowerCache.Hits - hits
    finally
        LowerCache.Enabled <- false

[<Fact>]
let ``Lower cache - a program compiled again after an edit, from the cache, is the program compiled afresh`` () =
    let cached, afresh, hits = cachedAndAfresh (program "int" "3, 1, 2") (program "int" "3, 1, 2, 5")
    // The library's functions didn't change, though the program's own were checked again.
    Assert.True(hits > 0, "No function came from the cache")
    Assert.Equal(afresh, cached)

[<Fact>]
let ``Lower cache - a program that asks the library for other specialisations is the program compiled afresh`` () =
    let cached, afresh, _ = cachedAndAfresh (program "int" "3, 1, 2") (program "string" "\"c\", \"a\"")
    Assert.Equal(afresh, cached)
