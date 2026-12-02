/// Tests from a table (#3597): a test marked `@test(#cases(rows))` takes a row, a record, and is a test for each row of
/// the list of records the attribute names or writes, each with its number and its values (`TestCases`).
module Nanyx.Compiler.Tests.Features.TestCases

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// Each of `typed`'s tests: its name, its row's number and its row's values, if it is a row.
let private rows (typed: TypedModule) =
    typed.Tests |> List.map (fun test -> test.Name, test.Row |> Option.map (fun row -> row.Number, row.Values))

[<Fact>]
let ``A test marked #cases is a test for each row of the table a def names, numbered from 1, with its values`` () =
    let typed =
        compileClean (
            """
def double: int -> int = { n -> n * 2 }

def doubles = [
  | input | expected |
  | 1     | 2        |
  | 21    | 42       |
]

@test(#cases(doubles))
def `doubles each` = { (input, expected) ->
  assert(double(input) == expected)
}

@test
def plain = { assert(true) }
"""
                .ReplaceLineEndings "\n"
        )
    Assert.Equal<(string * (int * string) option) list>(
        [ "doubles each", Some(1, "(input = 1, expected = 2)")
          "doubles each", Some(2, "(input = 21, expected = 42)")
          "plain", None ],
        rows typed)

[<Fact>]
let ``The rows of #cases can be a list of records written in the attribute`` () =
    let typed = compileClean "@test(#cases([(word = \"a\", length = 1), (word = \"bb\", length = 2)]))\ndef `measures` = { (word, length) ->\n  assert(string.length(word) == length)\n}\n"
    Assert.Equal<(string * (int * string) option) list>(
        [ "measures", Some(1, "(word = \"a\", length = 1)"); "measures", Some(2, "(word = \"bb\", length = 2)") ],
        rows typed)

[<Fact>]
let ``A test marked #cases takes its row apart by field name, in any order, and may leave fields out with ...`` () =
    let typed =
        compileClean (
            """
def table = [
  | name  | age | city     |
  | "Ann" | 30  | "London" |
]

@test(#cases(table))
def `reversed` = { (age, name, city) ->
  assert(age > 0 and name != city)
}

@test(#cases(table))
def `some` = { (age, ...) ->
  assert(age > 0)
}
"""
                .ReplaceLineEndings "\n"
        )
    Assert.Equal(2, typed.Tests.Length)

[<Fact>]
let ``#cases combines with #io and #crashes, which each row has`` () =
    let typed = compileClean "@test(#io, #cases([(n = 1), (n = 2)]), #crashes(\"small\"))\ndef `crashes` = { (n, ...) ->\n  if n < 5 then crash(\"small\") else ()\n}\n"
    Assert.Equal<(int option * bool * ExpectedCrash option) list>(
        [ Some 1, true, Some(CrashContaining "small"); Some 2, true, Some(CrashContaining "small") ],
        typed.Tests |> List.map (fun test -> test.Row |> Option.map _.Number, test.Io, test.Crashes))

[<Fact>]
let ``A row the test can't take is a type error at #cases`` () =
    let source =
        """
def table = [
  | name  | age |
  | "Ann" | 30  |
]

@test(#cases(table))
def `ages` = { (name, height) ->
  assert(height > 0)
}
"""
            .ReplaceLineEndings "\n"
    let code, message, place = onlyDiagnostic source
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "#cases(table)"), (code, place))
    Assert.Contains("height", message)

[<Fact>]
let ``A row whose values don't fit what the test does with them is a type error at #cases`` () =
    let code, _, place = onlyDiagnostic "@test(#cases([(a = \"one\")]))\ndef `adds` = { (a, ...) ->\n  assert(a + 1 == 2)\n}\n"
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "#cases([(a = \"one\")])"), (code, place))

[<Fact>]
let ``#cases takes rows written out: a def whose value isn't a list, or no def, is NYX0013 at the rows`` () =
    for rows in [ "notAList"; "missing"; "[1, 2] ++ [3]" ] do
        let code, message, place = onlyDiagnostic $"def notAList = 3\n\n@test(#cases({rows}))\ndef `x` = {{ (a, ...) -> () }}\n"
        Assert.Equal((DiagnosticCodes.UnexpectedAttributeArgument.Code, rows), (code, place))
        Assert.StartsWith("It takes the rows written out, a list of records", message)

[<Fact>]
let ``#cases with no rows is NYX0013`` () =
    let code, message, place = onlyDiagnostic "def none: list((a: int)) = []\n\n@test(#cases(none))\ndef `x` = { (a, ...) -> () }\n"
    Assert.Equal((DiagnosticCodes.UnexpectedAttributeArgument.Code, "It has no rows: the test would run for none", "none"), (code, message, place))

[<Fact>]
let ``A test marked #cases that takes no row is NYX0310`` () =
    let result = Compiler.compile "@test(#cases([(a = 1)]))\ndef `x` = {\n  assert(true)\n}\n"
    let notATest = result.Diagnostics |> List.find (fun diagnostic -> diagnostic.Code = DiagnosticCodes.NotATest.Code)
    Assert.Equal(
        "A test marked `#cases` takes one argument, a row, and gives back `()`, as `{ (input, expected) -> assert(...) }` does, but 'x' has the type () -> ()",
        notATest.Message)

[<Fact>]
let ``@test takes #cases once`` () =
    let code, _, place = onlyDiagnostic "@test(#cases([(a = 1)]), #cases([(a = 2)]))\ndef `x` = { (a, ...) -> () }\n"
    Assert.Equal((DiagnosticCodes.UnexpectedAttributeArgument.Code, "#cases([(a = 1)]), #cases([(a = 2)])"), (code, place))

[<Fact>]
let ``The def that runs a test with its rows has no type hint`` () =
    let source = "@test(#cases([(a = 1)]))\ndef `x` = { (a, ...) -> assert(a == 1) }\n"
    let result = Compiler.compile source
    Assert.Equal<string list>([ "x" ], TypeHints.topLevelTypes TypeNotation.Ascii "" result |> List.map _.Name)
