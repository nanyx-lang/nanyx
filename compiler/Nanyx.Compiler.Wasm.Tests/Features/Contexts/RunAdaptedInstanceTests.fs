module TranspilerWasmTests.Features.Contexts.RunAdaptedInstance

open Xunit
open TranspilerWasmTestHelpers

// A lambda that requires one instance of a parameterised context, given where a function that requires another instance
// of it is expected, is adapted to that type. The adapter passes the instance it is given on, as the lambda's, not one
// in scope where the lambda is made: a builder's block given to a builder inside another builder's block emits into the
// inner builder, though its type, `Emit(H(#x | #y))`, is a smaller one than the outer block's, `Emit(H(Msg))`.

let private ran (expected: string) (source: string) = runSource (normalized source) |> assertRan expected

[<Fact>]
let ``Run - a block of a builder inside another's emits into the inner builder, at a smaller instance`` () =
    """type Attr(a) = #click(a) | #name(string)

type H(a) = #text(string) | #el(list(Attr(a)), list(H(a)))

def text: string -> H(a) = { s ->
  #text(s)
}

def el: [c] list(Attr(a)), ([c, Emit(H(a))] () -> ()) -> H(a) = { attributes, children ->
  #el(attributes, list.build(children))
}

def describe: H(a) -> string = { h ->
  match h
    | #text(t) -> t
    | #el(_, kids) -> "<" ++ string.join(kids \map(describe), "") ++ ">"
}

type Msg = #x | #y

def view: int -> H(Msg) = { n ->
  el([]) {
    emit(el([#click(#x)]) { emit(text("a")) })
    emit(text("b"))
  }
}

@entry
def main = {
  println(describe(view(1)))
}
"""
    |> ran "<<a>b>\n"
