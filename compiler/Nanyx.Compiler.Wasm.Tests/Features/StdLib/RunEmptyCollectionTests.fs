module TranspilerWasmTests.Features.StdLib.RunEmptyCollection

open Xunit
open TranspilerWasmTestHelpers

// #2201: a function with nothing to give because its collection is empty gives `#empty`, on every collection.

[<Fact>]
let ``Run - the head of an empty list and of an empty seq is #empty`` () =
    runSource
        """
def none: list(int) = []
def described = { found -> found \match | #some(x) -> "{x}" | #empty -> "empty" }

println(described(list.head(none)))
println(described(seq.head(seq.fromList(none))))
println(described(list.head([4, 5])))
"""
    |> assertRan "empty\nempty\n4\n"

[<Fact>]
let ``Run - peeking at an empty Stack and popping an empty MStack give #empty`` () =
    runSource
        """
import nanyx/collections
import nanyx/collections.mutable

def s: Stack(int) = Stack.empty
def peeked =
  match Stack.peek(s)
    | #some(top) -> "{top}"
    | #empty -> "empty"

def popped = memory {
  def stack: MStack(int) = MStack.empty()
  match MStack.pop(stack)
    | #some(top) -> "{top}"
    | #empty -> "empty"
}

println("{peeked} {popped}")
"""
    |> assertRan "empty empty\n"
