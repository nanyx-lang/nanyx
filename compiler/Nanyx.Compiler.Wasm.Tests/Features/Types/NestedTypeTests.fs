module TranspilerWasmTests.Features.Types.NestedType

open Xunit
open TranspilerWasmTestHelpers

// A nested type, a recursive type that holds itself at larger type arguments, as a finger tree's `Finger(Node(a))`
// inside `Finger(a)` is, would need ever larger types, so the backend reports it as NYX0301 as soon as it meets one.
// It used to unfold the type toward its cap of 64, each step costing more than the last, and never finished (#3631).

/// The message the backend gives for the nested type `shown`.
let private nestedMessage (shown: string) =
    $"It can't compile '{shown}', a nested type, which holds itself at larger type arguments, yet"

[<Fact>]
let ``Run - a finger tree's nested type is reported at once, not unfolded without end`` () =
    let source =
        """
type Node(a) = #node2(a, a) | #node3(a, a, a)
type Digit(a) = #one(a) | #two(a, a) | #three(a, a, a) | #four(a, a, a, a)
type Finger(a) = #empty | #single(a) | #deep(Digit(a), Finger(Node(a)), Digit(a))

def pushFront: Finger(a), a -> Finger(a) = { tree, x ->
  match tree
    | #empty -> #single(x)
    | #single(y) -> #deep(#one(x), #empty, #one(y))
    | #deep(front, middle, back) ->
      match front
        | #four(b, c, d, e) -> #deep(#two(x, b), pushFront(middle, #node3(c, d, e)), back)
        | #three(b, c, d) -> #deep(#four(x, b, c, d), middle, back)
        | #two(b, c) -> #deep(#three(x, b, c), middle, back)
        | #one(b) -> #deep(#two(x, b), middle, back)
}

def depth: Finger(a), int -> int = { tree, d ->
  match tree
    | #deep(_, middle, _) -> depth(middle, d + 1)
    | _ -> d
}

println(depth(pushFront(pushFront(#empty, 1), 2), 0))
"""
    let outcome = runSource (source.ReplaceLineEndings "\n")
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains("error NYX0301", outcome.StandardError)
    Assert.Contains(nestedMessage "Finger(int)", outcome.StandardError)

[<Fact>]
let ``Run - a type that holds itself at a tuple of its argument is reported at once`` () =
    let source =
        """
type Pairs(a) = #nil | #cons(a, Pairs((a, a)))

def size: Pairs(a) -> int = {
  | #nil -> 0
  | #cons(_, rest) -> 1 + size(rest)
}

println(size(#cons(1, #cons((2, 3), #nil))))
"""
    let outcome = runSource (source.ReplaceLineEndings "\n")
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains(nestedMessage "Pairs(int)", outcome.StandardError)

[<Fact>]
let ``Run - a group of types is nested when one of them names another at a larger argument`` () =
    let source =
        """
type Outer(a) = #done | #inner(Inner(list(a)))
type Inner(a) = #wrap(a, Outer(a))

def count: Outer(int) -> int = { _ -> 0 }

println(count(#done))
"""
    let outcome = runSource (source.ReplaceLineEndings "\n")
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains("a nested type, which holds itself at larger type arguments", outcome.StandardError)

[<Fact>]
let ``Run - a type that holds itself at its arguments swapped, or at a fixed type, is not nested and runs`` () =
    runSource
        """
type Swap(a, b) = #end | #more(a, Swap(b, a))
type Fixed(a) = #stop | #then(a, Fixed(int))

def lengthOf: Swap(a, b) -> int = {
  | #end -> 0
  | #more(_, rest) -> 1 + lengthOf(rest)
}

def swapped: Swap(int, string) = #more(1, #more("two", #more(3, #end)))
def fixed: Fixed(string) = #then("a", #then(1, #then(2, #stop)))

println("{lengthOf(swapped)} {fixed}")
"""
    |> assertRan "3 #then(a, #then(1, #then(2, #stop)))\n"
