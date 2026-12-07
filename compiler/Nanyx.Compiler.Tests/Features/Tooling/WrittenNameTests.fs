module Nanyx.Compiler.Tests.Features.Tooling.WrittenNames

open Xunit
open NyxCompiler
open Parser.Program
open Nanyx.Compiler.Tests.TestSupport

// Names written back out as code, in hover and the info view: in backticks when source needs them (see
// `CodeNames.written`).

let private source =
    normalized """type Point = (x: int, y: int)

def Point.`+` = { a: Point, b: Point -> Point(x = a.x + b.x, y = a.y + b.y) }

def Point.`moved right` = { p: Point -> p with (x = p.x + 1) }

def `with` = 1

@test
def `a turn with no room for any kick doesn't happen` = {
  def `the count` = 3
  assert(`the count` + `with` == 4)
}
"""

let private compiled () =
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty, sprintf "%A" result.Diagnostics)
    result

/// What hover shows on the name in backticks that `text` starts with.
let private hoverOn (text: string) =
    Hover.typeAt Unicode (compiled ()) (offsetOf source text 0 1) |> Option.map _.Type

[<Fact>]
let ``Hover writes a test's name in backticks, keywords in it and all`` () =
    Assert.Equal(Some "def `a turn with no room for any kick doesn't happen`: () -> ()", hoverOn "`a turn")

[<Fact>]
let ``Hover writes a def named by a keyword in backticks`` () =
    Assert.Equal(Some "def `with`: int", hoverOn "`with` = 1")

[<Fact>]
let ``Hover writes an operator attached to a type in backticks after the type`` () =
    Assert.Equal(Some "def Point.`+`: Point, Point -> Point", hoverOn "`+` =")

[<Fact>]
let ``Hover writes a member with a sentence for a name in backticks after the type`` () =
    Assert.Equal(Some "def Point.`moved right`: Point -> Point", hoverOn "`moved right` =")

[<Fact>]
let ``Hover writes a local's name in backticks`` () =
    Assert.Equal(Some "`the count`: int", hoverOn "`the count` =")

[<Fact>]
let ``The info view heads a def's scope with its name in backticks`` () =
    let result = compiled ()
    let info = InfoView.at Unicode "" source result (offsetOf source "`the count` +" 0 1)
    let headings = info.Scopes |> List.map _.Heading.Code
    Assert.Contains("def `a turn with no room for any kick doesn't happen`", headings)
