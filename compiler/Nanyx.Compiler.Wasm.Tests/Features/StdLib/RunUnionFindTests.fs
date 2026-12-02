module TranspilerWasmTests.Features.StdLib.RunUnionFind

open Xunit
open TranspilerWasmTestHelpers

// The union-find `MUnionFind` in `nanyx/munionfind`, which lives in a `memory` block.

[<Fact>]
let ``Run - a union-find joins groups and says which elements are together`` () =
    runSource
        """
import nanyx/collections.mutable

def result = memory {
  def uf = MUnionFind.create(6)
  def joined = [
    MUnionFind.union(uf, 0, 2)
    MUnionFind.union(uf, 3, 4)
    MUnionFind.union(uf, 2, 0)
    MUnionFind.union(uf, 4, 5)
  ]

  (
    joined
    MUnionFind.groups(uf)
    MUnionFind.groupCount(uf)
    MUnionFind.connected(uf, 3, 5)
    MUnionFind.connected(uf, 0, 1)
    MUnionFind.groupSize(uf, 5)
    MUnionFind.find(uf, 2) == MUnionFind.find(uf, 0)
    MUnionFind.length(uf)
  )
}

println(result)
"""
    |> assertRan "([true, true, false, true], [[0, 2], [1], [3, 4, 5]], 3, true, false, 3, true, 6)\n"

[<Fact>]
let ``Run - a union-find of no elements has no groups`` () =
    runSource
        """
import nanyx/collections.mutable

println(memory {
  def uf = MUnionFind.create(-3)

  (MUnionFind.length(uf), MUnionFind.groupCount(uf), MUnionFind.groups(uf))
})
"""
    |> assertRan "(0, 0, [])\n"

[<Fact>]
let ``Run - an element out of range stops the program, saying which`` () =
    let source = """
import nanyx/collections.mutable

@entry
def main = {
  println(memory {
    def uf = MUnionFind.create(3)

    MUnionFind.union(uf, 1, 3)
  })
}
"""
    let outcome = runSource (source.ReplaceLineEndings "\n")
    Assert.Equal(1, outcome.ExitCode)
    Assert.Equal("crash: MUnionFind.union: 3 is not an element; there are 3, from 0\n", withoutStack outcome.StandardError)

[<Fact>]
let ``Run - a union-find finds a minimum spanning tree, as Kruskal's algorithm uses it`` () =
    runSource
        """
import nanyx/collections.mutable

-- Each edge is its weight and the two places it joins.
def edges = [(4, 0, 1), (1, 1, 2), (3, 0, 2), (2, 2, 3), (5, 3, 4), (7, 1, 4)]

def spanning = memory {
  def uf = MUnionFind.create(5)

  list.filter(list.sort(edges), { edge -> MUnionFind.union(uf, edge.1, edge.2) })
}

println("{spanning} {list.sum(list.map(spanning, { edge -> edge.0 }))}")
"""
    |> assertRan "[(1, 1, 2), (2, 2, 3), (3, 0, 2), (5, 3, 4)] 11\n"

[<Fact>]
let ``Run - a union-find of 200,000 elements joined in a chain finds each`` () =
    runSource
        """
import nanyx/collections.mutable

def joinFrom: [Memory] MUnionFind, int -> () = { uf, i ->
  if i < MUnionFind.length(uf) - 1 then
    MUnionFind.union(uf, i, i + 1)
    joinFrom(uf, i + 1)
  else ()
}

println(memory {
  def uf = MUnionFind.create(200000)

  joinFrom(uf, 0)
  (MUnionFind.groupCount(uf), MUnionFind.connected(uf, 0, 199999), MUnionFind.groupSize(uf, 12345))
})
"""
    |> assertRan "(1, true, 200000)\n"

/// `join(n)` joins `n` elements in a chain, each new one to the first, then asks whether each is with the last.
let private joining =
    normalized
        """import nanyx/collections.mutable

def joined: [Memory] MUnionFind, int -> () = { uf, i ->
  if i < MUnionFind.length(uf) then
    MUnionFind.union(uf, i, i - 1)
    joined(uf, i + 1)
  else ()
}

def counted: [Memory] MUnionFind, int, int -> int = { uf, i, total ->
  if i < 0 then total else
    counted(uf, i - 1, if MUnionFind.connected(uf, i, MUnionFind.length(uf) - 1) then total + 1 else total)
}

def join: int -> int = { n ->
  memory {
    def uf = MUnionFind.create(n)

    joined(uf, 1)
    counted(uf, n - 1, 0)
  }
}
"""

[<Fact>]
let ``Joining elements in a chain and finding each takes work in proportion to how many there are`` () =
    use program = instantiateWasm joining []
    Assert.Equal(1000, program.Call("join", 1000))
    let small, large = float (program.Work("join", 1000)), float (program.Work("join", 8000))
    // Close to 8 for eight times the elements; without union by size or the shortening of paths, a chain's finds
    // walk it from the end, and the ratio is 64.
    Assert.True(large / small < 10.0, $"1,000 elements took {small} fuel, 8,000 took {large}")
