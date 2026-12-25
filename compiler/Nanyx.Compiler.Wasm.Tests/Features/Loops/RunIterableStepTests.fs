/// `Iterable` gives a cursor: `begin` gives where a walk of a collection starts, and `step` the element there and the
/// cursor after it. A function generic in `Iterable` steps any instance the library attaches, and one whose `effect`
/// is `Console` or `Memory` (see docs/src/content/deep-dives/lazy-sequences.md, #4025).
module TranspilerWasmTests.Features.Loops.RunIterableStep

open Xunit
open TranspilerWasmTestHelpers

/// `all(xs)`, the elements of `xs` as a list, stepped through its `Iterable` by a function generic in it.
let private stepping =
    """import nanyx/collections
import nanyx/collections.mutable

def all: [Iterable(c)] c -> list(elem) = { xs -> walk(xs, begin(xs), []) }

def walk: [Iterable(c)] c, cursor, list(elem) -> list(elem) = { xs, at, acc ->
  match step(xs, at)
    | #next(x, rest) -> walk(xs, rest, [x, ...acc])
    | #done -> list.reverse(acc)
}
"""

[<Fact>]
let ``Run - a generic function steps each collection of the library`` () =
    let source =
        normalized (
            stepping
            + """
println(all([1, 2]))
println(all(Array[3, 4]))
println(all(Array.slice(Array[9, 1, 2, 9], 1..<3)))
println(all(Set[5]))
println(all(Map["a" => 6]))
println(all(1..4))
println(all(Interval(start = #including(1), end = #excluding(4))))
println(all(Interval.of(false, true)))
println(all(Stack.empty \Stack.push(1) \Stack.push(2)))
println(all(Queue.empty \Queue.enqueue(1) \Queue.enqueue(2)))
println(all(Deque.fromList([1]) \Deque.pushBack(2) \Deque.pushBack(3)))
println(all(PriorityQueue[2 => "b", 1 => "a"]))
println(all(SortedMap[3 => "c", 1 => "a", 2 => "b"]))
println(all(SortedSet[3, 1, 2]))
"""
        )
    runSource source
    |> assertRan (
        "[1, 2]\n[3, 4]\n[1, 2]\n[5]\n[(a, 6)]\n[1, 2, 3, 4]\n[1, 2, 3]\n[false, true]\n[2, 1]\n[1, 2]\n[1, 2, 3]\n"
        + "[(1, a), (2, b)]\n[(1, a), (2, b), (3, c)]\n[1, 2, 3]\n"
    )

[<Fact>]
let ``Run - a generic function steps the mutable collections, whose effect is Memory`` () =
    let source =
        normalized (
            stepping
            + """
memory {
  println(all(MArray.fromList([1, 2])))
  println(all(MList.fromList([3, 4])))
  println(all(MStack.fromList([5, 6])))
  println(all(MArray.fromList([7, 8]) \slice(0..)))
}
"""
        )
    runSource source |> assertRan "[1, 2]\n[3, 4]\n[5, 6]\n[7, 8]\n"

[<Fact>]
let ``Run - a generic function steps a sequence that prints, pulling it as it steps`` () =
    let source =
        normalized (
            stepping
            + """
def noisy: [Console] () -> [Console] seq(int) = {
  seq {
    println("one")
    yield 1
    println("two")
    yield 2
  }
}

@entry
def main: [Console] () -> () = {
  println(all(noisy()))
}
"""
        )
    runSource source |> assertRan "one\ntwo\n[1, 2]\n"

[<Fact>]
let ``Run - a generic function that loops in a memory block of its own takes a sequence that prints and a mutable array`` () =
    // The block's `Memory` is not the collection's: the mutable array's is the caller's, and the sequence's `Console` is
    // required where `total` is called.
    let source =
        normalized """import nanyx/collections.mutable

def total: [Iterable(c, elem = int)] c -> int = { xs ->
  memory {
    mut sum = 0
    loop(
      xs
      { x ->
        sum := sum + x
        #continue
      }
    )
    sum
  }
}

def noisy: [Console] () -> [Console] seq(int) = {
  seq {
    println("one")
    yield 1
    yield 2
  }
}

@entry
def main: [Console] () -> () = {
  println(total(noisy()))
  memory {
    println(total(MArray.fromList([3, 4])))
  }
}
"""
    runSource source |> assertRan "one\n3\n7\n"

[<Fact>]
let ``Run - a local rec function steps the cursor of a collection its def requires Iterable of`` () =
    let source =
        normalized """def all: [Iterable(c)] c -> list(elem) = { xs ->
  rec go = { at, acc ->
    match step(xs, at)
      | #next(x, rest) -> go(rest, [x, ...acc])
      | #done -> list.reverse(acc)
  }
  go(begin(xs), [])
}

println(all(Array[1, 2]))
println(all(Set[3]))
"""
    runSource source |> assertRan "[1, 2]\n[3]\n"

[<Fact>]
let ``Stepping a list through a function generic in Iterable makes no #next for each element`` () =
    // `list.step` is known where `walk` is called with a list, so it is inlined, and case-of-case takes apart the
    // `#next(x, rest)` it gives where it is made: nothing is made for it, though its payload is a tuple.
    let source =
        normalized """def walk: [Iterable(c)] c, cursor, int -> int = { xs, at, n ->
  match step(xs, at)
    | #next(_, rest) -> walk(xs, rest, n + 1)
    | #done -> n
}

def counted: list(int) -> int = { xs -> walk(xs, list.begin(xs), 0) }

println(counted([1, 2, 3]))
"""
    let wat = transpileWat source
    let start = wat.IndexOf "(func $script/main:walk#"
    Assert.True(start >= 0, "no specialisation of walk")
    let walk = wat.Substring(start, wat.IndexOf("\n  )", start) - start)
    Assert.DoesNotContain("tag_box", walk)
    Assert.DoesNotContain("new_object", walk)
    runSource source |> assertRan "3\n"
