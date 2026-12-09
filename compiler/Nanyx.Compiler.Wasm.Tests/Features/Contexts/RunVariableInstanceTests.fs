/// A parameterised context a callee's context variable stands for at a call is passed from the instance the call finds,
/// as one the callee writes is: one built from the type's attached definitions needs no member in scope (#4007).
module TranspilerWasmTests.Features.Contexts.RunVariableInstances

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a context's member named as a value, at a type with no instance in scope, is passed through a context variable`` () =
    let source =
        """def show: [c] ([c] int -> string), int -> string = { f, x -> f(x) }

def main = {
  println(show(ToString(int).toString, 5))
  println(show({ n -> "<{n}>" }, 6))
}

main()
"""
    runSource source |> assertRan "5\n<6>\n"

[<Fact>]
let ``Run - a sorted map of ints is written with its keys' and values' ToString`` () =
    let source =
        """import nanyx/collections

def main = {
  def m = SortedMap.fromList([(2, 20), (1, 10)])
  println(SortedMap.toString(m))
  println("{m}")
}

main()
"""
    runSource source |> assertRan "SortedMap[1 => 10, 2 => 20]\nSortedMap[1 => 10, 2 => 20]\n"
