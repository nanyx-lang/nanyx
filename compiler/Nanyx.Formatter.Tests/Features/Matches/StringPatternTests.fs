/// The formatter writes a string pattern, `"{name}: {age:d}"` (#3494), as it was written: its text with its escapes,
/// each hole's name or `_`, the type a hole reads, and its spec byte for byte.
module Nanyx.Formatter.Tests.StringPatternTests

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A string pattern is kept as it is written`` () =
    unchanged (
        normalized
            """match line
  | "{name}: {age:d}" -> name
  | "# {_} \{{(id: TodoId)}\} {n:>8.2f}" -> "comment"
  | ["todos", "{id:d}"] -> "todo"
  | #some("{year:04d}{month:02d}") -> "month"
  | _ -> "other" """
    )

[<Fact>]
let ``The type a hole reads is written with one space after its colon`` () =
    formatsTo """def ok = s is "#{(id: TodoId)}" """ """def ok = s is "#{(id:TodoId)}" """
