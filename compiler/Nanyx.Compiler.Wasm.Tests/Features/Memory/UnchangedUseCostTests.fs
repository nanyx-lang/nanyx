/// A lambda that loads with `use` the instances its def names costs what one that captures them does: the `use` changes
/// nothing, so the lambda calls the def's members, which a call that knows them is specialised on (#4007).
module TranspilerWasmTests.Features.Memory.UnchangedUseCost

open Xunit
open TranspilerWasmTestHelpers

let private program =
    normalized """type Stream(a) = protected (next: () -> #next(a, Stream(a)) | #done)

def empty: () -> Stream(a) = { Stream(next = { #done }) }

def count: Stream(a), int -> int = { s, n ->
  match s.next()
    | #done -> n
    | #next(_, rest) -> count(rest, n + 1)
}

def captured: [Enumerable(a), Ord(a)] a, a -> Stream(a) = { first, last ->
  Stream(
    next = {
      match compare(first, last)
        | #greater -> #done
        | #equal -> #next(first, empty())
        | #less ->
          #next(
            first
            match next(first)
              | #some(x) -> captured(x, last)
              | #last -> empty()
          )
    }
  )
}

def used: [Enumerable(a), Ord(a)] a, a -> Stream(a) = { context e: Enumerable(a), context o: Ord(a), first, last ->
  Stream(
    next = {
      use e
      use o
      match compare(first, last)
        | #greater -> #done
        | #equal -> #next(first, empty())
        | #less ->
          #next(
            first
            match next(first)
              | #some(x) -> used(x, last)
              | #last -> empty()
          )
    }
  )
}

def capturedToList: int -> int = { n -> count(captured(1, n), 0) }

def usedToList: int -> int = { n -> count(used(1, n), 0) }
"""

/// How many blocks `name` allocates for each element of the stream it counts, and that it counted `n` of `n`.
let private perElement (name: string) =
    use program = instantiateWasm program []
    program.Call(name, 1) |> ignore
    let forThousand, result = allocationsOf program name 1000
    Assert.Equal(1000, result)
    let forTwoThousand, result = allocationsOf program name 2000
    Assert.Equal(2000, result)
    (forTwoThousand - forThousand) / 1000

[<Fact>]
let ``A stream whose step loads its def's instances with use makes what one that captures them makes, per element`` () =
    Assert.Equal(perElement "capturedToList", perElement "usedToList")
    Assert.Equal(4, perElement "usedToList")
