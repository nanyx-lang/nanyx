module TranspilerWasmTests.Features.StdLib.RunDeque

open Xunit
open TranspilerWasmTestHelpers

// The immutable two-list `Deque(a)` in `nanyx/deque`.

[<Fact>]
let ``Run - a deque takes values in and out at either end`` () =
    runSource
        """
import nanyx/collections

def d = Deque[2, 3] \pushFront(1) \pushBack(4)

println("{d} {Deque.length(d)} {Deque.peekFront(d)} {Deque.peekBack(d)} {Deque.isEmpty(d)}")
println("{Deque.popFront(d)} {Deque.popBack(d)}")
"""
    |> assertRan "Deque[1, 2, 3, 4] 4 #some(1) #some(4) false\n#some(1, Deque[2, 3, 4]) #some(4, Deque[1, 2, 3])\n"

[<Fact>]
let ``Run - the empty deque has nothing to pop or peek at`` () =
    runSource
        """
import nanyx/collections

def d: Deque(string) = Deque.empty
def front =
  match Deque.popFront(d)
    | #some(_, _) -> "popped"
    | #empty -> "none"
def back =
  match Deque.popBack(d)
    | #some(_, _) -> "popped"
    | #empty -> "none"

println("{front} {back} {Deque.peekFront(d)} {Deque.peekBack(d)} {Deque.length(d)} {d}")
"""
    |> assertRan "none none #empty #empty 0 Deque[]\n"

[<Fact>]
let ``Run - a deque popped from the end it wasn't filled at moves half of its values over`` () =
    runSource
        """
import nanyx/collections

def fromBack: Deque(int), list(int) -> list(int) = { d, taken ->
  match Deque.popBack(d)
    | #some(last, rest) -> fromBack(rest, [last, ...taken])
    | #empty -> taken
}

def fromFront: Deque(int), list(int) -> list(int) = { d, taken ->
  match Deque.popFront(d)
    | #some(first, rest) -> fromFront(rest, [first, ...taken])
    | #empty -> list.reverse(taken)
}

-- Alternating ends: front, back, front, back.
def alternate: Deque(int), bool, list(int) -> list(int) = { d, atFront, taken ->
  match if atFront then Deque.popFront(d) else Deque.popBack(d)
    | #some(x, rest) -> alternate(rest, not atFront, [x, ...taken])
    | #empty -> list.reverse(taken)
}

def pushed = [1, 2, 3, 4, 5, 6] \list.fold(Deque.empty, Deque.pushBack)

println("{fromBack(Deque.fromList([1, 2, 3, 4, 5]), [])} {fromFront(pushed, [])}")
println("{alternate(pushed, true, [])} {Deque.peekFront(pushed)} {Deque.peekBack(Deque.fromList([1, 2]))}")
"""
    |> assertRan "[1, 2, 3, 4, 5] [1, 2, 3, 4, 5, 6]\n[1, 6, 2, 5, 3, 4] #some(1) #some(2)\n"

[<Fact>]
let ``Run - an old deque reads the same after a new one is made from it`` () =
    runSource
        """
import nanyx/collections

def d = Deque[1, 2]
def longer = d \pushFront(0) \pushBack(3)
def shorter =
  match Deque.popBack(d)
    | #some(_, rest) -> rest
    | #empty -> d

println("{d} {longer} {shorter}")
for longer | x -> print("{x} ")
println("")
"""
    |> assertRan "Deque[1, 2] Deque[0, 1, 2, 3] Deque[1]\n0 1 2 3 \n"

[<Fact>]
let ``Run - deques holding the same values are equal and hash alike, however they split them`` () =
    runSource
        """
import nanyx/collections

def split = Deque.empty \pushBack(2) \pushFront(1) \pushBack(3)
def whole: Deque(int) = [1, 2, 3]

println("{split == whole} {Deque.hash(split) == Deque.hash(whole)} {split == Deque[3, 2, 1]} {Deque.reduce(split, { + })}")
"""
    |> assertRan "true true false #some(6)\n"

[<Fact>]
let ``Run - a deque of 100,000 values pushed at the back gives them all out at the front`` () =
    runSource
        """
import nanyx/collections

def filled = seq[1..100000] \seq.fold(Deque.empty, Deque.pushBack)

def drained: Deque(int), int, int -> int = { d, expected, count ->
  match Deque.popFront(d)
    | #some(x, rest) -> if x == expected then drained(rest, expected + 1, count + 1) else count
    | #empty -> count
}

println("{drained(filled, 1, 0)} {Deque.length(filled)} {list.length(Deque.toList(filled))}")
"""
    |> assertRan "100000 100000 100000\n"

/// `alternate(n)` pushes `n` values at the back, then pops them from the front and the back in turn.
let private alternating =
    normalized
        """import nanyx/collections

def filled: int, int, Deque(int) -> Deque(int) = { i, n, d ->
  if i == n then d else filled(i + 1, n, d \pushBack(i))
}

def emptied: Deque(int), bool, int -> int = { d, atFront, total ->
  match if atFront then Deque.popFront(d) else Deque.popBack(d)
    | #some(x, rest) -> emptied(rest, not atFront, total + x)
    | #empty -> total
}

def alternate: int -> int = { n -> emptied(filled(0, n, Deque.empty), true, 0) }
"""

[<Fact>]
let ``Popping a deque from its two ends in turn takes work in proportion to its length`` () =
    use program = instantiateWasm alternating []
    Assert.Equal(1000 * 999 / 2, program.Call("alternate", 1000))
    let small, large = float (program.Work("alternate", 1000)), float (program.Work("alternate", 8000))
    // About 8 for eight times the values; a deque that reversed the whole of its other list at each change of end
    // gives 64.
    Assert.True(large / small < 10.0, $"1,000 values took {small} fuel, 8,000 took {large}")
