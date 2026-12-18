/// The formatter keeps a triple-quoted string as it is written, and re-indents one across lines with the code around
/// it, keeping each line's indentation relative to its closing quotes: in line with its opening quotes where they start
/// a line, and one step further in than the line they are on where code comes before them (#3636).
module Nanyx.Formatter.Tests.TripleQuotedStringTests

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

/// `source` with each `QQQ` written as `"""`, which an F# triple-quoted string can't hold.
let private quoted (source: string) = source.Replace("QQQ", "\"\"\"")

[<Fact>]
let ``A single-line string is kept as written, its holes laid out`` () =
    formatsTo (quoted """def s = QQQa "b" \n {f(1, 2)}QQQ""") (quoted """def s = QQQa "b" \n {f(1,2)}QQQ""")
    unchanged (normalized (quoted """def s = ''''a '''{b}''' \c''''"""))

[<Fact>]
let ``A string across lines is indented one step further than the code it is in`` () =
    let expected =
        """module m =
  def s = QQQ
    first {name}
      indented

    last
    QQQ"""
    let written =
        """module m =
  def s = QQQ
          first {name}
            indented

          last
          QQQ"""
    formatsTo (quoted expected) (quoted written)

[<Fact>]
let ``An empty string across lines stays across lines`` () =
    unchanged (quoted "def s = '''\n  '''\n")

[<Fact>]
let ``A string across lines whose opening quotes start a line keeps its lines in line with them`` () =
    let expected =
        """def s =
  QQQ
  This is a line.
    Second line.
  QQQ"""
    let written =
        """def s =
  QQQ
      This is a line.
        Second line.
      QQQ"""
    formatsTo (quoted expected) (quoted written)
    unchanged (normalized (quoted expected))

[<Fact>]
let ``A string across lines in a call moves with the call's argument`` () =
    let expected =
        """def main = {
  println(
    QQQ
    x
      y
    QQQ
  )
}"""
    let written =
        """def main = {
  println(QQQ
x
  y
QQQ)
}"""
    formatsTo (quoted expected) (quoted written)

[<Fact>]
let ``The spaces a line of a string across lines ends in are kept`` () =
    // `normalized` would trim the spaces at the end of the source, so each source ends in code instead.
    for quotes in [ "QQQ"; "'''" ] do
        let source = quoted $"def d = {quotes}\n  a  \n  b {{1}}  \n  {quotes}\n\nprintln(d)\n"
        Assert.Equal(source, formatChecked source)
    // Moved to a new indent, the string's lines keep their spaces too.
    let formatted = formatChecked (quoted "def f = { x -> println(QQQ\n  a  \n  QQQ) }\n")
    Assert.Contains("a  \n", formatted)
    Assert.Equal(formatted, formatChecked formatted)
