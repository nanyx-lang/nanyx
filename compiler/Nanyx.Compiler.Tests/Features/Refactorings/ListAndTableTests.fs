module Nanyx.Compiler.Tests.Features.Refactorings.ListAndTable

open Xunit
open NyxCompiler
open NyxCompiler.Refactorings
open Nanyx.Formatter
open Nanyx.Compiler.Tests.TestSupport

// Convert a list of records to a table literal and back.

/// The offers at `$$` in `marked`, and the source without the mark.
let private offersAt (marked: string) =
    let source, offset = unmarked marked
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty, sprintf "%A" result.Diagnostics)
    source, ListAndTable.at Formatter.Options.defaults "" source result offset Compiler.compile |> List.map Offer.decided

/// The text after the offer at the mark, checked to compile and be formatted.
let private rewritten (marked: string) =
    match offersAt marked with
    | source, [ Available refactoring ] -> refactoredText source refactoring
    | _, offers -> failwithf "expected one offer, got %A" offers

/// Why the offer at the mark is refused.
let private refusal (marked: string) =
    match offersAt marked with
    | _, [ Refused(_, _, reason) ] -> reason
    | _, offers -> failwithf "expected one refusal, got %A" offers

let private table =
    """def people =
  [
    | name     | age |
    | "Alex"   | 22  |
    | "Taylor" | 30  |
  ]
"""

// The formatter keeps a def's value on the line after `=` where it was written there, and on the same line otherwise.
let private list =
    """def people =
  [(name = "Alex", age = 22), (name = "Taylor", age = 30)]
"""

[<Fact>]
let ``A list of records naming the same fields becomes a table, its columns lined up`` () =
    Assert.Equal(normalized table, rewritten (list.Replace("age = 30", "$$age = 30")))

[<Fact>]
let ``A table becomes the list of records it stands for`` () =
    Assert.Equal(normalized list, rewritten (table.Replace("\"Taylor\"", "$$\"Taylor\"")))

[<Fact>]
let ``A list whose items are not all records has nothing to convert`` () =
    Assert.Empty(snd (offersAt """def xs = [1, $$2, 3]
"""))

[<Fact>]
let ``Records naming other fields, or the same in another order, are refused`` () =
    Assert.Equal(
        "The records don't name the same fields in the same order",
        refusal """def people = [(name = "Alex", age = 22), (age = 30, $$name = "Taylor")]
""")

[<Fact>]
let ``A value written over more than one line is refused, as a cell is one line`` () =
    Assert.Contains(
        "more than one line",
        refusal
            """def rows = [
  (name = "a", run = { x ->
    x + 1
  })
  ($$name = "b", run = { x -> x })
]
""")

[<Fact>]
let ``A comment among the items is refused, as a table has no line for it`` () =
    Assert.Equal(
        "A comment among the items has no line to go on",
        refusal
            """def people = [
  -- The first
  (name = "Alex", age = 22)
  ($$name = "Taylor", age = 30)
]
""")
