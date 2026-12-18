/// The formatter writes a `scan` (#3495), which the parser reads as a match on its template, as it was written: a call,
/// `scan(text, "...")`, or a pipe step, `text \scan("...")`.
module Nanyx.Formatter.Tests.ScanTests

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A scan is kept as a call or a pipe step, as it was written`` () =
    unchanged (
        normalized
            """def a = scan(line, "{name}: {age:d}")
def b = line \scan("{(id: TodoId)}/{n:04d}")
def c = line \string.trim \scan("{a}-{b}")
def d = [1, 2, 3] \scan(0) { + }"""
    )

[<Fact>]
let ``A scan's text and template are formatted`` () =
    formatsTo """def a = scan(f(x), "{(id: TodoId)}") """ """def a = scan( f( x ),"{(id:TodoId)}") """

[<Fact>]
let ``A scan matched on takes no brackets`` () =
    unchanged (
        normalized
            """match line \scan("{name}: {age:d}")
  | #some(person) -> person.name
  | #badScan(_) -> ""

match scan(line, "{a}-{b}")
  | #some(pair) -> pair.a
  | #badScan(_) -> "" """
    )
