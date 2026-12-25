/// A function type that requires `Async` can wait, which its IR type says (`IrFunction`'s `waits`), so a function
/// generic in contexts is specialised apart for contexts that can wait and for those that can't (#1890, see
/// docs/src/content/deep-dives/async.md).
module TranspilerWasmTests.Features.Async.WaitingSpecialisation

open System.Text.RegularExpressions
open Xunit
open TranspilerWasmTestHelpers

/// The names of the functions `wat` defines that start with `prefix`, without their resume entries (see
/// `TaskLowering`).
let private functionsNamed (prefix: string) (wat: string) =
    Regex.Matches(wat, $@"\(func \$({Regex.Escape prefix}\S*)")
    |> Seq.map _.Groups[1].Value
    |> Seq.filter (fun name -> not (name.EndsWith "__resume"))
    |> List.ofSeq

[<Fact>]
let ``A function generic in contexts is specialised apart for a function that waits and one that doesn't`` () =
    let wat =
        transpileWatNotInlined
            """import nanyx/async as (Async)

def twice = { f -> [f(), f()] }

def both: [Async] ([Async] () -> int), (() -> int) -> list(int) = { waiting, pure -> twice(waiting) ++ twice(pure) }
"""
    let specialisations = functionsNamed (ownDefinition "twice") wat
    Assert.Equal(2, specialisations.Length)
    Assert.Equal(1, specialisations |> List.filter (fun name -> name.EndsWith "_waits") |> List.length)

[<Fact>]
let ``A function generic in contexts used only with functions that don't wait is specialised as before`` () =
    let wat =
        transpileWatNotInlined
            """def twice = { f -> [f(), f()] }

def both: (() -> int), (() -> int) -> list(int) = { first, second -> twice(first) ++ twice(second) }
"""
    Assert.Equal<string list>([ ownDefinition "twice#int" ], functionsNamed (ownDefinition "twice") wat)

/// A def with a local function generic in a context variable of its own, which it calls with a function that waits
/// when `waits`, and with one that doesn't otherwise.
let private throughLocal (waits: bool) =
    let continuation = if waits then "{ x ->\n    sleep(1ms)\n    x * 2\n  }" else "{ x -> x * 2 }"
    normalized $$"""def doubled: [Async, Clock] int -> int = { n ->
  def through: [c] int, ([c] int -> int) -> int = { m, k -> k(m) }
  through(n, {{continuation}})
}
"""

[<Fact>]
let ``Run - a local function generic in a context variable of its own waits for a function it is given that waits`` () =
    let source = throughLocal true + "\nprintln(doubled(3))\n"
    let inlined, notInlined = runSourceBothWays source
    assertRan "6\n" inlined
    assertRan "6\n" notInlined

[<Fact>]
let ``A local function generic in a context variable of its own given a function that doesn't wait makes no state machine`` () =
    let wat = transpileWatNotInlined (throughLocal false)
    Assert.Empty(Regex.Matches(wat, @"\(func \$\S+__resume"))
