module TranspilerWasmTests.Features.StdLib.RunPriorityQueue

open Xunit
open TranspilerWasmTestHelpers

// The immutable pairing heap `PriorityQueue(p, v)` in `nanyx/priorityqueue`.

[<Fact>]
let ``Run - a priority queue gives its values out smallest priority first`` () =
    runSource
        """
import nanyx/collections

def drain: PriorityQueue(int, string), list(string) -> list(string) = { q, taken ->
  match PriorityQueue.pop(q)
    | #some(_, value, rest) -> drain(rest, [value, ...taken])
    | #empty -> list.reverse(taken)
}

def q = PriorityQueue.empty \push(3, "c") \push(1, "a") \push(4, "d") \push(2, "b")

println("{drain(q, [])} {PriorityQueue.peek(q)} {PriorityQueue.length(q)} {PriorityQueue.isEmpty(q)}")
println(PriorityQueue.toString(q))
"""
    |> assertRan "[a, b, c, d] #some(1, a) 4 false\nPriorityQueue[1 => a, 2 => b, 3 => c, 4 => d]\n"

[<Fact>]
let ``Run - the empty priority queue has nothing to pop or peek at`` () =
    runSource
        """
import nanyx/collections

def q: PriorityQueue(int, string) = PriorityQueue.empty
def taken =
  match PriorityQueue.pop(q)
    | #some(_, _, _) -> "popped"
    | #empty -> "none"

println("{taken} {PriorityQueue.peek(q)} {PriorityQueue.isEmpty(q)} {PriorityQueue.length(q)}")
println(PriorityQueue.toString(q))
"""
    |> assertRan "none #empty true 0\nPriorityQueue[=>]\n"

[<Fact>]
let ``Run - a priority queue literal, fromList, merge and a for loop`` () =
    runSource
        """
import nanyx/collections

def a = PriorityQueue[5 => "e", 1 => "a", 3 => "c"]
def b: PriorityQueue(int, string) = PriorityQueue.fromList([(4, "d"), (2, "b")])
def both = PriorityQueue.merge(a, b)

for both | priority, value -> println("{priority} {value}")
println("{PriorityQueue.length(both)} {PriorityQueue.toList(b)}")
"""
    |> assertRan "1 a\n2 b\n3 c\n4 d\n5 e\n5 [(2, b), (4, d)]\n"

[<Fact>]
let ``Run - an old priority queue reads the same after a new one is made from it`` () =
    runSource
        """
import nanyx/collections

def q = PriorityQueue[2 => "b", 1 => "a"]
def more = q \push(0, "z")
def fewer =
  match PriorityQueue.pop(q)
    | #some(_, _, rest) -> rest
    | #empty -> q

println("{q} {more} {fewer}")
"""
    |> assertRan "PriorityQueue[1 => a, 2 => b] PriorityQueue[0 => z, 1 => a, 2 => b] PriorityQueue[2 => b]\n"

[<Fact>]
let ``Run - priority queues holding the same entries are equal and hash alike, whatever order equal priorities are in`` () =
    runSource
        """
import nanyx/collections

def p = PriorityQueue.empty \push(1, "x") \push(2, "b") \push(1, "y")
def q = PriorityQueue.empty \push(2, "b") \push(1, "y") \push(1, "x")
def r = PriorityQueue.empty \push(1, "x") \push(2, "b") \push(1, "z")

println("{p == q} {PriorityQueue.hash(p) == PriorityQueue.hash(q)} {p == r} {p != r}")
println("{p == PriorityQueue.empty \push(1, "x") \push(2, "b")}")
"""
    |> assertRan "true true false true\nfalse\n"

[<Fact>]
let ``Run - a priority queue finds shortest paths, as Dijkstra's algorithm uses it`` () =
    runSource
        """
import nanyx/collections

def edges: Map(string, list((string, int))) = [
  "a" => [("b", 7), ("c", 2)]
  "b" => [("d", 1)]
  "c" => [("b", 3), ("d", 8)]
  "d" => []
]

def settle
  : PriorityQueue(int, string), Map(string, int) -> Map(string, int)
  = { frontier, done ->
    match PriorityQueue.pop(frontier)
      | #empty -> done
      | #some(distance, place, rest) -> if Map.containsKey(done, place)
        then settle(rest, done)
        else
          def next = list.fold(
            Map.at(edges, place) ?? []
            rest
            { q, edge -> q \push(distance + edge.1, edge.0) }
          )

          settle(next, Map.insert(done, place, distance))
  }

def distances = settle(PriorityQueue[0 => "a"], Map.empty)

println("{distances("b")} {distances("c")} {distances("d")}")
"""
    |> assertRan "#some(5) #some(2) #some(6)\n"

[<Fact>]
let ``Run - a priority queue of 100,000 entries pushed in either order pops them all in order`` () =
    runSource
        """
import nanyx/collections

-- Pushed smallest last, each new entry is the root above the rest, a chain 100,000 deep; pushed
-- smallest first, the root has 99,999 children, which the first pop merges.
def build: int, int, PriorityQueue(int, int) -> PriorityQueue(int, int) = { i, step, q ->
  if i == 100000 then q else build(i + 1, step, q \push(if step > 0 then i else 100000 - i, i))
}

def check: PriorityQueue(int, int), int, int -> #ok(int) | #wrong(int) = { q, last, count ->
  match PriorityQueue.pop(q)
    | #empty -> #ok(count)
    | #some(priority, _, rest) -> if priority < last
      then #wrong(count)
      else check(rest, priority, count + 1)
}

println(check(build(0, 1, PriorityQueue.empty), 0, 0))
println(check(build(0, -1, PriorityQueue.empty), 0, 0))
println(PriorityQueue.toList(build(0, -1, PriorityQueue.empty)) \list.length)
"""
    |> assertRan "#ok(100000)\n#ok(100000)\n100000\n"

/// `drain(n)` pushes `n` entries in a scattered order, then pops them all.
let private draining =
    normalized
        """import nanyx/collections

def filled: int, int, PriorityQueue(int, int) -> PriorityQueue(int, int) = { i, n, q ->
  if i == n then q else filled(i + 1, n, q \push((i * 7919) % n, i))
}

def emptied: PriorityQueue(int, int), int -> int = { q, total ->
  match PriorityQueue.pop(q)
    | #empty -> total
    | #some(priority, _, rest) -> emptied(rest, total + priority)
}

def drain: int -> int = { n -> emptied(filled(0, n, PriorityQueue.empty), 0) }
"""

[<Fact>]
let ``Popping every entry of a priority queue takes work that grows with the size times its log`` () =
    use program = instantiateWasm draining []
    Assert.Equal(1000 * 999 / 2, program.Call("drain", 1000))
    let small, large = float (program.Work("drain", 1000)), float (program.Work("drain", 8000))
    // n log n gives a ratio of about 10.4 for eight times the entries; a pop that walked every root's children in
    // one pass, or a queue kept as a sorted list, gives 64.
    Assert.True(large / small < 14.0, $"draining 1,000 entries took {small} fuel, 8,000 took {large}")
