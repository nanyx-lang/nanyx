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

[<Fact>]
let ``Run - a function that requires a context at a list, tuple or record of its type variable`` () =
    // The member's type wasn't worked out from `list(p)`, which the annotation writes only in its contexts, so the
    // backend failed with NYX0301 (#4009).
    let source =
        normalized """context Show(a) = (show: a -> string)

def one: [Show(list(p))] p -> string = { x -> show([x]) }
def qualified: [Show(list(p))] p -> string = { x -> Show(list(p)).show([x, x]) }
def pair: [Show((p, p))] p -> string = { x -> show((x, x)) }
def boxed: [Show((value: p))] p -> string = { x -> show((value = x)) }
def nested: [Show(list((p, int)))] p -> string = { x -> show([(x, 1)]) }

@entry
def main = {
  use Show(list(int))(show = { ns -> "list of {list.length(ns)}" })
  use Show((int, int))(show = { (a, b) -> "pair {a + b}" })
  use Show((value: string))(show = { r -> "boxed {r.value}" })
  use Show(list((bool, int)))(show = { xs -> "nested {list.length(xs)}" })
  println("{one(5)}, {qualified(5)}, {pair(2)}, {boxed("s")}, {nested(true)}")
}
"""
    runSource source |> assertRan "list of 1, list of 2, pair 4, boxed s, nested 1\n"

[<Fact>]
let ``Run - an import's helper requires a context applied to a type nothing else in its annotation names`` () =
    // The helper is inlined with the import, and the backend read what its contexts are of only for the program's own defs:
    // it failed with NYX0301, `Later_Msg_startLater`'s type not being known (#4340).
    let updates =
        normalized """export module updates

export type Msg = #go | #gone

export context Later(a) = (startLater: (() -> a) -> int)

def started: [Later(Msg)] int -> int = { n -> startLater { #gone } + n }

export def update: [Later(Msg)] int -> int = { n -> started(n) }
"""
    let main =
        normalized """import lib/updates as updates & (Later)

def main = { ->
  use Later(
    startLater = { f ->
      match f()
        | #go -> 1
        | #gone -> 2
    }
  )
  println("{updates.update(40)}")
}

main()
"""
    runWithLib [ "updates.nyx", updates ] main |> assertRan "42\n"
