/// A function can require a context applied to any type its annotation writes, not only a primitive or one of its type
/// variables: a type the module defines, an applied type, or a structural one (#998, #884).
module TranspilerWasmTests.Features.Contexts.ContextArgumentTypes

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a function that requires a context applied to a type the module defines`` () =
    let source = """context ToText(a) = (textlen: a -> int)

type Word = (text: string)

def Word.textlen: Word -> int = { w -> 7 }

def viaCall: [ToText(Word)] Word -> string = { w -> "{ToText(Word).textlen(w)}" }

@entry
def main = {
  println(viaCall(Word(text = "hi")))
}
"""
    runSource source |> assertRan "7\n"

[<Fact>]
let ``Run - a function that requires a context applied to an applied type`` () =
    let source = """context Size(a) = (size: a -> int)

def list.size: list(int) -> int = { xs -> 3 }

def measure: [Size(list(int))] list(int) -> string = { xs -> "{Size(list(int)).size(xs)}" }

@entry
def main = {
  println(measure([1, 2]))
}
"""
    runSource source |> assertRan "3\n"

[<Fact>]
let ``Run - a function that requires a context applied to a tag union`` () =
    let source = """def f: [ToString(#x(a) | #y)] (#x(a) | #y) -> string = { v -> "{v}" }

@entry
def main = {
  println(f(#x(1)))
}
"""
    runSource source |> assertRan "#x(1)\n"

[<Fact>]
let ``Run - a function that requires one context applied to two structural types`` () =
    // Each instance's members are known by a key of their own, not both by `ToString_unknown_toString`.
    let source = """def f: [ToString(#x(a) | #y), ToString((int, bool))] (#x(a) | #y), (int, bool) -> string = { v, p -> "{v} {p}" }

@entry
def main = {
  println(f(#x(1), (1, true)))
}
"""
    runSource source |> assertRan "#x(1) (1, true)\n"

[<Fact>]
let ``Run - a function that requires a context applied to a hole its body settles`` () =
    // The `_` is the `a` that `bar` and `baz` are called with, so `useIt`'s instance is found at `int` (#1572).
    let source = """context Foo(a) = (
  bar: (a, a -> a)
  baz: (a, a -> a)
)

def doFoo: [Foo(_)] a, a -> a = { a, b -> bar(a, baz(a, b)) }

def useIt: int -> int = { n ->
  use Foo(int)(bar = { x, y -> x + y }, baz = { x, y -> x * y }) in doFoo(n, 2)
}

println("{useIt(3)}")
"""
    runSource source |> assertRan "9\n"

// A type only the context's argument writes, which no parameter or result of the function says the type of, is the one
// the type checker found the context the function declares at (#3756).
[<Theory>]
[<InlineData("#item(int)")>]
[<InlineData("#item(int) | #items(list(Item))")>]
let ``Run - a function that requires a context applied to a type only its contexts write`` (item: string) =
    let source =
        $$"""
type Item = {{item}}

context Pushed(a) = (push: a -> ())

def note: [Pushed(Item)] int -> () = { n -> push(#item(n)) }

def collect: ([Pushed(Item)] () -> ()) -> list(Item) = { block ->
  memory {
    mut found = []
    use Pushed(Item)(push = { x -> found := [x, ...found] }) in block()
    list.reverse(found)
  }
}

println(collect { note(1); note(2) })
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "[#item(1), #item(2)]\n"
