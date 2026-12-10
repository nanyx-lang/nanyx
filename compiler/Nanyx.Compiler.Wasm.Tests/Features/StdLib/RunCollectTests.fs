module TranspilerWasmTests.Features.StdLib.RunCollect

open Xunit
open TranspilerWasmTestHelpers

// `Emit`'s `emit` is a `#collect` keyword: a lambda given `Emit` collects each statement whose value isn't `()`, as if it
// were written `emit(...)` (#4081). Statements of type `()` run as they are, in order between the collected ones.

let private ran (expected: string) (source: string) = runSource (normalized source) |> assertRan expected

[<Fact>]
let ``Run - list.build and string.build collect their statements, in order with the block's effects`` () =
    """@entry
def main = {
  def xs = list.build {
    println("first")
    1
    emit(2)
    println("second")
    3
  }
  println(xs)
  def s = string.build {
    "a"
    "b"
  }
  println(s)
}
"""
    |> ran "first\nsecond\n[1, 2, 3]\nab\n"

[<Fact>]
let ``Run - the statements of loops and branches in a builder's block are collected`` () =
    """def items: bool, int -> list(string) = { show, n ->
  list.build {
    for ["a", "b"] | x -> x
    if show then "shown"
    if not show then "hidden"
    match n
      | 0 -> "zero"
      | _ -> "other"
  }
}

@entry
def main = {
  println(items(true, 0))
  println(items(false, 1))
}
"""
    |> ran "[a, b, shown, zero]\n[a, b, hidden, other]\n"

[<Fact>]
let ``Run - a lambda given a builder's function collects its statements`` () =
    """@entry
def main = {
  println([1, 2, 3] \list.select { x -> if x % 2 == 1 then x * 10 })
  println(list.build { [1, 2] \list.map { x -> x + 1 } \list.length })
}
"""
    |> ran "[10, 30]\n[2]\n"

[<Fact>]
let ``Run - nested builders collect into their own blocks`` () =
    """@entry
def main = {
  def rows = list.build {
    list.build {
      1
      2
    }
    list.build { 3 }
  }
  println(rows)
}
"""
    |> ran "[[1, 2], [3]]\n"

[<Fact>]
let ``Run - a def whose signature requires Emit collects its body, through the defs it calls`` () =
    """def banner: [Emit(string)] string -> () = { title ->
  title
  "hint"
}

def page: [Emit(string)] () -> () = { () ->
  banner("No connection")
  "footer"
}

@entry
def main = {
  println(list.build { page() })
}
"""
    |> ran "[No connection, hint, footer]\n"
