module TranspilerWasmTests.Features.Arrays.MArrayAllocation

open Xunit
open TranspilerWasmTestHelpers

// Making a mutable array, copying one to and from an array, and copying a slice out, without a list in between
// (#1886): each array is one block, made at its length and filled in place. The tests count the blocks the allocator
// hands out, with memory checks on.

let private program =
    normalized """import (
  nanyx/collections.mutable
  nanyx/collections
)

def made: int -> int = { n ->
  memory {
    def xs = MArray.init(n, { i -> i })
    MArray.length(xs)
  }
}

def created: int -> int = { n ->
  memory {
    def xs: MArray(int) = MArray.defaults(n)
    MArray.length(xs)
  }
}

def source: int -> Array(int) = { n -> array.init(n, { i -> i }) }

def sourced: int -> int = { n -> array.length(source(n)) }

def copied: int -> int = { n ->
  def xs = source(n)
  def ys = memory {
    def m = MArray.fromArray(xs)
    MArray.set(m, 0, 7)
    MArray.toArray(m)
  }
  someOr(ys(0), 0) + someOr(xs(0), 0) + array.length(ys)
}

def slicedOnly: int -> int = { n ->
  def xs = source(n)
  Slice.length(array.slice(xs, 1..<n))
}

def sliced: int -> int = { n ->
  def xs = source(n)
  def ys = Slice.toArray(array.slice(xs, 1..<n))
  array.fold(ys, 0, { total, x -> total + x })
}

def mslicedOnly: int -> int = { n ->
  memory {
    def m = MArray.init(n, { i -> i })
    def s = MArray.slice(m, 1..<n)
    MSlice.length(s)
  }
}

def msliced: int -> int = { n ->
  memory {
    def m = MArray.init(n, { i -> i })
    def ys = MSlice.toArray(MArray.slice(m, 1..<n))
    array.fold(ys, 0, { total, x -> total + x })
  }
}

def words: int -> int = { n ->
  def xs = array.init(n, { i -> "w{i}" })
  def ys = memory {
    def m = MArray.fromArray(xs)
    MArray.set(m, 0, "changed")
    MSlice.toArray(MArray.slice(m, 0..<2))
  }
  string.length(someOr(ys(0), "")) + string.length(someOr(xs(0), ""))
}
"""

[<Fact>]
let ``MArray - init and defaults make one block for the array`` () =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    // The array, which stays in its `memory` block, so its box is in the block with it (see `CoreIrBlockArrays`), and the
    // block's region, which it needs only where a function value is called.
    let initAllocations, length = allocationsOf program "made" 1000
    Assert.Equal(1000, length)
    Assert.Equal(2, initAllocations)
    let defaultsAllocations, length = allocationsOf program "created" 1000
    Assert.Equal(1000, length)
    Assert.Equal(1, defaultsAllocations)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``MArray - fromArray makes one block for the array, and toArray at its last use hands it over`` () =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    let sourceAllocations, _ = allocationsOf program "sourced" 1000
    let copiedAllocations, result = allocationsOf program "copied" 1000
    Assert.Equal(7 + 0 + 1000, result)
    // The source array, then a block for the mutable array's array and one for its box, and the region of the `memory`
    // block. `toArray` hands over the mutable array's array, which nothing uses afterwards, rather than copying it.
    Assert.Equal(3, copiedAllocations - sourceAllocations)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``Slice and MSlice - toArray makes one block`` () =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    let slicedOnlyAllocations, _ = allocationsOf program "slicedOnly" 1000
    let slicedAllocations, total = allocationsOf program "sliced" 1000
    Assert.Equal(499500, total)
    // Beyond the source array, the slice and the interval it is taken by: the copy.
    Assert.Equal(slicedOnlyAllocations + 1, slicedAllocations)
    let mslicedOnlyAllocations, _ = allocationsOf program "mslicedOnly" 1000
    let mslicedAllocations, total = allocationsOf program "msliced" 1000
    Assert.Equal(499500, total)
    Assert.Equal(mslicedOnlyAllocations + 1, mslicedAllocations)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``MArray - copies of strings keep a reference of their own to each`` () =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    let _, result = allocationsOf program "words" 10
    // "changed" in the copy back, and "w0" still in the array copied from.
    Assert.Equal(7 + 2, result)
    Assert.Equal(liveBefore, program.LiveBlocks)
