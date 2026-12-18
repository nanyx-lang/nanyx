/// A tag whose payload is unit, `#some()`, is held as its code, as `#some` would be, and never as a cell (see "Value
/// representation" in docs/src/content/deep-dives/memory-management.md and `CoreIrUnitPayloads`).
module TranspilerWasmTests.Features.Tags.UnitPayload

open Xunit
open TranspilerWasmTestHelpers

/// `kept(n)` keeps `n` results of `step`, which calls itself so that it is not inlined, in a list, and counts the
/// `#some()`s among them. `keptNone(n)` keeps as many `#none`s.
let private keeping =
    normalized """def step: int -> #some() | #none = { n ->
  if n < 0 then step(0 - n) else if n % 2 == 0 then #some() else #none
}

def keptFrom: int, list(#some() | #none) -> list(#some() | #none) = { n, acc ->
  if n == 0 then acc else keptFrom(n - 1, [ step(n), ...acc ])
}

def kept: int -> int = { n ->
  keptFrom(n, []) \list.filter({ r -> r == #some() }) \list.length
}

def noneFrom: int, list(#some() | #none) -> list(#some() | #none) = { n, acc ->
  if n == 0 then acc else noneFrom(n - 1, [ #none, ...acc ])
}

def keptNone: int -> int = { n -> noneFrom(n, []) \list.length }
"""

[<Fact>]
let ``A #some() that is kept allocates no more than a tag without a payload`` () =
    use program = instantiateWasm keeping []
    let liveBefore = program.LiveBlocks
    let keptAllocations, count = allocationsOf program "kept" 1000
    let noneAllocations, length = allocationsOf program "keptNone" 1000
    Assert.Equal(500, count)
    Assert.Equal(1000, length)
    // The list's cells, which the filter reuses, and nothing for the tags.
    Assert.Equal(noneAllocations, keptAllocations)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``A function that gives #some() makes its code, and has no second version`` () =
    let wat = transpileWat keeping
    let step = functionText "step" wat
    Assert.DoesNotContain("tag_box", step)
    Assert.DoesNotContain("$step__parts", wat)

[<Fact>]
let ``Run - #some() is matched, compared and printed as before`` () =
    let source =
        normalized """def opt = { (n: int) -> if n > 2 then #some() else #none }

def describe: #some() | #rejected(string) -> string = {
  | #some() -> "saved"
  | #rejected(why) -> "rejected: {why}"
}

println(describe(#some()))
println(describe(#rejected("no")))
println(opt(3) == #some())
println(opt(1) == #some())
println([ #some(), #none, opt(5) ])
match opt(4)
  | #some(u) -> println(u == ())
  | #none -> println("none")
dbg(opt(7))
"""
    runSource source
    |> assertRanWithDbg "saved\nrejected: no\ntrue\nfalse\n[#some(), #none, #some()]\ntrue\n" "[main.nyx:16] #some()\n"
