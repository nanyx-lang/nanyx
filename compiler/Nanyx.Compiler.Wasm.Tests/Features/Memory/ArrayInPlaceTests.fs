module TranspilerWasmTests.Features.Memory.ArrayInPlace

open Xunit
open TranspilerWasmTestHelpers

// `array.map`, `filter`, `reverse` and the sorts write into the array's own block when nothing else refers to it, and
// copy it first when something does (#2188; "Functional but in place" in the memory management page). The tests count
// the blocks the allocator hands out, with memory checks on, which also report an element given up twice or never.

let private program =
    normalized
        """def made: int -> int = { n ->
  def xs = array.init(n, { i -> (i * 37) % 101 })
  array.length(xs)
}

def mapped: int -> int = { n ->
  def xs = array.init(n, { i -> (i * 37) % 101 })
  array.fold(array.map(xs, { x -> x * 2 }), 0, { total, x -> total + x })
}

def filtered: int -> int = { n ->
  def xs = array.init(n, { i -> (i * 37) % 101 })
  array.fold(array.filter(xs, { x -> x % 2 == 0 }), 0, { total, x -> total + x })
}

def reversed: int -> int = { n ->
  def xs = array.init(n, { i -> i })
  array.fold(array.reverse(xs), 0, { total, x -> total * 3 % 1000003 + x })
}

def sorted: int -> int = { n ->
  def xs = array.init(n, { i -> (i * 37) % 101 })
  array.fold(array.sort(xs), 0, { total, x -> total * 3 % 1000003 + x })
}

def sortedList: int -> int = { n ->
  def xs = list.init(n, { i -> (i * 37) % 101 })
  list.fold(list.sort(xs), 0, { total, x -> total * 3 % 1000003 + x })
}

def mappedShared: int -> int = { n ->
  def xs = array.init(n, { i -> i })
  def ys = array.map(xs, { x -> x + 1000 })
  array.fold(ys, 0, { total, x -> total + x }) - array.fold(xs, 0, { total, x -> total + x })
}

def strings: int -> int = { n ->
  def xs = array.init(n, { i -> "string number {i}" })
  array.length(array.map(xs, { s -> s ++ "!" }))
}
"""

[<Theory>]
[<InlineData("mapped")>]
[<InlineData("filtered")>]
[<InlineData("reversed")>]
[<InlineData("sorted")>]
let ``An array nothing else refers to is written in place, with no second block`` (name: string) =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    let allocations, _ = allocationsOf program name 1000
    // The array of 1,000 ints takes 8,004 bytes: a second would take as many again.
    Assert.True(program.PeakLiveBytes < 10000, $"{name} held {program.PeakLiveBytes} bytes at once")
    // The array, and the closures given to `init` and to the function. A sort, in a build that inlines nothing, as this
    // one is, also makes small blocks that it gives up at once, as it passes the order down its calls.
    if name <> "sorted" then Assert.InRange(allocations, 1, 4)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``Each operation in place gives what it gives on a new array`` () =
    use program = instantiateWasm program []
    let doubled = List.init 1000 (fun i -> 2 * ((i * 37) % 101)) |> List.sum
    let evens = List.init 1000 (fun i -> (i * 37) % 101) |> List.filter (fun x -> x % 2 = 0) |> List.sum
    let folded (xs: int list) = xs |> List.fold (fun total x -> int ((int64 total * 3L) % 1000003L) + x) 0
    Assert.Equal(doubled, program.Call("mapped", 1000))
    Assert.Equal(evens, program.Call("filtered", 1000))
    Assert.Equal(folded (List.init 1000 id |> List.rev), program.Call("reversed", 1000))
    Assert.Equal(program.Call("sortedList", 1000), program.Call("sorted", 1000))

[<Fact>]
let ``An array used again after it is mapped keeps its elements, and the map is a copy`` () =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    let result = program.Call("mappedShared", 1000)
    // Had the map written over `xs`, the two would add up the same.
    Assert.Equal(1000 * 1000, result)
    // Both arrays, of 8,004 bytes each, are held at once.
    Assert.True(program.PeakLiveBytes > 16000, $"the map held {program.PeakLiveBytes} bytes at once")
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``Mapping an array of strings in place gives up each string it replaces`` () =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    Assert.Equal(200, program.Call("strings", 200))
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``Run - each operation on an array something else refers to leaves it as it was`` () =
    let source =
        normalized
            """@entry
def main = {
  def xs = array.fromList(["d", "b", "a", "c", "b"])
  def mapped = array.map(xs, { s -> s ++ s })
  def lengths = array.map(xs, { s -> string.length(s) })
  def kept = array.filter(xs, { s -> s != "b" })
  def reversed = array.reverse(xs)
  def sorted = array.sort(xs)
  println((xs, mapped, lengths, kept, reversed, sorted))
}
"""
    runSource source
    |> assertRan "([d, b, a, c, b], [dd, bb, aa, cc, bb], [1, 1, 1, 1, 1], [d, a, c], [b, c, a, b, d], [a, b, b, c, d])\n"

[<Fact>]
let ``Run - an exclusive array of strings is filtered, reversed and sorted in place`` () =
    let source =
        normalized
            """def words: int -> array(string) = { n -> array.init(n, { i -> "w{(i * 7) % n}" }) }

@entry
def main = {
  println(array.filter(words(6), { s -> s != "w2" }))
  println(array.reverse(words(5)))
  println(array.sort(words(12)))
  println(array.map(words(3), { s -> s ++ "!" }))
}
"""
    runSource source
    |> assertRan "[w0, w1, w3, w4, w5]\n[w3, w1, w4, w2, w0]\n[w0, w1, w10, w11, w2, w3, w4, w5, w6, w7, w8, w9]\n[w0!, w1!, w2!]\n"

// The in-place sort merges runs of 20 sorted by insertion, so lengths around 20 and its multiples cross each of its
// cases: one run, a pair with a short second run, and runs that merge by rotation.

[<Theory>]
[<InlineData(0)>]
[<InlineData(1)>]
[<InlineData(2)>]
[<InlineData(19)>]
[<InlineData(20)>]
[<InlineData(21)>]
[<InlineData(41)>]
[<InlineData(100)>]
[<InlineData(1000)>]
let ``Run - an array sorted in place is in order, and stable`` (length: int) =
    let source =
        normalized
            ("""@entry
def main = {
  def pairs = array.init(LENGTH, { i -> (key = (i * 7919) % 13, at = i) })
  def sorted = array.sortBy(pairs, { p -> p.key })
  def expected = list.sortBy(array.toList(pairs), { p -> p.key })
  println(array.toList(sorted) == expected)
}
"""
                .Replace("LENGTH", string length))
    runSource source |> assertRan "true\n"
