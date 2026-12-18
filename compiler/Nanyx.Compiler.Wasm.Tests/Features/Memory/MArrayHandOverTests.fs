module TranspilerWasmTests.Features.Memory.MArrayHandOver

open Xunit
open TranspilerWasmTestHelpers

// `MArray.toArray` and `MVector.toArray` hand over the array the elements are in when nothing uses the mutable
// collection afterwards, and copy it otherwise, as `MList.toList` does with its cells. The tests count the blocks the
// allocator hands out, with memory checks on.

let private program =
    normalized """import nanyx/collections.mutable

def total: Array(int) -> int = { xs -> array.fold(xs, 0, { acc, x -> acc + x }) }

def made: int -> int = { n ->
  memory {
    def xs = MArray.init(n, { i -> i })
    MArray.length(xs)
  }
}

def handed: int -> int = { n ->
  def xs = memory {
    def items = MArray.init(n, { i -> i })
    items \toArray
  }
  total(xs)
}

def copied: int -> int = { n ->
  memory {
    def items = MArray.init(n, { i -> i })
    def before = items \toArray
    ignore(items \set(0, 1000))
    total(before) * 100000 + total(items \toArray)
  }
}

def grown: int -> int = { n ->
  memory {
    def items = MVector.empty()
    for 1..n | i -> items += i
    MVector.length(items)
  }
}

def vectorHanded: int -> int = { n ->
  def xs = memory {
    def items = MVector.empty()
    for 1..n | i -> items += i
    items \toArray
  }
  total(xs) * 1000 + array.length(xs)
}

def vectorCopied: int -> int = { n ->
  memory {
    def items = MVector.empty()
    for 1..n | i -> items += i
    def before = items \toArray
    items += 1000
    total(before) * 100000 + total(items \toArray)
  }
}
"""

[<Fact>]
let ``MArray - toArray at the MArray's last use allocates nothing for the array`` () =
    use program = instantiateWasm program []
    let madeAllocations, count = allocationsOf program "made" 100
    let liveBefore = program.LiveBlocks
    let handedAllocations, total = allocationsOf program "handed" 100
    Assert.Equal(100, count)
    Assert.Equal(4950, total)
    Assert.Equal(madeAllocations, handedAllocations)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``MArray - toArray copies when the MArray is used afterwards`` () =
    use program = instantiateWasm program []
    let madeAllocations, _ = allocationsOf program "made" 100
    let liveBefore = program.LiveBlocks
    let copiedAllocations, total = allocationsOf program "copied" 100
    Assert.Equal(4950 * 100000 + 4950 + 1000, total)
    Assert.Equal(madeAllocations + 1, copiedAllocations)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``MVector - toArray at the MVector's last use allocates nothing for the array`` () =
    use program = instantiateWasm program []
    let grownAllocations, count = allocationsOf program "grown" 100
    let liveBefore = program.LiveBlocks
    let handedAllocations, total = allocationsOf program "vectorHanded" 100
    Assert.Equal(100, count)
    Assert.Equal(5050 * 1000 + 100, total)
    Assert.Equal(grownAllocations, handedAllocations)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``MVector - toArray copies when the MVector is used afterwards`` () =
    use program = instantiateWasm program []
    let grownAllocations, _ = allocationsOf program "grown" 100
    let liveBefore = program.LiveBlocks
    let copiedAllocations, total = allocationsOf program "vectorCopied" 100
    Assert.Equal(5050 * 100000 + 6050, total)
    Assert.True(copiedAllocations > grownAllocations, $"{copiedAllocations} blocks, against {grownAllocations} to grow it")
    Assert.Equal(liveBefore, program.LiveBlocks)
