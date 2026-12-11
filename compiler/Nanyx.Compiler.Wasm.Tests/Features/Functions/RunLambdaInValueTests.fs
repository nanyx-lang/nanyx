/// A lambda whose parameter's type is inferred, held in a record or a tuple, or bound by a destructuring def: each call
/// runs it at the type it is called at (#4003).
module TranspilerWasmTests.Features.Functions.RunLambdaInValue

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a lambda in a local record runs at the type it is called at`` () =
    runSource
        """
def main = {
  def r = (f = { x -> [x, x] })
  println(r.f(5))
}
main()
"""
    |> assertRan "[5, 5]\n"

[<Fact>]
let ``Run - a lambda a local destructuring def binds runs at the type it is called at`` () =
    runSource
        """
def main = {
  def (f, g) = ({ x -> "{x}" }, 1)
  println(f(5))
  def p = ({ x -> [x, x] }, 1)
  def (h, _) = p
  def xs: list(int) = h(5)
  println(xs)
  def (a = k, b = n) = (a = { x -> "{x}" }, b = 1)
  println(k(5))
  println(g + n)
}
main()
"""
    |> assertRan "5\n[5, 5]\n5\n2\n"

[<Fact>]
let ``Run - a local def that names a generic local function runs it at the type it is called at`` () =
    runSource
        """
def main = {
  def h = { x -> [x, x] }
  def g = h
  println(g(5))
  println(h("s"))
}
main()
"""
    |> assertRan "[5, 5]\n[s, s]\n"

[<Fact>]
let ``Run - a lambda a top-level destructuring def binds runs at each type it is called at`` () =
    runSource
        """
def (f, g) = ({ x -> "{x}" }, 1)
def ((h, k), _) = (({ x -> [x, x] }, { x -> println("hi") }), 2)
def (a = m, b = n) = (a = { x -> "<{x}>" }, b = 3)

println(f(5))
println(f("five"))
println(g)
println(h(5))
println(h("s"))
k(5)
println(m(1))
println(m("one"))
println(n)
"""
    |> assertRan "5\nfive\n1\n[5, 5]\n[s, s]\nhi\n<1>\n<one>\n3\n"

[<Fact>]
let ``Run - a lambda in a top-level record runs at each type it is called at`` () =
    runSource
        """
def r = (f = { x -> [x, x] })

println(r.f(5))
println(r.f("s"))
"""
    |> assertRan "[5, 5]\n[s, s]\n"
