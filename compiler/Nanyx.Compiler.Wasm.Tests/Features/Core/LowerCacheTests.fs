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

/// `edited` compiled with lowering cached after `original` was, and afresh, and how many functions came from the cache
/// and how many it had and couldn't give back.
let private cachedAndAfreshCounting (original: string) (edited: string) =
    let options = { WasmOptions.Default with Places = true }
    let afresh = transpileWatWith options edited
    LowerCache.Enabled <- true
    try
        transpileWatWith options original |> ignore
        let hits, misses = LowerCache.Hits, LowerCache.Misses
        let cached = transpileWatWith options edited
        cached, afresh, LowerCache.Hits - hits, LowerCache.Misses - misses
    finally
        LowerCache.Enabled <- false

/// `edited` compiled with lowering cached after `original` was, and afresh, and how many functions came from the cache.
let private cachedAndAfresh (original: string) (edited: string) =
    let cached, afresh, hits, _ = cachedAndAfreshCounting original edited
    cached, afresh, hits

/// A program of a few functions of its own, each at a line of its own, which `main` calls in turn.
let private ownFunctions (step: string) =
    $"""def double = {{ n: int -> n * 2 }}

def step = {{ n: int -> {step} }}

def label = {{ n: int -> "<{{n}}>" }}

def main = {{ -> println(label(step(double(3)))) }}
"""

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

[<Fact>]
let ``Lower cache - a program checked again with no edit to its code has each of its functions from the cache`` () =
    // Its nodes have new ids, which the cache pairs with those it read by, walking the definitions side by side.
    let original = ownFunctions "n + 1"
    let cached, afresh, hits, misses = cachedAndAfreshCounting original (original + "\n-- a comment at the end\n")
    Assert.True(hits > 0, "No function came from the cache")
    Assert.Equal(0, misses)
    Assert.Equal(afresh, cached)

[<Fact>]
let ``Lower cache - a program that declares a unit, checked again with no edit to its code, keeps its functions in the cache`` () =
    // The units are what every lowering reads of the module as a whole: a check that numbers its unit's symbol anew must
    // not empty the cache.
    let original =
        """dimension Distance(float)

@baseUnit unit px: Distance

def double = { n: int -> n * 2 }

def main = { -> println("<{double(3)}> {2.5px}") }
"""
    let cached, afresh, hits, misses = cachedAndAfreshCounting original (original + "\n-- a comment at the end\n")
    Assert.True(hits > 0, "No function came from the cache")
    Assert.Equal(0, misses)
    Assert.Equal(afresh, cached)

[<Fact>]
let ``Lower cache - an edit to a function lowers it again, with what it calls, and leaves those above it in the cache`` () =
    let cached, afresh, hits, misses = cachedAndAfreshCounting (ownFunctions "n + 1") (ownFunctions "n + 100")
    Assert.True(hits > 0, "No function came from the cache")
    Assert.True(misses > 0, "The edited function came from the cache")
    Assert.Equal(afresh, cached)

[<Fact>]
let ``Lower cache - a function an edit above it moved is lowered again, at its new place`` () =
    let original = ownFunctions "n + 1"
    let cached, afresh, _, misses = cachedAndAfreshCounting original ("-- a line above them all\n" + original)
    Assert.True(misses > 0, "A function that moved came from the cache, at its old place")
    Assert.Equal(afresh, cached)

[<Fact>]
let ``Lower cache - an edit that changes the type a function reads lowers it again`` () =
    let typed (value: string) =
        $"""def answer = {value}

def show = {{ -> println("<{{answer}}>") }}

def main = {{ -> show() }}
"""
    let cached, afresh, _, misses = cachedAndAfreshCounting (typed "42") (typed "\"forty-two\"")
    Assert.True(misses > 0, "A function that read the old type came from the cache")
    Assert.Equal(afresh, cached)
