/// A tag whose payload is a constant, `#some(0)` or `#error("not found")`, is a static cell in the data segment, never
/// allocated or freed (see "Static data" in docs/src/content/deep-dives/memory-management.md and `StaticTags`).
module TranspilerWasmTests.Features.Tags.StaticTag

open Xunit
open TranspilerWasmTestHelpers

/// `kept(n)` keeps `n` results of `find`, which calls itself so that it is not inlined, in a list, and counts the
/// errors among them. `keptNone(n)` keeps as many `#none`s.
let private keeping =
    normalized """def find: int -> #some(int) | #error(string) = { n ->
  if n < 0 then find(0 - n) else if n % 2 == 0 then #some(0) else #error("not found")
}

def keptFrom: int, list(#some(int) | #error(string)) -> list(#some(int) | #error(string)) = { n, acc ->
  if n == 0 then acc else keptFrom(n - 1, [ find(n), ...acc ])
}

def kept: int -> int = { n ->
  keptFrom(n, []) \list.filter({ r -> r == #error("not found") }) \list.length
}

def noneFrom: int, list(#some(int) | #none) -> list(#some(int) | #none) = { n, acc ->
  if n == 0 then acc else noneFrom(n - 1, [ #none, ...acc ])
}

def keptNone: int -> int = { n -> noneFrom(n, []) \list.length }
"""

[<Fact>]
let ``A tag with a constant payload that is kept allocates no more than a tag without a payload`` () =
    use program = instantiateWasm keeping []
    let liveBefore = program.LiveBlocks
    let keptAllocations, count = allocationsOf program "kept" 1000
    let noneAllocations, length = allocationsOf program "keptNone" 1000
    Assert.Equal(500, count)
    Assert.Equal(1000, length)
    // The list's cells, which the filter reuses, and nothing for the tags.
    Assert.Equal(noneAllocations, keptAllocations)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Fact>]
let ``A function that gives tags with constant payloads makes no cell`` () =
    let find = functionText "find" (transpileWatNotInlined keeping)
    Assert.DoesNotContain("tag_box", find)

[<Fact>]
let ``Run - a static tag is matched, compared and printed as one made at run time is`` () =
    let source =
        normalized """def find: int -> #some(int) | #error(string) = { n -> if n > 0 then #some(n) else #error("not found") }

def kind: int -> #error(#notFound) | #some(bool) = { n -> if n > 0 then #some(true) else #error(#notFound) }

println(find(0))
println(find(0) == #error("not found"))
println(find(1) == #some(1))
println(kind(1))
println(kind(0))
println([ find(0), #some(0), find(3) ])
match find(0)
  | #error(e) -> println("error: {e}")
  | #some(n) -> println(n)
"""
    runSource source
    |> assertRan "#error(not found)\ntrue\ntrue\n#some(true)\n#error(#notFound)\n[#error(not found), #some(0), #some(3)]\nerror: not found\n"
