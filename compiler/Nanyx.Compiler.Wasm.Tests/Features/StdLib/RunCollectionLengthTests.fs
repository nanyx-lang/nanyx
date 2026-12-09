module TranspilerWasmTests.Features.StdLib.RunCollectionLength

open Xunit
open TranspilerWasmTestHelpers

// #1769: every collection gives its size as `length`, maps, sets, `MList` and `MStack` among them.

[<Fact>]
let ``Run - a map, a set, an MList and an MStack give their size as length`` () =
    runSource
        """
import nanyx/collections.mutable

@entry
def main = {
  def m = ["a" => 1, "b" => 2, "c" => 3]
  def s = Set.fromList([1, 2, 2, 3, 3])
  def sizes = memory {
    def items = MList.empty()
    items += 4
    items += 5
    def stack = MStack.empty()
    stack \push("x")
    (MList.length(items), MStack.length(stack))
  }
  println("{Map.length(m)} {Set.length(s)} {m \map.length} {s \set.length} {sizes}")
}
"""
    |> assertRan "3 3 3 3 (2, 1)\n"
