/// A member that is a closure over a derived definition that requires contexts, as `Iterable`'s `loop` for
/// `Interval(char)` is `Interval.loop`, which requires `Enumerable(char)`, is known where every member of those contexts is
/// known (#3639, see "Specialising on known members" in docs/src/content/deep-dives/context-calls.md): a call through it
/// is a direct call of the definition specialised on them, so `next` and `compare` are called directly and inlined.
module TranspilerWasmTests.Features.Contexts.DerivedKnownMember

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``A for over an interval of chars steps it with next and compare known`` () =
    // Of chars: a `for` over an `Interval(int)` counts with its bounds instead (#3627). The loop steps the interval with
    // `Interval.step` known, and so `next` and `compare`: nothing of `Iterable` or `Enumerable` is passed.
    let source =
        normalized """def first: char = "a"

def printed: [Console] char -> () = { last ->
  for Interval.of(first, last) | c -> println(c)
}

printed("c")
"""
    let wat = transpileWat source
    let name =
        let start = wat.IndexOf "(func $nanyx/prelude:loopStepping#"
        Assert.True(start >= 0, "no loopStepping")
        wat.Substring(start + 7, wat.IndexOf(" ", start + 6) - start - 7)
    Assert.EndsWith("$known", name)
    let loop = functionText name wat
    Assert.DoesNotContain("__ctx_Iterable", loop)
    Assert.DoesNotContain("__ctx_Enumerable", loop)
    // The one call through a closure left is the loop's body (#3519).
    Assert.Equal(1, (loop.Split "call_indirect").Length - 1)
    runSource source |> assertRan "a\nb\nc\n"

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
