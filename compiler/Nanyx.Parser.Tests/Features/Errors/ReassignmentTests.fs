/// A line that gives a name a value with `=`, `x = 20`, as most languages reassign a variable: the error says that a
/// def can't be reassigned, and how to give a name a new value (#3563).
module ReassignmentTests

open Xunit
open Parser.Program

let private said = "A def can't be reassigned: bind a new name with `def`, or, in a `memory` block, change a `mut` cell with `:=`"

/// The message of the error a parse of `source` fails with, and the text it spans.
let private failure (source: string) =
    match parseModuleWithTrivia "t.nyx" source with
    | Result.Error error -> error.Message, source.Substring(error.Span.Start, error.Span.End - error.Span.Start)
    | Result.Ok parsed -> failwith $"Expected a parse error, got %A{parsed.Items}"

[<Fact>]
let ``A name given a value at the top level says a def can't be reassigned`` () =
    Assert.Equal((said, "x ="), failure "def x = 10\nx = 20\n")

[<Fact>]
let ``A name given a value in a block says a def can't be reassigned`` () =
    Assert.Equal((said, "x ="), failure "def f = {\n  def x = 10\n  x = 20\n  x\n}\n")

[<Fact>]
let ``A cell given a value with = in a memory block says to change it with :=`` () =
    Assert.Equal((said, "t ="), failure "def total = memory {\n  mut t = 0\n  t = t + 1\n  t\n}\n")

[<Fact>]
let ``A named argument, a parameter's default and a record field are no reassignment`` () =
    let source = "def a = f(x = 1)\ndef b = { x = 3 -> x }\ndef c = (\n  x = 1\n  y = 2\n)\n"
    match parseModuleWithTrivia "t.nyx" source with
    | Result.Ok _ -> ()
    | Result.Error error -> failwith error.Message
