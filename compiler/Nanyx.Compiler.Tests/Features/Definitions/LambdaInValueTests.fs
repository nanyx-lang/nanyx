module Nanyx.Compiler.Tests.Features.Definitions.LambdaInValue

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A local def whose value holds a lambda but is not one is not generalised over the lambda's types, since the value is
// compiled once: a second use at another type is a type mismatch, not a program that reads garbage (#4003).

let private mismatchAt (source: string) =
    let result = Compiler.compile (normalized source)
    assertReports DiagnosticCodes.TypeMismatch result
    reportedAtIn (normalized source) result

[<Fact>]
let ``A lambda in a local record is used at one type`` () =
    let source =
        """
def main = {
  def r = (f = { x -> [x, x] })
  println(r.f(5))
  println(r.f("s"))
}
"""
    Assert.Contains(mismatchAt source, fun (code, text) -> code = DiagnosticCodes.TypeMismatch.Code && text = "\"s\"")

[<Fact>]
let ``A lambda a local destructuring def binds is used at one type`` () =
    let source =
        """
def main = {
  def (f, g) = ({ x -> "{x}" }, 1)
  println(f(5))
  println(f("five"))
}
"""
    Assert.NotEmpty(mismatchAt source)

[<Fact>]
let ``A local def that names a generic local function is used at one type`` () =
    let source =
        """
def main = {
  def h = { x -> x }
  def g = h
  println(g(5))
  println(g("s"))
}
"""
    Assert.NotEmpty(mismatchAt source)

[<Fact>]
let ``A local lambda is still generic`` () =
    compileClean (
        normalized
            """
def main = {
  def f = { x -> [x, x] }
  println(f(5))
  println(f("s"))
}
"""
    )
    |> ignore

[<Fact>]
let ``A lambda a top-level destructuring def binds is generic`` () =
    compileClean (
        normalized
            """
def (f, g) = ({ x -> [x, x] }, 1)
def r = (h = { x -> [x, x] })

println(f(5))
println(f("s"))
println(r.h(5))
println(r.h("s"))
"""
    )
    |> ignore
