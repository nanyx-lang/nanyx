/// A member of an instance built from attached definitions whose definition has a context variable the instance's
/// type fixes, as `Stream.loop: [c, k] ([c] Stream(a)), …` does for `Iterable([Console] Stream(int))`, is a closure that
/// captures that context's members where the instance is found, where the type checker requires them (#3997, #3998).
module TranspilerWasmTests.Features.Contexts.InstanceMemberCapture

open Xunit
open TranspilerWasmTestHelpers

let private stream =
    """type Stream(a) = [k] protected (next: [k] () -> #next(a, Stream(a)) | #done)

def Stream.loop: [c, k] ([c] Stream(a)), ([k] a -> #continue | r) -> #done | r = { s, f ->
  match s.next()
    | #next(x, rest) ->
      match f(x)
        | #continue -> Stream.loop(rest, f)
        | stopped -> stopped
    | #done -> #done
}

def count: [Console] int, int -> [Console] Stream(int) = { i, n ->
  Stream(
    next = {
      if i > n then #done else
        println("pulled {i}")
        #next(i, count(i + 1, n))
    }
  )
}
"""

[<Fact>]
let ``A generic function and a for loop walk a stream that prints through its Iterable`` () =
    let source =
        normalized (
            stream
            + """
def firstOf: [Iterable(c, elem = int)] c -> int = { xs ->
  match loop(xs, { x -> #found(x) })
    | #found(x) -> x
    | #done -> 0
}

@entry
def main: [Console] () -> () = {
  println(firstOf(count(1, 3)))
  for count(1, 2) | x -> println("got {x}")
}
"""
        )
    runSource source |> assertRan "pulled 1\n1\npulled 1\ngot 1\npulled 2\ngot 2\n"

[<Fact>]
let ``A generic function that sums in a memory block walks a stream that prints`` () =
    let source =
        normalized (
            stream
            + """
def total: [Iterable(c, elem = int)] c -> int = { xs ->
  memory {
    mut sum = 0
    loop(
      xs
      { x ->
        sum := sum + x
        #continue
      }
    )
    sum
  }
}

@entry
def main: [Console] () -> () = {
  println(total(count(1, 3)))
}
"""
        )
    runSource source |> assertRan "pulled 1\npulled 2\npulled 3\n6\n"
