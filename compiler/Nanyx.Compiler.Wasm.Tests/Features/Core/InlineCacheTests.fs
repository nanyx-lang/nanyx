[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.InlineCache

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

/// A program in which `report` inlines `banner`, which the module calls only there and is too big to inline otherwise,
/// and then `label`, whose literal is `greeting`; `padding` comes before it all.
let private program (greeting: string) (padding: string) =
    $"""{padding}def banner = {{ n: int ->
  def a = "== {{n}} =="
  def b = "{{n}} items, {{n + 1}} slots, {{n + 2}} shelves"
  def c = "{{n * 2}} halves, {{n * 4}} quarters, {{n * 8}} eighths"
  def d = "{{n - 1}} left, {{n + 2}} right, {{n - 3}} behind"
  def e = "{{n * n}} squared, {{n * n * n}} cubed, {{n + n}} doubled"
  def f = "{{n + 5}} more, {{n + 6}} again, {{n + 7}} still"
  "{{a}} {{b}} {{c}} {{d}} {{e}} {{f}} {{a}}"
}}

def label = {{ n: int -> "{greeting} {{n}}" }}

def report = {{ n: int -> banner(n) ++ label(n) }}

def main = {{ -> println(report(3)) }}
"""

/// `edited` compiled with inlining cached after `original` was, and afresh, and how many functions came from the cache.
let private cachedAndAfresh (original: string) (edited: string) =
    let options = { WasmOptions.Default with Places = true }
    let afresh = transpileWatWith options edited
    InlineCache.Enabled <- true
    try
        transpileWatWith options original |> ignore
        let hits = InlineCache.Hits
        let cached = transpileWatWith options edited
        cached, afresh, InlineCache.Hits - hits
    finally
        InlineCache.Enabled <- false

[<Fact>]
let ``Inline cache - a program compiled again after an edit, from the cache, is the program compiled afresh`` () =
    let cached, afresh, hits = cachedAndAfresh (program "Hello" "") (program "Hello" "-- a line that moves the rest down\n")
    // The library's functions didn't change, though the program moved down a line.
    Assert.True(hits > 0, "No function came from the cache")
    Assert.Equal(afresh, cached)

[<Fact>]
let ``Inline cache - a function whose callee changed after it inlined one called once inlines it again`` () =
    // `report` reads `banner`, inlines it, and marks it placed, before it reads `label`, which changed: it is inlined into
    // afresh, and finds `banner` not placed yet, as a compile afresh does.
    let cached, afresh, _ = cachedAndAfresh (program "Hello" "") (program "Goodbye" "")
    Assert.Equal(afresh, cached)
    Assert.DoesNotContain("call $banner", cached)
