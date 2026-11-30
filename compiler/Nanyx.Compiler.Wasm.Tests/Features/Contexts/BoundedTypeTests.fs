/// A bounded type's bound is implied where it is named at a type variable, so a call passes its instance (#3342).
module TranspilerWasmTests.Features.Contexts.BoundedTypes

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a function that names a bounded type uses its bound's members, at each type it is called at`` () =
    let source =
        """
type [Num(a)] Length(a) = (base: a)

type Span(a) = (start: Length(a), end: Length(a))

def total: Length(a), list(Length(a)) -> Length(a) = { first, ls ->
  Length(base = ls \fold(first.base, { acc, l -> acc + l.base }))
}

def width: Span(a) -> a = { s -> s.end.base - s.start.base }

println(total(Length(base = 1), [ Length(base = 2) ]).base)
println(total(Length(base = 1.5), [ Length(base = 2.0) ]).base)
println(width(Span(start = Length(base = 2), end = Length(base = 7))))
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "3\n3.5\n5\n"
