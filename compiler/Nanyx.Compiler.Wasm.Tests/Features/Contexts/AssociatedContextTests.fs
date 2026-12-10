/// An associated context (#4024): a generic function that calls a context's members passes them the members of what
/// the instance fixes it as, whether a definition writes a context, a scoped one, or a type generic in contexts carries
/// it; and a function that gives it in its result passes it on to the function it returns.
module TranspilerWasmTests.Features.Contexts.AssociatedContexts

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``A generic function calls the members of instances that print, read memory, pull a stream and require nothing`` () =
    let source =
        normalized
            """import nanyx/collections.mutable

context Walk(c) = (
  effect: context
  first: [effect] c -> int
)

type Cells = (items: MArray(int))

type Stream = [k] protected (pull: [k] () -> int)

type Plain = (n: int)

type Loud = (n: int)

type Other = (n: int)

def Cells.first: [Memory] Cells -> int = { c -> MArray.length(c.items) }

def Stream.first: [k] ([k] Stream) -> int = { s -> s.pull() }

def Plain.first: Plain -> int = { p -> p.n }

def Loud.first: [Console] Loud -> int = { l ->
  println("loud")
  l.n
}

def total: [Walk(c)] c -> int = { xs -> first(xs) + 1 }

def later: [Walk(c)] c -> [Walk(c), effect] () -> int = { xs -> { first(xs) * 10 } }

def loud: [Console] () -> [Console] Stream = {
  Stream(
    pull = {
      println("pulled")
      7
    }
  )
}

@entry
def main: [Console] () -> () = {
  memory {
    def cells = Cells(items = MArray.fromList([1, 2, 3]))
    println(total(cells))
  }

  def stream = loud()
  println(total(stream))
  println(total(Plain(n = 1)))
  println(total(Loud(n = 2)))
  def thunk = later(stream)
  println("made")
  println(thunk())

  use Walk(Other)(
    first = { o ->
      println("used")
      o.n * 100
    }
  ) in println(total(Other(n = 2)))
}
"""
    runSource source |> assertRan "4\npulled\n8\n2\nloud\n3\nmade\npulled\n70\nused\n201\n"
