/// The backend knows each context member by a key of its own, whatever `_`s the names of the context, its type
/// arguments and the member have (#873).
module TranspilerWasmTests.Features.Contexts.ContextKeys

open Xunit
open Transpiler.Wasm
open TranspilerWasmTestHelpers

[<Fact>]
let ``A key's text is the context, its type arguments and the member, joined by _`` () =
    let key = InstanceMember(TypeKey("ToString", [ TypeKey("list", [ TypeKey("int", []) ]) ]), "toString")
    Assert.Equal("ToString_list_int_toString", ContextMemberKey.text key)
    Assert.Equal("println", ContextMemberKey.text (NamedMember "println"))
    Assert.Equal("Console_write", ContextMemberKey.text (PlainMember("Console", "write")))

[<Fact>]
let ``Keys whose names differ only in where a _ falls have different text`` () =
    let contextWithUnderscore = InstanceMember(TypeKey("A_b", [ TypeKey("a", []) ]), "c")
    let memberWithUnderscore = InstanceMember(TypeKey("A", [ TypeKey("b", []) ]), "a_c")
    let named = NamedMember "A_b_a_c"
    let plain = PlainMember("A_b", "a_c")
    let texts = [ contextWithUnderscore; memberWithUnderscore; named; plain ] |> List.map ContextMemberKey.text
    Assert.Equal<string list>([ "A-5F-b_a_c"; "A_b_a-5F-c"; "A-5F-b-5F-a-5F-c"; "A-5F-b_a-5F-c" ], texts)

[<Fact>]
let ``Run - a parameterised context whose name and members have _ in them`` () =
    let source = """context To_Text(a) = (to_text: a -> string, text_tag: a -> string)
type My_Point = (x: int, y: int)

def describe: [To_Text(a)] a -> string = { value -> To_Text(a).to_text(value) ++ "/" ++ To_Text(a).text_tag(value) }
def twice: [To_Text(a)] a -> string = { v -> describe(v) ++ " " ++ describe(v) }

def My_Point.to_text: My_Point -> string = { p -> "p{p.x}" }
def My_Point.text_tag: My_Point -> string = { p -> "t" }

println(twice(My_Point(x = 1, y = 2)))
type My_Size = (w: int, h: int)
use To_Text(My_Size)(to_text = { s -> "q" }, text_tag = { s -> "u" }) in println(twice(My_Size(w = 1, h = 2)))
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "p1/t p1/t\nq/u q/u\n"

[<Fact>]
let ``Run - two contexts whose keys were once the same text are both passed`` () =
    // `c` of `A_b(a)` and `a_c` of `A(b)` were both `A_b_a_c`, so `both` took two parameters of the same name.
    let source = """context A(x) = (a_c: x -> string)
context A_b(x) = (c: x -> string)

def both: [A_b(a), A(b)] (a, b) -> string = { v, w -> A_b(a).c(v) ++ " " ++ A(b).a_c(w) }

def main = {
  use A(int)(a_c = { n -> "A" })
  use A_b(int)(c = { n -> "A_b" })
  both(1, 2)
}
println(main())
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "A_b A\n"

[<Fact>]
let ``Run - contexts whose names share what comes before a _ are kept apart`` () =
    let source = """context A_B(x) = (d: x -> string)
context A_C(x) = (d: x -> string)

def one: [A_B(a)] a -> string = { v -> A_B(a).d(v) }
def two: [A_C(a), A_B(a)] a -> string = { v -> A_C(a).d(v) ++ " " ++ one(v) }

def main = {
  use A_C(int)(d = { n -> "C" })
  use A_B(int)(d = { n -> "B" })
  two(1)
}
println(main())
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "C B\n"

[<Fact>]
let ``Run - a lambda captures a member with _ in its name, of a plain context and of a parameterised one`` () =
    let plain = """context Log_Line = (log_line: string -> string)

def shout: [Log_Line] string -> string = { s -> log_line(s) ++ "!" }

def run_twice: [Log_Line] () -> string = {
  def again = { shout("b") }
  shout("a") ++ " " ++ again()
}

use Log_Line(log_line = { s -> "<" ++ s ++ ">" }) in println(run_twice())
"""
    runSource (plain.ReplaceLineEndings "\n") |> assertRan "<a>! <b>!\n"
    let parameterised = """context To_Text(a) = (to_text: a -> string)
type My_Point = (x: int, y: int)

def describe: [To_Text(a)] a -> string = { value -> to_text(value) }

def main = {
  use To_Text(My_Point)(to_text = { p -> "point {p.x}" })
  def later = { describe(My_Point(x = 3, y = 4)) }
  later()
}

println(main())
"""
    runSource (parameterised.ReplaceLineEndings "\n") |> assertRan "point 3\n"

// A context without parameters' members are keyed by the context too, so two such contexts with a member of the same
// name are each passed their own: `println`, written on `Console`'s `write`, calls `Console`'s, though `Sock`'s is in
// scope by the name (#3480).
let private sock = """context Sock = (
  write: (int, string) -> ()
  close: int -> ()
)
"""

[<Fact>]
let ``Run - two contexts without parameters with a member of the same name are each passed their own`` () =
    let source =
        sock
        + """
def go: [Console, Sock] () -> () = { _ ->
  write(1, "x")
  close(1)
  println("done")
}

def run: [Console] () -> () = {
  use Sock(write = { n, s -> println("sock {n} {s}") }, close = { _ -> () })
  go()
  println("after")
}

run()
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "sock 1 x\ndone\nafter\n"

[<Fact>]
let ``Run - a context's members serve for another context with members of the same names`` () =
    let source =
        """context Say = (say: string -> ())
context Speak = (say: string -> ())

def needSay: [Say] () -> () = { say("x") }

def viaSpeak: [Speak] () -> () = { needSay() }

def run: [Console] () -> () = {
  use Speak(say = { s -> println("spoke {s}") })
  viaSpeak()
}

run()
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "spoke x\n"
