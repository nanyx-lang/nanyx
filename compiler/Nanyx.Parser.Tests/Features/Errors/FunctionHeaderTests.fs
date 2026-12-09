/// A def written as a function header, as other languages write a function: `def f(a) = a + 1` (#4021). A function is a
/// lambda a `def` binds, so the error shows it written so.
module ParserTests.Features.FunctionHeader

open Xunit
open Parser.Program
open ParserTestHelpers

[<Theory>]
[<InlineData("def f(a) = a + 1", "f(a)", "def f = { a -> a + 1 }")>]
[<InlineData("def f(a: int) = a + 1", "f(a: int)", "def f = { a: int -> a + 1 }")>]
[<InlineData("def f(a, b: int) = a + b", "f(a, b: int)", "def f = { a, b: int -> a + b }")>]
[<InlineData("def f(a) = { a + 1 }", "f(a)", "def f = { a -> a + 1 }")>]
[<InlineData("def g() = 1", "g()", "def g = { -> 1 }")>]
[<InlineData("def f(a) =\n  a + 1", "f(a)", "def f = { a -> ... }")>]
[<InlineData("def main = {\n  def f(a) = a + 1\n  f(1)\n}", "f(a)", "def f = { a -> a + 1 }")>]
let ``A def written as a function header is one error at its left side, showing the function as a lambda`` (source: string) (at: string) (rewrite: string) =
    let reported, text = parseErrorAt source
    Assert.Equal($"A function is a lambda that a `def` binds, not a name with parameters: write `{rewrite}`", reported)
    Assert.Equal(at, text)

[<Theory>]
[<InlineData("def Point(p) = q")>]
[<InlineData("def Money(pence, ...) = m")>]
[<InlineData("def (a, b) = (1, 2)")>]
let ``A destructuring def of a type or a tuple still parses`` (source: string) =
    match parseModule source with
    | Result.Ok _ -> ()
    | Result.Error err -> failwith $"Parse failed: {err}"
