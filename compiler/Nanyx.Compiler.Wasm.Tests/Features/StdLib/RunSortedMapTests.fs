module TranspilerWasmTests.Features.StdLib.RunSortedMap

open System.IO
open Xunit
open TranspilerWasmTestHelpers

// The weight-balanced trees `SortedMap(k, v)` and `SortedSet(a)` in `nanyx/sortedmap`.

[<Fact>]
let ``Run - a sorted map keeps its keys in order, and finds, inserts and removes them`` () =
    runSource
        """
import nanyx/collections

def m = SortedMap[30 => "c", 10 => "a", 20 => "b", 40 => "d"]
def none: SortedMap(int, int) = SortedMap.empty

println(m)
println("{SortedMap.at(m, 20)} {SortedMap.at(m, 25)} {SortedMap.containsKey(m, 40)} {SortedMap.length(m)}")
println("{SortedMap.remove(m, 20)} {SortedMap.remove(m, 99)} {m \insert(20, "B")}")
println("{SortedMap.keys(m)} {SortedMap.values(m)} {SortedMap.isEmpty(m)} {none}")
for m | key, value -> print("{key}={value} ")
println("")
"""
    |> assertRan
        "SortedMap[10 => a, 20 => b, 30 => c, 40 => d]\n#some(b) #notFound true 4\nSortedMap[10 => a, 30 => c, 40 => d] SortedMap[10 => a, 20 => b, 30 => c, 40 => d] SortedMap[10 => a, 20 => B, 30 => c, 40 => d]\n[10, 20, 30, 40] [a, b, c, d] false SortedMap[=>]\n10=a 20=b 30=c 40=d \n"

[<Fact>]
let ``Run - a sorted map answers first, last, floor, ceiling, range, rank and entryAt`` () =
    runSource
        """
import nanyx/collections

def m = SortedMap[30 => "c", 10 => "a", 20 => "b", 40 => "d"]
def none: SortedMap(int, string) = SortedMap.empty

println("{SortedMap.first(m)} {SortedMap.last(m)} {SortedMap.first(none)}")
println("{SortedMap.floor(m, 25)} {SortedMap.floor(m, 20)} {SortedMap.floor(m, 5)}")
println("{SortedMap.ceiling(m, 25)} {SortedMap.ceiling(m, 40)} {SortedMap.ceiling(m, 45)}")
println("{SortedMap.range(m, 15..30)} {SortedMap.range(m, 10..<40)} {SortedMap.range(m, 31..39)}")
println("{SortedMap.range(m, 25..)} {SortedMap.range(m, Interval.after(30))} {SortedMap.range(m, 30..10)}")
println("{SortedMap.rank(m, 25)} {SortedMap.rank(m, 10)} {SortedMap.rank(m, 99)}")
println("{SortedMap.entryAt(m, 0)} {SortedMap.entryAt(m, 3)} {SortedMap.entryAt(m, 4)} {SortedMap.entryAt(m, -1)}")
"""
    |> assertRan
        "#some(10, a) #some(40, d) #empty\n#some(20, b) #some(20, b) #notFound\n#some(30, c) #some(40, d) #notFound\nSortedMap[20 => b, 30 => c] SortedMap[10 => a, 20 => b, 30 => c] SortedMap[=>]\nSortedMap[30 => c, 40 => d] SortedMap[40 => d] SortedMap[=>]\n2 0 4\n#some(10, a) #some(40, d) #notFound #notFound\n"

[<Fact>]
let ``Run - a sorted map's update, union, map, filter, fold, find, any and all`` () =
    runSource
        """
import nanyx/collections

def m = SortedMap[1 => 10, 2 => 20, 3 => 30]
def counted = m \update(2, { | #some(n) -> n + 1 | #notFound -> 0 }) \update(9, { | #some(n) -> n | #notFound -> 0 })

println("{counted} {SortedMap.union(m, SortedMap[2 => 99, 4 => 40])}")
println("{SortedMap.map(m, { n -> n * 2 })} {SortedMap.filter(m, { k, v -> k != 2 and v > 0 })}")
println("{SortedMap.fold(m, 0, { acc, k, v -> acc + k * v })} {SortedMap.find(m, { k, v -> v > 15 })}")
println("{SortedMap.any(m, { k, _ -> k == 3 })} {SortedMap.all(m, { _, v -> v < 30 })}")
"""
    |> assertRan
        "SortedMap[1 => 10, 2 => 21, 3 => 30, 9 => 0] SortedMap[1 => 10, 2 => 99, 3 => 30, 4 => 40]\nSortedMap[1 => 20, 2 => 40, 3 => 60] SortedMap[1 => 10, 3 => 30]\n140 #some(2, 20)\ntrue false\n"

[<Fact>]
let ``Run - sorted maps holding the same entries are equal and hash alike, however they were built`` () =
    runSource
        """
import nanyx/collections

def up = SortedMap.fromList([(1, "a"), (2, "b"), (3, "c")])
def down = SortedMap.empty \insert(3, "c") \insert(9, "z") \insert(2, "b") \insert(1, "a") \remove(9)

println("{up == down} {SortedMap.hash(up) == SortedMap.hash(down)} {up == down \insert(2, "B")}")
"""
    |> assertRan "true true false\n"

[<Fact>]
let ``Run - an old sorted map reads the same after a new one is made from it`` () =
    runSource
        """
import nanyx/collections

def m = SortedMap[1 => "a", 2 => "b"]
def more = m \insert(3, "c")
def fewer = m \remove(1)

println("{m} {more} {fewer}")
"""
    |> assertRan "SortedMap[1 => a, 2 => b] SortedMap[1 => a, 2 => b, 3 => c] SortedMap[2 => b]\n"

[<Fact>]
let ``Run - a sorted set keeps its elements once each, in order`` () =
    runSource
        """
import nanyx/collections

def s = SortedSet[5, 3, 9, 1, 3]
def none: SortedSet(int) = SortedSet.empty

println("{s} {SortedSet.length(s)} {SortedSet.contains(s, 3)} {SortedSet.contains(s, 4)} {SortedSet.remove(s, 5)}")
println("{SortedSet.first(s)} {SortedSet.last(s)} {SortedSet.floor(s, 4)} {SortedSet.ceiling(s, 4)} {SortedSet.ceiling(s, 10)}")
println("{SortedSet.range(s, 2..<6)} {SortedSet.range(s, 3..<5)} {SortedSet.rank(s, 5)} {SortedSet.at(s, 1)} {SortedSet.at(s, 4)}")
println("{SortedSet.union(s, SortedSet[2, 3])} {SortedSet.intersection(s, SortedSet[3, 9, 10])} {SortedSet.difference(s, SortedSet[3])}")
println("{SortedSet.isSubset(SortedSet[1, 9], s)} {SortedSet.isSubset(SortedSet[1, 2], s)} {s == SortedSet[9, 5, 3, 1]}")
println("{SortedSet.map(s, { x -> x % 2 })} {SortedSet.filter(s, { x -> x > 2 })} {SortedSet.hash(s) == SortedSet.hash(SortedSet[1, 3, 5, 9])}")
for s | x -> print("{x} ")
println("{none}")
"""
    |> assertRan
        "SortedSet[1, 3, 5, 9] 4 true false SortedSet[1, 3, 9]\n#some(1) #some(9) #some(3) #some(5) #notFound\nSortedSet[3, 5] SortedSet[3] 2 #some(3) #notFound\nSortedSet[1, 2, 3, 5, 9] SortedSet[3, 9] SortedSet[1, 5, 9]\ntrue false true\nSortedSet[1] SortedSet[3, 5, 9] true\n1 3 5 9 SortedSet[]\n"

[<Fact>]
let ``Run - a sorted set stays sorted and the right size through 100,000 inserts and removes`` () =
    runSource
        """
import nanyx/collections

-- 7919 and 31 have inverses modulo 100003, so each i gives a different element.
def filled = seq[1..100000] \seq.fold(SortedSet.empty, { s, i -> SortedSet.insert(s, (i * 7919) % 100003) })
def emptied = seq[1..60000] \seq.fold(filled, { s, i -> SortedSet.remove(s, (i * 31) % 100003) })
def elements = SortedSet.toList(emptied)

println("{SortedSet.length(filled)} {SortedSet.length(emptied) == list.length(elements)}")
println("{elements == list.sort(elements)} {SortedSet.at(emptied, SortedSet.length(emptied) - 1) == SortedSet.last(emptied)}")
"""
    |> assertRan "100000 true\ntrue true\n"

/// `fill(n)` inserts the keys `1` to `n` in order, the case that makes an unbalanced tree a list, then finds each.
let private filling =
    normalized
        """import nanyx/collections

def filled: int, int, SortedMap(int, int) -> SortedMap(int, int) = { i, n, m ->
  if i > n then m else filled(i + 1, n, m \insert(i, i))
}

def found: SortedMap(int, int), int, int -> int = { m, i, total ->
  match SortedMap.at(m, i)
    | #some(value) -> found(m, i + 1, total + value)
    | #notFound -> total
}

def fill: int -> int = { n -> found(filled(1, n, SortedMap.empty), 1, 0) }
"""

[<Fact>]
let ``Inserting keys in order and finding each takes work that grows with the size times its log`` () =
    use program = instantiateWasm filling []
    Assert.Equal(1000 * 1001 / 2, program.Call("fill", 1000))
    let small, large = float (program.Work("fill", 1000)), float (program.Work("fill", 8000))
    // n log n gives a ratio of about 10.4 for eight times the keys; a tree that kept them unbalanced gives 64.
    Assert.True(large / small < 14.0, $"1,000 keys took {small} fuel, 8,000 took {large}")

/// Maps of 1,000 and 10,000 keys, and functions that filter, map or take a range of each, keeping every entry.
let private keeping =
    normalized
        """import nanyx/collections

def keys: int -> SortedMap(int, int) = { n -> SortedMap.fromList(seq[1..n] \seq.map { i -> (i, i) } \seq.toList) }

def small = keys(1000)

def large = keys(10000)

def filtered: SortedMap(int, int) -> int = { m -> SortedMap.length(SortedMap.filter(m, { _, _ -> true })) }

def mapped: SortedMap(int, int) -> int = { m -> SortedMap.length(SortedMap.map(m, { v -> v + 1 })) }

def ranged: SortedMap(int, int) -> int = { m -> SortedMap.length(SortedMap.range(m, 0..)) }

def filterSmall: int -> int = { _ -> filtered(small) }

def filterLarge: int -> int = { _ -> filtered(large) }

def mapSmall: int -> int = { _ -> mapped(small) }

def mapLarge: int -> int = { _ -> mapped(large) }

def rangeSmall: int -> int = { _ -> ranged(small) }

def rangeLarge: int -> int = { _ -> ranged(large) }
"""

[<Fact>]
let ``Filtering, mapping or taking a range of a sorted map builds the result in work that grows with its size`` () =
    use program = instantiateWasm keeping []
    for small, large in [ "filterSmall", "filterLarge"; "mapSmall", "mapLarge"; "rangeSmall", "rangeLarge" ] do
        // The first calls build the two maps, which are worked out when first used.
        Assert.Equal(1000, program.Call(small, 0))
        Assert.Equal(10000, program.Call(large, 0))
        let perSmall, perLarge = float (program.Work(small, 0)) / 1000.0, float (program.Work(large, 0)) / 10000.0
        // Inserting each entry, as before #3994, cost about 1.4 times as much per entry for ten times the entries.
        Assert.True(perLarge <= 1.2 * perSmall, $"{small}: {perSmall:F0} fuel an entry of 1,000, {perLarge:F0} of 10,000")

[<Fact>]
let ``A sorted map or set built from entries in order is balanced`` () =
    // The tree is the module's own, so the check is compiled into the module, from its source.
    let source = File.ReadAllText(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", "..", "..", "stdlib", "nanyx", "sortedmap.nyx"))
    let check =
        """
def balancedIn: Tree(k, v) -> bool = {
  | #tip -> true
  | #bin(size, _, _, left, right) ->
    def l = sizeOf(left)
    def r = sizeOf(right)

    size == l + r + 1 and (l + r <= 1 or l <= 3 * r and r <= 3 * l) and balancedIn(left) and balancedIn(right)
}

def mapBalanced: SortedMap(k, v) -> bool = { SortedMap(tree) -> balancedIn(tree) }

def setBalanced: SortedSet(a) -> bool = { SortedSet(tree) -> balancedIn(tree) }

def checked: int -> int = { n ->
  def m = SortedMap.fromList(seq[1..n] \seq.map { i -> (i, i * 10) } \seq.toList)
  def s = SortedSet.fromList(seq[1..n] \seq.toList)
  def all = SortedMap.filter(m, { _, _ -> true })
  def evens = SortedMap.filter(m, { k, _ -> k % 2 == 0 })
  def doubled = SortedMap.map(m, { v -> v * 2 })
  def middle = SortedMap.range(m, 2..<n)
  def kept = SortedSet.filter(s, { x -> x % 3 != 0 })
  def setMiddle = SortedSet.range(s, 2..<n)

  def allGood = mapBalanced(all) and mapBalanced(evens) and mapBalanced(doubled) and mapBalanced(middle) and
    setBalanced(kept) and setBalanced(setMiddle) and
    SortedMap.toList(all) == SortedMap.toList(m) and
    SortedMap.keys(evens) == list.filter(SortedMap.keys(m), { k -> k % 2 == 0 }) and
    SortedMap.values(doubled) == list.map(SortedMap.values(m), { v -> v * 2 }) and
    SortedMap.keys(middle) == list.filter(SortedMap.keys(m), { k -> k >= 2 and k < n }) and
    SortedSet.toList(kept) == list.filter(SortedSet.toList(s), { x -> x % 3 != 0 }) and
    SortedSet.toList(setMiddle) == list.filter(SortedSet.toList(s), { x -> x >= 2 and x < n })

  if allGood then 1 else 0
}
"""
    use program = instantiateWasm (normalized (source + check)) []
    for n in [ 0; 1; 2; 3; 4; 7; 15; 100; 1000; 1023 ] do
        Assert.True(program.Call("checked", n) = 1, $"a result built from {n} entries")
