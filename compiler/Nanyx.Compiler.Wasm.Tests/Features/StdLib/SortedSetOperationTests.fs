module TranspilerWasmTests.Features.StdLib.SortedSetOperations

open System.IO
open Xunit
open TranspilerWasmTestHelpers

// `SortedMap.union`, and `SortedSet.union`, `intersection` and `difference`, split one tree at the other's keys and
// join the parts (#3995), where they folded the smaller collection into the larger one entry at a time.

/// The fold each used to be, written on the public functions, to compare with.
let private folds =
    """
def foldUnion: SortedSet(int), SortedSet(int) -> SortedSet(int) = { s, t ->
  if SortedSet.length(s) >= SortedSet.length(t)
    then SortedSet.fold(t, s, SortedSet.insert)
    else SortedSet.fold(s, t, SortedSet.insert)
}

def foldIntersection: SortedSet(int), SortedSet(int) -> SortedSet(int) = { s, t ->
  def small = if SortedSet.length(s) <= SortedSet.length(t) then s else t
  def large = if SortedSet.length(s) <= SortedSet.length(t) then t else s

  SortedSet.fold(small, SortedSet.empty, { kept, x -> if SortedSet.contains(large, x) then SortedSet.insert(kept, x) else kept })
}

def foldDifference: SortedSet(int), SortedSet(int) -> SortedSet(int) = { s, t -> SortedSet.fold(t, s, SortedSet.remove) }

def foldMapUnion: SortedMap(int, int), SortedMap(int, int) -> SortedMap(int, int) = { m, other ->
  if SortedMap.length(other) >= SortedMap.length(m)
    then SortedMap.fold(m, other, { acc, key, value -> if SortedMap.containsKey(acc, key) then acc else SortedMap.insert(acc, key, value) })
    else SortedMap.fold(other, m, SortedMap.insert)
}

-- `n` pseudo-random ints below `range`, from `seed`.
def randoms: int, int, int, list(int) -> list(int) = { n, seed, range, acc ->
  if n == 0 then acc else
    def next = (seed * 1103515245 + 12345) % 2147483648
    randoms(n - 1, next, range, [next % range, ...acc])
}
"""

[<Fact>]
let ``Union, intersection and difference give what the fold gave, and a balanced tree`` () =
    // The tree is the module's own, so the check is compiled into the module, from its source.
    let source = File.ReadAllText(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", "..", "..", "stdlib", "nanyx", "sortedmap.nyx"))
    let check =
        folds
        + """
def balancedIn: Tree(k, v) -> bool = {
  | #tip -> true
  | #bin(size, _, _, left, right) ->
    def l = sizeOf(left)
    def r = sizeOf(right)

    size == l + r + 1 and (l + r <= 1 or l <= 3 * r and r <= 3 * l) and balancedIn(left) and balancedIn(right)
}

def same: SortedSet(int), SortedSet(int) -> bool = { SortedSet(tree), expected ->
  balancedIn(tree) and SortedSet.toList(SortedSet(tree)) == SortedSet.toList(expected)
}

def sameMap: SortedMap(int, int), SortedMap(int, int) -> bool = { SortedMap(tree), expected ->
  balancedIn(tree) and SortedMap.toList(SortedMap(tree)) == SortedMap.toList(expected)
}

-- 1 when every operation on sets of `n` and of `n * 7 % 300` pseudo-random elements, from seeds that `seed` gives,
-- agrees with its fold.
def checked: int -> int = { seed ->
  def n = seed * 37 % 500
  def m = n * 7 % 300
  def range = if seed % 3 == 0 then 50 else 5000
  def s = SortedSet.fromList(randoms(n, seed, range, []))
  def t = SortedSet.fromList(randoms(m, seed + 1000, range, []))
  def far = SortedSet.fromList(list.map(randoms(m, seed + 2000, range, []), { x -> x + 10000 }))
  def a = SortedMap.fromList(list.map(randoms(n, seed, range, []), { x -> (x, x) }))
  def b = SortedMap.fromList(list.map(randoms(m, seed + 1000, range, []), { x -> (x, -x) }))

  def allGood = same(SortedSet.union(s, t), foldUnion(s, t)) and same(SortedSet.union(t, s), foldUnion(t, s)) and
    same(SortedSet.union(s, far), foldUnion(s, far)) and same(SortedSet.union(far, s), foldUnion(far, s)) and
    same(SortedSet.intersection(s, t), foldIntersection(s, t)) and same(SortedSet.intersection(t, s), foldIntersection(t, s)) and
    same(SortedSet.intersection(s, far), SortedSet.empty) and
    same(SortedSet.difference(s, t), foldDifference(s, t)) and same(SortedSet.difference(t, s), foldDifference(t, s)) and
    same(SortedSet.difference(s, far), s) and same(SortedSet.difference(s, s), SortedSet.empty) and
    sameMap(SortedMap.union(a, b), foldMapUnion(a, b)) and sameMap(SortedMap.union(b, a), foldMapUnion(b, a))

  if allGood then 1 else 0
}
"""
    use program = instantiateWasm (normalized (source + check)) []
    for seed in 0..40 do
        Assert.True(program.Call("checked", seed) = 1, $"the sets from seed {seed}")

/// Sets whose elements interleave or fall in separate stretches, and the old folds, to count the work of each.
let private sizing =
    normalized (
        """import nanyx/collections
"""
        + folds
        + """
def range: int, int, int -> SortedSet(int) = { first, step, n -> SortedSet.fromList(seq[0..n - 1] \seq.map { i -> first + i * step } \seq.toList) }

def evens = range(0, 2, 10000)

def odds = range(1, 2, 10000)

def low = range(0, 1, 10000)

def high = range(20000, 1, 10000)

def few = range(0, 1000, 100)

def many = range(0, 1, 100000)

def unionInterleaved: int -> int = { _ -> SortedSet.length(SortedSet.union(evens, odds)) }

def foldUnionInterleaved: int -> int = { _ -> SortedSet.length(foldUnion(evens, odds)) }

def unionApart: int -> int = { _ -> SortedSet.length(SortedSet.union(low, high)) }

def foldUnionApart: int -> int = { _ -> SortedSet.length(foldUnion(low, high)) }

def differenceOfFew: int -> int = { _ -> SortedSet.length(SortedSet.difference(few, many)) }

def foldDifferenceOfFew: int -> int = { _ -> SortedSet.length(foldDifference(few, many)) }
"""
    )

[<Fact>]
let ``Union and difference cost no more than the fold, and far less when the sets are apart or one is small`` () =
    use program = instantiateWasm sizing []
    // The first calls build the sets, which are worked out when first used.
    for name, expected in
        [ "unionInterleaved", 20000; "foldUnionInterleaved", 20000; "unionApart", 20000; "foldUnionApart", 20000
          "differenceOfFew", 0; "foldDifferenceOfFew", 0 ] do
        Assert.Equal(expected, program.Call(name, 0))
    let work (name: string) = float (program.Work(name, 0))
    let interleaved, foldInterleaved = work "unionInterleaved", work "foldUnionInterleaved"
    Assert.True(interleaved <= foldInterleaved, $"the union of interleaved sets took {interleaved:N0} fuel, the fold {foldInterleaved:N0}")
    let apart, foldApart = work "unionApart", work "foldUnionApart"
    Assert.True(apart * 10.0 <= foldApart, $"the union of sets apart took {apart:N0} fuel, the fold {foldApart:N0}")
    let few, foldFew = work "differenceOfFew", work "foldDifferenceOfFew"
    Assert.True(few * 10.0 <= foldFew, $"100 elements less 100,000 took {few:N0} fuel, the fold {foldFew:N0}")
