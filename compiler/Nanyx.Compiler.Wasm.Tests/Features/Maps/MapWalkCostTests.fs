[<Xunit.Collection(Nanyx.TestTiming.collection)>]
module TranspilerWasmTests.Features.Maps.MapWalkCost

open Xunit
open TranspilerWasmTestHelpers

// A `for` loop over a map walks its trie in place, reading each bucket straight from its node's array (#2671).

let private walks =
    normalized
        """def entries = seq[0..9999] \seq.map { i -> (i, 1) } \seq.toList

def m = Map.fromList(entries)

def walkMap: int -> int = { passes ->
  memory {
    mut total = 0
    mut pass = 0
    while pass < passes ->
      for m | (_, v) -> total := total + v
      pass := pass + 1
    total
  }
}

def walkList: int -> int = { passes ->
  memory {
    mut total = 0
    mut pass = 0
    while pass < passes ->
      for entries | (_, v) -> total := total + v
      pass := pass + 1
    total
  }
}
"""

// The walk's cost is in its loads, one instruction each, so it is counted in fuel, which the machine's load doesn't
// change (#4015). A list walk does two dependent loads for each entry, and a walk of the map about six (#2671).
[<Fact>]
let ``A for loop over a 10,000-key map does under one and a half times the work of one over a list of its entries`` () =
    use program = instantiateWasm walks []
    // The first calls build the map and the list, which are worked out when first used.
    Assert.Equal(10000, program.Call("walkMap", 1))
    Assert.Equal(10000, program.Call("walkList", 1))
    let map, list = float (program.Work("walkMap", 10)), float (program.Work("walkList", 10))
    Assert.True(map / list < 1.5, $"a walk of the map took {map:N0} fuel, of the list {list:N0}: {map / list:F2} times")
