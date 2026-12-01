/// Defaults and `?` on a def's named parameters, written in its signature (#3514): a direct call or a pipe fills in
/// those it leaves out, for every kind of def, and the def used as a value takes every argument.
module TranspilerWasmTests.Features.Functions.RunParameterDefaults

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a call and a pipe fill in a defaulted parameter they leave out`` () =
    let source =
        normalized
            """def join: (list(string), sep: string = ", ") -> string = { items, sep -> string.join(items, sep) }

println(join(["a", "b"]))
println(join(["a", "b"], sep = "-"))
println(["c", "d"] \join)
println(["c", "d"] \join(sep = "+"))
"""
    runSource source |> assertRan "a, b\na-b\nc, d\nc+d\n"

[<Fact>]
let ``Run - an optional parameter is given a value, an option as it is, or nothing`` () =
    let source =
        normalized
            """def greet: (string, greeting: string = "Hello", title?: string) -> string = { name, greeting, title ->
  match title
    | #some(t) -> "{greeting}, {t} {name}"
    | #none -> "{greeting}, {name}"
}

println(greet("Ann"))
println(greet("Ann", title = "Dr"))
println(greet("Ann", greeting = "Hi", title? = #none))
"""
    runSource source |> assertRan "Hello, Ann\nHello, Dr Ann\nHi, Ann\n"

[<Fact>]
let ``Run - a local def, an attached def and a context's member fill in their defaults`` () =
    let source =
        normalized
            """context Greeter = (greet: (string, punct: string = "!") -> string)

def string.shout: (string, times: int = 2) -> string = { s, times -> string.repeat(s ++ "!", times) }

def run: [Greeter] () -> string = { -> greet("Ann") ++ " " ++ greet("Bo", punct = "?") }

def main = {
  def twice: (int, by: int = 2) -> int = { n, by -> n * by }

  println(twice(5) + twice(5, by = 3))
  println("hey" \shout)
  use Greeter(greet = { name, punct -> "Hi {name}{punct}" })
  println(run())
}

main()
"""
    runSource source |> assertRan "25\nhey!hey!\nHi Ann! Hi Bo?\n"

[<Fact>]
let ``Run - a def passed as a value is given every argument`` () =
    let source =
        normalized
            """def join: (list(string), sep: string = ", ") -> string = { items, sep -> string.join(items, sep) }

def apply: ((list(string), sep: string) -> string) -> string = { f -> f(["p", "q"], sep = "/") }

println(apply(join))
"""
    runSource source |> assertRan "p/q\n"

[<Fact>]
let ``Run - a default that calls a private def of its module is filled in by a call through an import's alias`` () =
    let text =
        """
module text

def defaultSep = ", "

export def join: (list(string), sep: string = defaultSep) -> string = { items, sep -> string.join(items, sep) }
"""
    let main =
        """
module main

import text as t

@entry
def main = {
  println(t.join(["a", "b"]))
  println(["c", "d"] \t.join)
}
"""
    let files = [ "text.nyx", text; "main.nyx", main ] |> List.map (fun (path, source) -> path, source.ReplaceLineEndings "\n")
    let outcome, _ = nanyxOnPackage files [ "run"; "{package}" ]
    assertRan "a, b\nc, d\n" outcome