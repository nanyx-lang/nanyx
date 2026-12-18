module TranspilerWasmTests.Features.Contexts.RunUseInstance

open Xunit
open TranspilerWasmTestHelpers

let private point =
    """
type Point = (x: int, y: int)

def points = [Point(x = 1, y = 2), Point(x = 3, y = 4)]
"""

[<Fact>]
let ``Run - use C(T)(members) loads the instance it writes out`` () =
    let source =
        point
        + """
def total = {
  use Add(Point)(
    zero = Point(x = 0, y = 0)
    `+` = { a, b -> Point(x = a.x + b.x, y = a.y + b.y) }
  )
  points \list.sum
}

def sum = total()

println("{sum.x} {sum.y}")
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "4 6\n"

[<Fact>]
let ``Run - use C(T)(members) in body loads the instance for the body`` () =
    let source =
        point
        + """
type Spot = protected (x: int, y: int)

def shown = use ToString(Spot)(toString = { p -> "<{p.x}, {p.y}>" }) in "{Spot(x = 9, y = 8)}"

println(shown)
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "<9, 8>\n"
let private button =
    """
type Button = (label: string, onClick: () -> ())

def yes = Button(label = "ok", onClick = { -> () })
def yesToo = Button(label = "ok", onClick = { -> () })
def cancel = Button(label = "cancel", onClick = { -> () })
"""

[<Fact>]
let ``Run - a tag, a tuple and a record holding a type with no Eq of its own compare it through the Eq a use loads`` () =
    let source =
        button
        + """
def main = {
  use Eq(Button)(`==` = { p, q -> p.label == q.label })
  println("{#some(yes) == #some(yesToo)} {#some(yes) == #some(cancel)}")
  println("{(yes, 1) == (yesToo, 1)} {(yes, 1) == (cancel, 1)}")
  println("{(b = yes, n = 1) == (b = yesToo, n = 1)} {(b = yes, n = 1) != (b = cancel, n = 1)}")
}

main()
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "true false\ntrue false\ntrue true\n"

[<Fact>]
let ``Run - a structure holding a function compares it through the Eq of a function type a use loads`` () =
    let source =
        """
def same: [Eq(a)] a, a -> bool = { x, y -> x == y }

def main = {
  use Eq(int -> int)(`==` = { f, g -> f(1) == g(1) })
  def double = { x: int -> x * 2 }
  def twice = { x: int -> x + x }
  def square = { x: int -> x * x }
  println("{#some(double) == #some(twice)} {#some(double) == #some(square)}")
  println("{same((double, 1), (twice, 1))} {same((double, 1), (square, 1))}")
}

main()
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "true false\ntrue false\n"

// A `use` that leaves a parameterised context's type arguments out loads the instance the rest of the def settles: the
// type its member is called at, or the one a function it runs requires (#2550).

[<Fact>]
let ``Run - use C(members) loads the instance at the type the block it runs requires`` () =
    let source =
        """context Pushed(a) = (push: a -> ())

def once: [Console, c] ([Pushed(int), c] () -> ()) -> () = { block ->
  use Pushed(push = { y -> println(y + 0) }) in block()
}

once {
  push(1)
  push(2)
}
"""
    runSource (normalized source) |> assertRan "1\n2\n"

[<Fact>]
let ``Run - use C(members) in a generic builder loads the instance at the builder's own type`` () =
    let source =
        """context Pushed(a) = (push: a -> ())

def gather: [c] ([c, Pushed(b)] () -> ()) -> list(b) = { block ->
  memory {
    mut found = []
    use Pushed(push = { x -> found := [x, ...found] }) in block()
    list.reverse(found)
  }
}

println(gather {
  push(1)
  push(2)
})
println(gather { push("a") })
"""
    runSource (normalized source) |> assertRan "[1, 2]\n[a]\n"

// A protected or private context's constructor makes a value of its nominal type, which the `use` loads as the
// context's instance, so the `memory` block that runs it does not require the context (#3760).
[<Theory>]
[<InlineData("protected")>]
[<InlineData("private")>]
let ``Run - a use of a protected or private context with parameters loads its instance`` (modifier: string) =
    let source =
        $$"""
type Html(a) = #text(string) | #element(string, list(a), list(Html(a)))

type Msg = #inc | #dec

context Children(a) = {{modifier}} (add: Html(a) -> (), text: string -> ())

def children: ([Children(a)] () -> ()) -> list(Html(a)) = { block ->
  memory {
    mut kids = []
    use Children(add = { h -> kids := [h, ...kids] }, text = { s -> kids := [#text(s), ...kids] }) in block()
    list.reverse(kids)
  }
}

def node: [Children(a)] (string, ([Children(a)] () -> ()), on: list(a) = []) -> () = { tag, block, on ->
  def kids = children(block)
  add(#element(tag, on, kids))
}

def show: Html(a) -> string = { h ->
  match h
    | #text(content) -> content
    | #element(tag, _, kids) -> "{tag}({kids \map(show) \string.join(" ")})"
}

def tree: list(Html(Msg)) = children {
  node("div") {
    node("b1") { text("minus") }
    text("count")
    node("b2") { text("plus") }
  }
}

println(tree \map(show) \string.join(" "))
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "div(b1(minus) count b2(plus))\n"
