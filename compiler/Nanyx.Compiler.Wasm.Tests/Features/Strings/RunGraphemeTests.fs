/// `Grapheme` and `string.graphemes` (`stdlib/nanyx/string.graphemes.nyx`): a grapheme compares, hashes, orders and
/// prints as its string does, and a string's graphemes are found in one walk.
module TranspilerWasmTests.Features.Strings.RunGrapheme

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a string's graphemes are what a reader takes for its characters`` () =
    let source =
        normalized
            """import nanyx/string

def shown = { (gs: list(Grapheme)) -> gs \list.map { g -> "<{g}>" } \string.concat }

println(shown("e\u{301}👍🏽🇬🇧👨‍👩‍👧!\r\n" \graphemes))
println("e\u{301}👍🏽🇬🇧👨‍👩‍👧!\r\n" \graphemes \list.length)
println("" \graphemes \list.length)
"""
    runSource source |> assertRan "<e\u0301><👍🏽><🇬🇧><👨‍👩‍👧><!><\r\n>\n6\n0\n"

[<Fact>]
let ``Run - graphemes are equal, hash and order as their strings do`` () =
    let source =
        normalized
            """import nanyx/string

def gs = "abaé🇬🇧é" \graphemes
def distinct = set.fromList(gs)

println(distinct \length)
println(gs \list.sort \list.map { g -> g \Grapheme.toString } \string.concat)
println(Grapheme.fromString("é") == Grapheme.fromString("e\u{301}"))
"""
    runSource source |> assertRan "4\naabéé🇬🇧\nfalse\n"

[<Fact>]
let ``Run - Grapheme.fromString takes exactly one grapheme`` () =
    let source =
        normalized
            """import nanyx/string

for ["x", "👍🏽", "🇬🇧", "e\u{301}", "\r\n", "", "ab", "🇬🇧🇬🇧", "\n\r"] | s ->
  match Grapheme.fromString(s)
    | #some(g) -> println("one: {g \Grapheme.chars \list.length} chars")
    | #notOneGrapheme -> println("not one")
"""
    runSource source |> assertRan "one: 1 chars\none: 2 chars\none: 2 chars\none: 2 chars\none: 2 chars\nnot one\nnot one\nnot one\nnot one\n"

[<Fact>]
let ``Run - string.graphemes works on a string of a million graphemes`` () =
    let source =
        normalized
            """println(string.repeat("é👍🏽a", 333334) \graphemes \list.length)
"""
    runSource source |> assertRan "1000002\n"
