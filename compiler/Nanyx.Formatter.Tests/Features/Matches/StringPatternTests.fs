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
    formatsTo """def matches = s is "#{(id: TodoId)}" """ """def matches = s is "#{(id:TodoId)}" """

[<Fact>]
let ``A string pattern with a hole is kept when its def's layout breaks and moves it to a new indent`` () =
    formatsTo
        """def pathToTheTodoNumberOrZero
  : string, string, string, string, string, string, string -> int
  = { a, b, c, d, e, f, g ->
    match a
      | "{id:d}" -> id
      | _ -> 0
  }"""
        """def pathToTheTodoNumberOrZero: string, string, string, string, string, string, string -> int = { a, b, c, d, e, f, g ->
  match a
    | "{id:d}" -> id
    | _ -> 0
}"""

[<Fact>]
let ``A string pattern with a hole in a list pattern is kept at a narrow width`` () =
    let source =
        normalized
            """def route = { path: list(string) -> match path
  | ["todos", "{id:d}"] -> id
  | _ -> 0
}"""
    let formatted = formatCheckedWith 20 source
    Assert.Contains("""["todos", "{id:d}"]""", formatted)
    Assert.Equal(formatted, formatCheckedWith 20 formatted)
