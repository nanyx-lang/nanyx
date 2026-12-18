/// A tag whose payload is a `bool` or a small integer packs it above its code, so `#some(true)` is a value, never a
/// cell (see "Value representation" in docs/src/content/deep-dives/memory-management.md and `CoreIrLayout.packs`). The
/// constant `#error(#notFound)`s beside them are static cells (see `StaticTags`).
module TranspilerWasmTests.Features.Tags.PackedPayload

open Xunit
open TranspilerWasmTestHelpers

/// `kept(n)` keeps `n` results of `check`, which calls itself so that it is not inlined, in a list, and counts the
/// `#some(true)`s among them. `keptNone(n)` keeps as many `#none`s.
let private keeping =
    normalized """def check: int -> #some(bool) | #error(#notFound | #bad) = { n ->
  if n < 0 then check(0 - n) else if n % 3 == 0 then #some(n % 2 == 0) else if n % 3 == 1 then #error(#notFound) else #error(#bad)
}

def keptFrom: int, list(#some(bool) | #error(#notFound | #bad)) -> list(#some(bool) | #error(#notFound | #bad)) = { n, acc ->
  if n == 0 then acc else keptFrom(n - 1, [ check(n), ...acc ])
}

def kept: int -> int = { n ->
  keptFrom(n, []) \list.filter({ r -> r == #some(true) }) \list.length
}

def noneFrom: int, list(#some(bool) | #none) -> list(#some(bool) | #none) = { n, acc ->
  if n == 0 then acc else noneFrom(n - 1, [ #none, ...acc ])
}

def keptNone: int -> int = { n -> noneFrom(n, []) \list.length }
"""

[<Fact>]
let ``A tag whose payload is packed allocates no more than a tag without a payload`` () =
    use program = instantiateWasm keeping []
    let liveBefore = program.LiveBlocks
    let keptAllocations, count = allocationsOf program "kept" 1200
    let noneAllocations, length = allocationsOf program "keptNone" 1200
    Assert.Equal(200, count)
    Assert.Equal(1200, length)
    // The list's cells, which the filter reuses, and nothing for the tags.
    Assert.Equal(noneAllocations, keptAllocations)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``A function that gives packed tags makes no cell, and has no second version`` () =
    let wat = transpileWat keeping
    Assert.DoesNotContain("tag_box", functionText "check" wat)
    Assert.DoesNotContain("$check__parts", wat)

[<Fact>]
let ``Run - a packed tag is matched, compared, hashed and printed as a cell is`` () =
    let source =
        normalized """def check: int -> #some(bool) | #error(#notFound | #bad) = { n ->
  if n > 0 then #some(n > 5) else if n == 0 then #error(#notFound) else #error(#bad)
}

def small: int -> #some(Int8) | #none = { n -> if n > 0 then #some(Int8.fromInt(0 - n)) else #none }

def mixed: int -> #flag(bool) | #name(string) = { n -> if n > 0 then #flag(true) else #name("x{n}") }

println([ check(7), check(1), check(0), check(-1) ])
println(check(7) == #some(true))
println(check(0) == #error(#bad))
println(small(5))
match small(3)
  | #some(v) -> println(v)
  | #none -> println("none")
match check(-1)
  | #error(#bad) -> println("bad")
  | #error(#notFound) -> println("not found")
  | #some(b) -> println("some {b}")
println([ mixed(1), mixed(0) ])
println("{#some(true)}")
def m: Map(#some(bool) | #error(#bad), int) =
  Map.empty \Map.insert(#some(true), 1) \Map.insert(#some(false), 2) \Map.insert(#error(#bad), 3)
println(Map.get(m, #some(false)))
println(Map.get(m, #error(#bad)))
dbg(check(-1))
"""
    runSource source
    |> assertRanWithDbg
        "[#some(true), #some(false), #error(#notFound), #error(#bad)]\ntrue\nfalse\n#some(-5)\n-3\nbad\n[#flag(true), #name(x0)]\n#some(true)\n#some(2)\n#some(3)\n"
        "[main.nyx:26] #error(#bad)\n"
