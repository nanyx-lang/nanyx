module TranspilerWasmTests.Features.StdLib.RunArrayConcat

open Xunit
open TranspilerWasmTestHelpers

// `array.concat`, which joins any collection of arrays, copying each element once.

[<Fact>]
let ``Run - array.concat joins the arrays of any collection, in order`` () =
    runSource
        """
def none: list(Array(string)) = []
println(array.concat(none))
println(array.concat([Array["a"], Array[], Array["b", "c"]]))
println(array.concat(Array[Array[1], Array[2, 3]]))
println(array.concat([1..3] \map { n -> array.init(n, { _ -> "{n}" }) }))
"""
    |> assertRan "[]\n[a, b, c]\n[1, 2, 3]\n[1, 2, 2, 3, 3, 3]\n"

[<Fact>]
let ``Run - array.concat leaves the arrays it joins as they were`` () =
    runSource
        """
def first = Array["a", "b"]
def both = array.concat([first, first])
println(first, both)
"""
    |> assertRan "([a, b], [a, b, a, b])\n"
