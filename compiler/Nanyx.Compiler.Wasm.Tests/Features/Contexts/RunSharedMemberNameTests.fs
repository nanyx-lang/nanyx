/// Two contexts without parameters in scope, each with a member of the same name: each is the member of its own context,
/// whatever else is in scope where it is called (#3480).
module TranspilerWasmTests.Features.Contexts.RunSharedMemberName

open TranspilerWasmTestHelpers

[<Xunit.Fact>]
let ``Run - println calls Console's write where another context in scope has a write`` () =
    let source =
        normalized """context Sock = (
  write: (int, string) -> ()
  close: int -> ()
)

def go: [Console, Sock] () -> () = { _ ->
  write(1, "x")
  close(1)
  println("done")
}

@entry
def main = {
  use Sock(write = { n, s -> println("sock {n} {s}") }, close = { _ -> () })
  go()
}
"""
    runSource source |> assertRan "sock 1 x\ndone\n"

[<Xunit.Fact>]
let ``Run - a member of a name two contexts have is each context's own`` () =
    let source =
        normalized """context Left = (
  name: () -> string
)

context Right = (
  name: () -> string
)

def left: [Left] () -> string = { _ -> name() }

def right: [Right] () -> string = { _ -> name() }

def both: [Left, Right] () -> string = { _ -> "{left()} {right()}" }

@entry
def main = {
  use Left(name = { _ -> "left" })
  use Right(name = { _ -> "right" })
  println(both())
}
"""
    runSource source |> assertRan "left right\n"
