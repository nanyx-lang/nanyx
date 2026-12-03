/// A `for` loop walks anything `Iterable`: a type that attaches `loop`, an array, a slice, a stack, a mutable array,
/// and a value of a type a signature requires `Iterable` of (see
/// docs/src/content/deep-dives/lazy-sequences.md).
module TranspilerWasmTests.Features.Loops.RunIterableLoop

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a for loop walks a user's type that attaches loop`` () =
    let source =
        normalized """type Bag = (items: list(string))

def Bag.loop: [k] Bag, ([k] string -> #continue | r) -> #done | r = { b, f -> list.loop(b.items, f) }

for Bag(items = ["a", "b"]) | x -> println(x)
"""
    runSource source |> assertRan "a\nb\n"

[<Fact>]
let ``Run - a for loop walks an array, a slice, a stack and a mutable array`` () =
    let source =
        normalized """import nanyx/collections
import nanyx/collections
import nanyx/collections.mutable

for Array[1, 2] | x -> println("array {x}")
for Array.slice(Array[3, 4, 5], 1..<3) | x -> println("slice {x}")
for Stack[6, 7] | x -> println("stack {x}")
memory {
  def m = MArray[8, 9]
  for m | x -> println("marray {x}")
}
"""
    runSource source |> assertRan "array 1\narray 2\nslice 4\nslice 5\nstack 6\nstack 7\nmarray 8\nmarray 9\n"

[<Fact>]
let ``Run - a for loop walks a value of a type its function requires Iterable of`` () =
    let source =
        normalized """import nanyx/collections

type Bag = (items: list(string))

def Bag.loop: [k] Bag, ([k] string -> #continue | r) -> #done | r = { b, f -> list.loop(b.items, f) }

def shout: [Console, Iterable(c, elem = string)] c -> () = { words -> for words | w -> println(w ++ "!") }

def each: [Console, Iterable(c), ToString(elem)] c -> () = { xs -> for xs | x -> println("each {x}") }

shout(Bag(items = ["a", "b"]))
shout(["c"])
each(Stack[1, 2])
each(Array["x"])
"""
    runSource source |> assertRan "a!\nb!\nc!\neach 1\neach 2\neach x\n"

[<Fact>]
let ``Run - a function whose signature names elem walks what it is called with`` () =
    let source =
        normalized """def each: [Iterable(c, elem = a), k] c, ([k] a -> b) -> () = { xs, f -> for xs | x -> f(x) }

def shown: [Iterable(c, elem = a), ToString(a), Console] c -> () = { xs -> for xs | x -> println("shown {x}") }

each([1, 2], { x -> println("each {x}") })
each(set.fromList([3]), { x -> println("each {x}") })
shown(["a"])
"""
    runSource source |> assertRan "each 1\neach 2\neach 3\nshown a\n"

[<Fact>]
let ``Run - an unannotated def that loops over its parameter walks a list, a seq, a map, a set and a user's type`` () =
    let source =
        normalized """type Bag(a) = protected (items: list(a))

def Bag.loop: [k] Bag(a), ([k] a -> #continue | r) -> #done | r = { b, f -> list.loop(b.items, f) }

def walk = { items -> for items | item -> println("{item}") }

def iter = { xs, f -> for xs | x -> f(x) }

walk([1, 2])
walk(seq.fromList([3]))
walk(["k" => 4])
walk(set.fromList([5]))
walk(Bag(items = ["bag"]))
iter([6], { x -> println("iter {x}") })
iter(Bag(items = [7]), { x -> println("iter {x + 1}") })
"""
    runSource source |> assertRan "1\n2\n3\n(k, 4)\n5\nbag\niter 6\niter 8\n"

[<Fact>]
let ``A loop over a list walks the list, and one over a type nothing settles reads it through Iterable`` () =
    let direct =
        normalized """def show: [Console] list(int) -> () = { xs -> for xs | x -> println(x) }

def showAll = { xs: list(int) -> for xs | x -> println(x) }

show([1])
showAll([2])
"""
    Assert.DoesNotContain("__toSeq", transpileWatNotInlined direct)
    let throughIterable =
        normalized """def walk = { xs -> for xs | x -> println(x) }

walk([1])
"""
    Assert.Contains("__toSeq", transpileWatNotInlined throughIterable)

[<Fact>]
let ``Run - a function over Iterable runs at a generic type whose loop fixes elem`` () =
    let source =
        normalized """type Bag(a) = protected (items: list(a))

def Bag.loop: [k] Bag(a), ([k] a -> #continue | r) -> #done | r = { b, f -> list.loop(b.items, f) }

def count: [Iterable(c)] c -> int = { xs -> list.length(list.fromIterable(xs)) }

def total: [Iterable(c, elem = int)] c -> int = { xs -> list.fold(list.fromIterable(xs), 0, { n, x -> n + x }) }

println(count(Bag(items = ["a", "b", "c"])))
println(count([1, 2]))
println(total(Bag(items = [4, 5])))
println(total([6]))
"""
    runSource source |> assertRan "3\n2\n9\n6\n"


[<Fact>]
let ``Run - loop walks each collection in order, and stops at the first tag that isn't #continue`` () =
    let source =
        normalized """import nanyx/collections
import nanyx/collections.mutable

def firstOver: [Iterable(c, elem = int)] c, int -> #some(int) | #notFound = { xs, n ->
  match loop(xs, { x -> if x > n then #found(x) else #continue })
    | #found(x) -> #some(x)
    | #done -> #notFound
}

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

println(firstOver([1, 5, 9], 3))
println(firstOver(Array[1, 7], 3))
println(firstOver(seq.fromList([4]), 3))
println(firstOver(set.fromList([1, 2]), 3))
println(firstOver(Stack[9, 1], 3))
println(firstOver(Queue[1, 6], 3))
println(firstOver(Array.slice(Array[9, 1, 8], 1..<3), 3))
println(total([1, 2]) + total(Array[3]) + total(set.fromList([4])) + total(seq.fromList([5])))
memory {
  println(total(MArray[6, 7]))
}
"""
    runSource source |> assertRan "#some(5)\n#some(7)\n#some(4)\n#notFound\n#some(9)\n#some(6)\n#some(8)\n15\n13\n"