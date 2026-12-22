module TranspilerWasmTests.Features.Memory.MutableCollectionCore

open Xunit
open TranspilerWasmTestHelpers

// The core functions that only read, and in-place `sort`, `reverse` and `fill`, on `MList`, `MArray`, `MStack` and
// `MSlice` (#2192). The run tests run with memory checks on, so an element a function does not give up is reported.

/// An expression for a `kind` of the elements of the list `items`. A slice is taken of an array, not made from a list.
let private madeFrom (items: string) (kind: string) =
    match kind with
    | "MSlice" -> $"MArray.fromList({items}) \slice(0..)"
    | _ -> $"{kind}.fromList({items})"

/// A program that runs `body` on `xs`, a `kind` made from `[3, 1, 4, 1, 5]`, and one made from no elements.
let private readOnly (kind: string) =
    normalized $"""import nanyx/collections.mutable

@entry
def main = {{
  memory {{
    def xs = {madeFrom "[3, 1, 4, 1, 5]" kind}
    println((xs \fold(0, {{ a, x -> a * 10 + x }}), xs \find {{ x -> x > 3 }}, xs \findIndex {{ x -> x > 3 }}))
    println((xs \any {{ x -> x > 4 }}, xs \all {{ x -> x > 0 }}, xs \contains(9), xs \isEmpty))
    println(xs \selectOne {{ x -> seq {{ if x > 3 then yield x * 10 }} }})
    def empty: {kind}(int) = {madeFrom "[]" kind}
    println((empty \fold(7, {{ a, x -> a + x }}), empty \find {{ x -> true }}, empty \findIndex {{ x -> true }}))
    println((empty \any {{ x -> true }}, empty \all {{ x -> false }}, empty \contains(1), empty \isEmpty))
    println(empty \selectOne {{ x -> seq {{ yield x }} }})
  }}
}}
"""

let private readOnlyOutput =
    """(31415, #some(4), #some(2))
(true, true, false, false)
#some(40)
(7, #notFound, #notFound)
(false, true, false, true)
#notFound
"""

[<Theory>]
[<InlineData("MArray")>]
[<InlineData("MSlice")>]
[<InlineData("MList")>]
[<InlineData("MStack")>]
let ``Run - the read-only core functions read the elements in order`` (kind: string) =
    runSource (readOnly kind) |> assertPrinted readOnlyOutput

let private fruit = """["pear", "fig", "apple", "kiwi"]"""

/// A program that sorts, reverses and fills a `kind` of strings, and does each to an empty one.
let private rearranged (kind: string) =
    normalized $"""import nanyx/collections.mutable

@entry
def main = {{
  memory {{
    def xs = {madeFrom fruit kind}
    xs \sort
    println({kind}.toList(xs))
    xs \sortBy {{ x -> string.length(x) }}
    println({kind}.toList(xs))
    xs \sortWith {{ x, y -> string.compare(y, x) }}
    println({kind}.toList(xs))
    xs \reverse
    println({kind}.toList(xs))
    xs \fill("plum")
    println({kind}.toList(xs))
    def empty: {kind}(string) = {madeFrom "[]" kind}
    empty \sort
    empty \reverse
    empty \fill("plum")
    println({kind}.toList(empty))
  }}
}}
"""

[<Theory>]
[<InlineData("MArray")>]
[<InlineData("MSlice")>]
[<InlineData("MList")>]
[<InlineData("MStack")>]
let ``Run - sort, reverse and fill change the collection in place, and the sorts are stable`` (kind: string) =
    runSource (rearranged kind)
    |> assertPrinted
        """[apple, fig, kiwi, pear]
[fig, kiwi, pear, apple]
[pear, kiwi, fig, apple]
[apple, fig, kiwi, pear]
[plum, plum, plum, plum]
[]
"""

[<Fact>]
let ``Run - a stack's findIndex and sort count from the top`` () =
    let source =
        normalized """import nanyx/collections.mutable

@entry
def main = {
  memory {
    def stack = MStack.empty()
    stack \push(1)
    stack \push(3)
    stack \push(2)
    println((stack \findIndex { x -> x == 2 }, stack \findIndex { x -> x == 1 }))
    stack \sort
    println((stack \pop, stack \pop, stack \pop))
  }
}
"""
    runSource source |> assertRan "(#some(0), #some(2))\n(#some(1), #some(2), #some(3))\n"

[<Fact>]
let ``Run - sorting a mutable stack made from a list leaves the list as it was`` () =
    let source =
        normalized """import nanyx/collections.mutable

@entry
def main = {
  def xs = [3, 1, 2]
  def sorted = memory {
    def stack = MStack.fromList(xs)
    stack \sort
    stack \fill(0)
    MStack.toList(stack)
  }
  println((xs, sorted))
}
"""
    runSource source |> assertRan "([3, 1, 2], [0, 0, 0])\n"

let private searches =
    normalized """import nanyx/collections.mutable

def arrays: int -> int = { n -> memory { if MArray.fromList(list.init(n, { i -> i })) \any { x -> x < 0 } then 1 else 0 } }
def arraysBuilt: int -> int = { n -> memory { MArray.length(MArray.fromList(list.init(n, { i -> i }))) } }

def slices: int -> int = { n -> memory { if MArray.fromList(list.init(n, { i -> i })) \slice(0..) \any { x -> x < 0 } then 1 else 0 } }
def slicesBuilt: int -> int = { n -> memory { MSlice.length(MArray.fromList(list.init(n, { i -> i })) \slice(0..)) } }

def lists: int -> int = { n -> memory { if MList.fromList(list.init(n, { i -> i })) \any { x -> x < 0 } then 1 else 0 } }
def listsBuilt: int -> int = { n -> memory { MList.length(MList.fromList(list.init(n, { i -> i }))) } }

def stacks: int -> int = { n -> memory { if MStack.fromList(list.init(n, { i -> i })) \any { x -> x < 0 } then 1 else 0 } }
def stacksBuilt: int -> int = { n -> memory { MStack.length(MStack.fromList(list.init(n, { i -> i }))) } }
"""

[<Theory>]
[<InlineData("arrays")>]
[<InlineData("slices")>]
[<InlineData("lists")>]
[<InlineData("stacks")>]
let ``any reads the elements where they are, allocating nothing per element`` (kind: string) =
    use program = instantiateWasm searches []
    let extra n =
        let built, _ = allocationsOf program (kind + "Built") n
        let searched, found = allocationsOf program kind n
        Assert.Equal(0, found)
        searched - built
    Assert.Equal(extra 10, extra 1000)
