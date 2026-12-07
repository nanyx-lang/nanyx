/// An empty list nothing gives an element type, a `list(undefined)`, is printed as any list is, through the `ToString`
/// derived for it: its element's is never called (#3948).
module TranspilerWasmTests.Features.Lists.RunEmptyList

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a list of undefined, alone and in a tuple, prints as an empty list`` () =
    let source =
        normalized """def e = []
println(e)
println("{e}")
def t = ([], 1)
println(t)
"""
    runSource source |> assertRan "[]\n[]\n([], 1)\n"
