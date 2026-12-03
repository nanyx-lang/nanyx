/// A member that is a closure over a derived definition that requires contexts, as `Iterable`'s `loop` for
/// `Interval(int)` is `Interval.loop`, which requires `Enumerable(int)`, is known where every member of those contexts is
/// known (#3639, see "Specialising on known members" in docs/src/content/deep-dives/context-calls.md): a call through it
/// is a direct call of the definition specialised on them, so `next` and `compare` are called directly and inlined.
module TranspilerWasmTests.Features.Contexts.DerivedKnownMember

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``A for over an interval of ints counts with next and compare known, and makes no tag for next`` () =
    let source =
        normalized """def printed: [Console] int -> () = { n ->
  for Interval.of(1, n) | i -> println(i)
}

printed(3)
"""
    let wat = transpileWat source
    let loop = functionText "prelude_loopCountedFrom__int__tags___known" wat
    Assert.DoesNotContain("__ctx_", loop)
    Assert.DoesNotContain("tag_box", loop)
    // The one call through a closure left is the loop's body (#3519).
    Assert.Equal(1, (loop.Split "call_indirect").Length - 1)
    Assert.DoesNotContain("(func $prelude_loopCountedFrom__int__tags_ ", wat)
    runSource source |> assertRan "1\n2\n3\n"

[<Fact>]
let ``A function generic in Iterable, called with an interval, loops through it with its members known`` () =
    let source =
        normalized """def reaches: [Iterable(c), Eq(elem)] c, elem -> bool = { xs, target ->
  match loop(xs, { x -> if x == target then #reached else #continue })
    | #reached -> true
    | #done -> false
}

def first: char = "a"
def last: char = "e"
def middle: char = "c"

println(reaches(Interval.of(1, 10), 7))
println(reaches(Interval.of(1, 10), 11))
println(reaches(Interval.of(first, last), middle))
"""
    let wat = transpileWat source
    Assert.DoesNotContain("__ctx_Enumerable", wat)
    runSource source |> assertRan "true\nfalse\ntrue\n"
