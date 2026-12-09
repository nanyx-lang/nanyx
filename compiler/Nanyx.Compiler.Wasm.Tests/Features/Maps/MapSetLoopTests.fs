module TranspilerWasmTests.Features.Maps.MapSetLoop

open Xunit
open TranspilerWasmTestHelpers

// `map.loop` and `set.loop`, which make a map and a set `Iterable`, and `map.toSeq` and `set.toSeq`, walk the store
// where it is, rather than a list of it (#3522).

/// A program whose functions build a map and a set of `n` keys, and walk them with `map.loop` and `set.loop`: to the
/// end, or stopping at the first entry.
let private looping =
    normalized """def built: int -> map(int, int) = { n -> seq[0..n - 1] \seq.fold(map.empty, { m, k -> map.insert(m, k, k) }) }

def builtSet: int -> set(int) = { n -> seq[0..n - 1] \seq.fold(set.empty, { s, k -> set.insert(s, k) }) }

def summed: map(int, int) -> int = { m ->
  memory {
    mut sum = 0
    def _ = map.loop(m, { _, v ->
      sum := sum + v
      #continue
    })
    sum
  }
}

def summedSet: set(int) -> int = { s ->
  memory {
    mut sum = 0
    def _ = set.loop(s, { x ->
      sum := sum + x
      #continue
    })
    sum
  }
}

def first: map(int, int) -> int = { m ->
  match map.loop(m, { k, _ -> #found(k) })
    | #found(k) -> k + 1
    | #done -> 0
}

def firstOfSet: set(int) -> int = { s ->
  match set.loop(s, { x -> #found(x) })
    | #found(x) -> x + 1
    | #done -> 0
}

def once: int -> int = { n -> summed(built(n)) }

def twice: int -> int = { n ->
  def m = built(n)
  summed(m) + summed(m)
}

def setOnce: int -> int = { n -> summedSet(builtSet(n)) }

def setTwice: int -> int = { n ->
  def s = builtSet(n)
  summedSet(s) + summedSet(s)
}

def small = built(100)

def large = built(10000)

def smallSet = builtSet(100)

def largeSet = builtSet(10000)

def firstOfSmall: int -> int = { _ -> first(small) }

def firstOfLarge: int -> int = { _ -> first(large) }

def allOfLarge: int -> int = { _ -> summed(large) }

def firstOfSmallSet: int -> int = { _ -> firstOfSet(smallSet) }

def firstOfLargeSet: int -> int = { _ -> firstOfSet(largeSet) }

def allOfLargeSet: int -> int = { _ -> summedSet(largeSet) }
"""

[<Fact>]
let ``map.loop and set.loop allocate nothing for an element, however many there are`` () =
    use program = instantiateWasm looping []
    let extraPass (once: string) (twice: string) (n: int) =
        let one, sum = allocationsOf program once n
        let two, doubled = allocationsOf program twice n
        Assert.Equal(2 * sum, doubled)
        two - one
    // An extra pass makes the same few blocks, its memory block's and its lambda's, whatever the size.
    for once, twice in [ "once", "twice"; "setOnce", "setTwice" ] do
        let small = extraPass once twice 100
        Assert.Equal(small, extraPass once twice 10000)
        Assert.InRange(small, 0, 4)

[<Fact>]
let ``map.loop and set.loop stop walking at the first element whose callback stops`` () =
    use program = instantiateWasm looping []
    // The first calls build the top-level maps and sets, which are worked out when first used.
    for name in [ "firstOfSmall"; "firstOfLarge"; "allOfLarge"; "firstOfSmallSet"; "firstOfLargeSet"; "allOfLargeSet" ] do
        program.Call(name, 0) |> ignore
    for small, large, all in [ "firstOfSmall", "firstOfLarge", "allOfLarge"; "firstOfSmallSet", "firstOfLargeSet", "allOfLargeSet" ] do
        let small, large, all = float (program.Work(small, 0)), float (program.Work(large, 0)), float (program.Work(all, 0))
        // Stopping at the first element walks down to it, a few nodes deeper in a larger map, and no further.
        Assert.True(large < 2.0 * small, $"{large:N0} fuel to the first of 10,000 elements, against {small:N0} of 100")
        Assert.True(large * 100.0 < all, $"{large:N0} fuel to the first of 10,000 elements, against {all:N0} for all of them")

[<Fact>]
let ``map.loop, set.loop and toSeq give the elements in the order toList does`` () =
    """def m = seq[0..2000] \seq.map { i -> (i * 7919 % 4093, i) } \seq.toList \map.fromList
def s = set.fromList(seq[0..2000] \seq.map { i -> i * 31 % 1999 } \seq.toList)
def deep = seq[0..40] \seq.map { i -> (i * 32 * 32 * 32, i) } \seq.toList \map.fromList

def looped: map(int, int) -> list(int) = { m ->
  memory {
    mut keys = []
    def _ = map.loop(m, { k, _ ->
      keys := [k, ...keys]
      #continue
    })
    list.reverse(keys)
  }
}

def loopedSet: set(int) -> list(int) = { s ->
  memory {
    mut xs = []
    def _ = set.loop(s, { x ->
      xs := [x, ...xs]
      #continue
    })
    list.reverse(xs)
  }
}

println(looped(m) == map.keys(m))
println(looped(deep) == map.keys(deep))
println(loopedSet(s) == set.toList(s))
println(map.toSeq(m) \seq.toList == map.toList(m))
println(map.toSeq(deep) \seq.toList == map.toList(deep))
println(set.toSeq(s) \seq.toList == set.toList(s))
println(map.toSeq(map.empty) \seq.toList \list.length)
println(set.toSeq(s) \seq.take(3) \seq.toList == set.toList(s) \list.take(3))
"""
    |> normalized
    |> runSource
    |> assertRan "true\ntrue\ntrue\ntrue\ntrue\ntrue\n0\ntrue\n"
