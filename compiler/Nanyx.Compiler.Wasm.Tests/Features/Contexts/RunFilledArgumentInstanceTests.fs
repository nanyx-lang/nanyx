/// A lambda passed to a call whose defaults are filled in, or that gives an optional parameter, is given the instance of
/// a parameterised context the callee loads, as one passed to any other call is: a builder's block puts what it adds in
/// its own element, not in the element around it (#3724, #3725).
module TranspilerWasmTests.Features.Contexts.FilledArgumentInstances

open Xunit
open TranspilerWasmTestHelpers

/// A tree builder whose `node` runs its block under an instance of `Children` of its own, with `on`, the parameter
/// `parameter` declares.
let private builder (parameter: string) (handlers: string) =
    $"""type Html(a) = #text(string) | #element(string, list(a), list(Html(a)))

type Msg = #inc | #dec

context Children(a) = (add: Html(a) -> (), text: string -> ())

def children: ([Children(a)] () -> ()) -> list(Html(a)) = {{ block ->
  memory {{
    mut kids = []
    use Children(add = {{ h -> kids := [h, ...kids] }}, text = {{ s -> kids := [#text(s), ...kids] }}) in block()
    list.reverse(kids)
  }}
}}

def node: [Children(a)] (string, ([Children(a)] () -> ()), {parameter}) -> () = {{ tag, block, on ->
  def kids = children(block)
  add(#element(tag, {handlers}, kids))
}}

def show: Html(a) -> string = {{ h ->
  match h
    | #text(content) -> content
    | #element(tag, _, kids) -> "{{tag}}({{kids \map(show) \string.join(" ")}})"
}}
"""

/// The program that builds and prints `tree`, with `node` taking `parameter`.
let private program (parameter: string) (handlers: string) (tree: string) =
    builder parameter handlers
    + $"""
def tree: list(Html(Msg)) = children {{
{tree}
}}

println(tree \map(show) \string.join(" "))
"""

[<Fact>]
let ``Run - blocks passed to calls that fill in a default are each given their own element's instance`` () =
    let tree = """  node("div") {
    node("b1") { text("minus") }
    text("count")
    node("b2") { text("plus") }
  }"""
    runSource (program "on: list(a) = []" "on" tree) |> assertRan "div(b1(minus) count b2(plus))\n"

[<Fact>]
let ``Run - blocks passed to calls that give an optional parameter are each given their own element's instance`` () =
    let handlers = """match on
    | #some(m) -> [m]
    | #none -> []"""
    let tree = """  node("div") {
    node("b1", on = #dec) { text("minus") }
    text("count")
    node("b2", on = #inc) { text("plus") }
  }"""
    runSource (program "on?: a" handlers tree) |> assertRan "div(b1(minus) count b2(plus))\n"

[<Fact>]
let ``Run - blocks passed to calls that each give an optional parameter run with their own element's instance`` () =
    let handlers = """match on
    | #some(m) -> [m]
    | #none -> []"""
    let tree = """  node("div", on = #inc) {
    node("b1", on = #dec) { text("minus") }
    text("count")
    node("b2", on = #inc) { text("plus") }
  }"""
    runSource (program "on?: a" handlers tree) |> assertRan "div(b1(minus) count b2(plus))\n"
