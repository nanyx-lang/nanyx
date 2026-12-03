/// Triple-quoted strings, `"""` and `'''` (see `StringPieces`): their texts, their holes, and the mistakes in them.
module Nanyx.Compiler.Tests.Features.Strings.TripleQuotedStrings

open Xunit
open NyxCompiler
open Parser.Program
open Nanyx.Compiler.Tests.TestSupport

/// `source` with each `QQQ` written as `"""`, which an F# triple-quoted string can't hold.
let private quoted (source: string) = (normalized source).Replace("QQQ", "\"\"\"")

/// The parts of the def `s` in `source`: its text, and each hole as the text it is written as.
let private partsOf (source: string) =
    let source = quoted source + "\n"
    (compileClean source).Module
    |> List.pick (function
        | Kind (Def (ValueDef(_, "s", _, value))) ->
            match value.Kind with
            | LiteralExpr(StringLit text) -> Some [ text ]
            | InterpolatedString parts ->
                parts
                |> List.map (function
                    | StringText text -> text
                    | StringExpr hole -> "{" + textAt source hole.Span + "}")
                |> Some
            | _ -> None
        | _ -> None)

[<Fact>]
let ``A single-line string holds its text with no escapes`` () =
    Assert.Equal<string list>([ """a "quoted" \n path""" ], partsOf """def s = QQQa "quoted" \n pathQQQ""")
    Assert.Equal<string list>([ """C:\dir\{x}""" ], partsOf """def s = '''C:\dir\{x}'''""")

[<Fact>]
let ``A multi-line string drops its first and last lines and the indentation of its closing quotes`` () =
    let source =
        """
def s = '''
      first
        indented

      last
      '''"""
    Assert.Equal<string list>([ "first\n  indented\n\nlast" ], partsOf source)

[<Fact>]
let ``A blank line indented less than the closing quotes is empty`` () =
    Assert.Equal<string list>([ "a\n\nb" ], partsOf "def s = '''\n    a\n  \n    b\n    '''")

[<Fact>]
let ``Line breaks are line feeds whatever the file writes`` () =
    let source = "def s = '''\r\n  a\r\n  b\r\n  '''\r\n"
    let value =
        (compileClean source).Module
        |> List.pick (function Kind (Def (ValueDef(_, "s", _, { Kind = LiteralExpr(StringLit text) }))) -> Some text | _ -> None)
    Assert.Equal("a\nb", value)

[<Fact>]
let ``Four quotes hold a run of three`` () =
    Assert.Equal<string list>([ quoted "say QQQhiQQQ now" ], partsOf "def s = \"\"\"\"say QQQhiQQQ now\"\"\"\"")

[<Fact>]
let ``Holes and format specs work in a double-quoted triple-quoted string`` () =
    let source =
        """
def name = "Alex"
def s = QQQ
  Hello, "{name}"!
    {1.5:.2f} {name}
  QQQ"""
    Assert.Equal<string list>([ "Hello, \""; "{name}"; "\"!\n  "; "{1.5:.2f}"; " "; "{name}" ], partsOf source)

[<Fact>]
let ``A single-quoted triple-quoted string is raw`` () =
    Assert.Equal<string list>([ "{name} and {{braces}}" ], partsOf "def s = '''\n  {name} and {{braces}}\n  '''")

[<Fact>]
let ``A string pattern can be triple-quoted`` () =
    let source =
        quoted
            """
def describe = { (text: string) ->
  match text
    | QQQ{name} said "{word}".QQQ -> word
    | _ -> "?"
}"""
    compileClean (source + "\n") |> ignore

[<Fact>]
let ``A string with no closing quotes is NYX0055`` () =
    Assert.Equal<(string * string) list>([ DiagnosticCodes.UnclosedTripleQuotedString.Code, "'''" ], reportedAt "def s = '''\n  text")

[<Fact>]
let ``Text after the opening quotes of a string across lines is NYX0056`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.TextAfterOpeningQuotes.Code, "first" ],
        reportedAt (quoted "def s = QQQfirst\n  second\n  QQQ"))

[<Fact>]
let ``A line indented less than the closing quotes is NYX0057`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.LineLeftOfClosingQuotes.Code, "  " ],
        reportedAt (quoted "def s = QQQ\n    in\n  out\n    QQQ"))

[<Fact>]
let ``Quotes a string can't hold are NYX0058`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.QuotesInTripleQuotedString.Code, "\"\"\"" ],
        reportedAt (quoted "def s = QQQ\n  a QQQ b\n  QQQ"))
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.QuotesInTripleQuotedString.Code, "\"\"\"\"" ],
        reportedAt (quoted "def s = QQQaQQQ\""))
