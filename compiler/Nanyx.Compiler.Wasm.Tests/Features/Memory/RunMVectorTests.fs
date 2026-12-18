module TranspilerWasmTests.Features.Memory.MVector

open Xunit
open TranspilerWasmTestHelpers

// `MVector(a)` in `nanyx/mvector`: an `MArray` with room to spare, which `add` doubles when it is full. The tests run
// with memory checks on, so an element the vector does not give up, in a slot it has grown or popped, is reported.

[<Fact>]
let ``Run - a vector grows past its room, and reads, sets and pops by index`` () =
    let source = """
import nanyx/collections.mutable

@entry
def main = {
  def result = memory {
    def items = MVector.empty()
    for 1..10 | i -> items += i
    def popped = items \pop
    def set = items \set(0, 100)
    def outside = items \set(9, 0)
    (MVector.toList(items), popped, set, outside, MVector.at(items, 8), MVector.at(items, 9), MVector.at(items, -1), MVector.length(items), MVector.last(items))
  }
  println(result)
}
"""
    runSource (normalized source)
    |> assertRan "([100, 2, 3, 4, 5, 6, 7, 8, 9], #some(10), #ok, #outOfRange, #some(9), #notFound, #notFound, 9, #some(9))\n"

[<Fact>]
let ``Run - a vector of strings gives up what it pops and what it clears`` () =
    let source = """
import nanyx/collections.mutable

@entry
def main = {
  def result = memory {
    def items = MVector.empty()
    for 1..20 | i -> items += "s{i}"
    for 1..18 | _ -> ignore(items \pop)
    def kept = MVector.toList(items)
    MVector.clear(items)
    items += "again"
    def emptied = MVector.empty()
    emptied += "one"
    def last = emptied \pop
    (kept, MVector.toList(items), last, emptied \pop, MVector.isEmpty(emptied))
  }
  println(result)
}
"""
    runSource (normalized source) |> assertRan "([s1, s2], [again], #some(one), #empty, true)\n"

[<Fact>]
let ``Run - a vector literal is sorted, reversed, folded and walked`` () =
    let source = """
import nanyx/collections.mutable

@entry
def main = {
  def result = memory {
    def items: MVector(int) = [3, 1, 2]
    MVector.sort(items)
    def sorted = MVector.toArray(items)
    MVector.reverse(items)
    def doubled = MVector.empty()
    for items | x -> doubled += x * 2
    (sorted, MVector.toList(doubled), MVector.fold(items, 0, { acc, x -> acc + x }), MVector.findIndex(items, { x -> x == 1 }), MVector.contains(items, 4))
  }
  println(result)
}
"""
    runSource (normalized source) |> assertRan "([1, 2, 3], [6, 4, 2], 6, #some(2), false)\n"

[<Fact>]
let ``Run - a reference an inner block adds to an outer block's MVector lives until the outer block ends`` () =
    let source = """
import nanyx/collections.mutable
import nanyx/memory

def v = memory { context m ->
  def items: MVector(MRef(int)) = MVector.empty()
  items += MRef.new(1)
  memory {
    use m
    for 2..9 | i -> items += MRef.new(i)
  }
  MVector.toList(items) \list.map { r -> MRef.get(r) } \list.sum
}
println(v)
"""
    runSource (normalized source) |> assertRan "45\n"

let private program =
    normalized """import nanyx/collections.mutable

def built: int -> int = { n ->
  memory {
    def items = MVector.empty()
    for 1..n | i -> items += i
    MVector.length(items)
  }
}
"""

[<Fact>]
let ``MVector - adding allocates only when the array doubles`` () =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    let thousand, count = allocationsOf program "built" 1000
    let twoThousand, _ = allocationsOf program "built" 2000
    Assert.Equal(1000, count)
    // 1000 elements take 9 doublings from 4, and 2000 take one more: what a doubling makes, the array, the box it is in
    // and the function that fills it, and nothing for each element.
    Assert.Equal(3, twoThousand - thousand)
    Assert.True(thousand < 40, $"{thousand} blocks for 1000 elements")
    Assert.Equal(liveBefore, program.LiveBlocks)
