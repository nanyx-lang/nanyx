/// A guard of several parameters is called with the items of the tuple it tests (#3720).
module TranspilerWasmTests.Features.Matching.RunGuardPatterns

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a guard of two parameters on a match of two values`` () =
    let source =
        normalized """def compare: int, int -> string = { a, b ->
  match a, b
    | { < } -> "less than"
    | { > } -> "greater than"
    | _ -> "something else"
}

@entry
def main = {
  println(compare(1, 2))
  println(compare(3, 2))
  println(compare(2, 2))
}
"""
    runSource source |> assertRan "less than\ngreater than\nsomething else\n"

[<Fact>]
let ``Run - a guard of as many parameters as a tuple has items, and one of one parameter that takes the tuple`` () =
    let source =
        normalized """def describe: (int, string, bool) -> string = { t ->
  match t
    | { n, s, b -> b and n > string.length(s) } -> "longer: {t.1}"
    | { whole -> whole == (0, "", false) } -> "empty"
    | (_, s, _) -> "other: {s}"
}

@entry
def main = {
  println(describe((5, "abc", true)))
  println(describe((0, "", false)))
  println(describe((1, "abc", true)))
}
"""
    runSource source |> assertRan "longer: abc\nempty\nother: abc\n"
