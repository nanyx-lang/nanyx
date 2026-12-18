/// A measured value's type description (#3836): for now, its storage's, `#int` or `#float`, holding its number of default
/// storage units, so that what walks a type's description, as the browser host's carrying of a model does, reads and
/// writes it as that number (see `CoreIrLowerTypeMatch.tagOf`).
module TranspilerWasmTests.Features.Units.RunMeasuredDescription

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a measured field is described as its storage, holding its number of default storage units`` () =
    let source =
        """dimension Distance(float)

@baseUnit unit px: Distance

type Step = (took: Time(int), at: Distance)

def describe: a, Type(a) -> string = { value, t ->
  match t
    | #int -> "int {value}"
    | #float -> "float {value}"
    | #record(r) -> r.name ++ "(" ++ (r.fields \list.map { f -> f.name ++ " = " ++ describe(f.get(value), f.type) } \string.join(", ")) ++ ")"
    | else -> "?"
}

println(describe(Step(took = 1500ms, at = 0.25px), type Step))
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "Step(took = int 1500000000, at = float 0.25)\n"
