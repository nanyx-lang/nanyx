/// Defaults and `?` written in the parameters of the lambda that is the value of a def without a signature (#3514).
module TranspilerWasmTests.Features.Functions.RunLambdaDefaults

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a def's lambda's defaults and ? are filled in by a call and a pipe`` () =
    let source =
        normalized
            """def connect = { url, timeout?, retries = 3 ->
  match timeout
    | #some(t) -> "{url} t={t * 1000} r={retries}"
    | #none -> "{url} r={retries}"
}

println(connect("a"))
println(connect("b", retries = 5))
println(connect("c", timeout = 10))
println("d" \connect(timeout? = #some(2)))
"""
    runSource source |> assertRan "a r=3\nb r=5\nc t=10000 r=3\nd t=2000 r=3\n"

[<Fact>]
let ``Run - a local def's lambda and a lambda of one parameter fill in their defaults`` () =
    let source =
        normalized
            """def tags = { name, extra = [] -> [name, ...extra] }

def scaled = { by = 2 -> by * 10 }

def main = {
  def twice = { n, by = 2 -> n * by }

  println(twice(5) + twice(5, by = 3))
  println(tags("x"))
  println(tags("x", extra = ["y"]))
  println(scaled() + scaled(by = 3))
}

main()
"""
    runSource source |> assertRan "25\n[x]\n[x, y]\n50\n"

[<Fact>]
let ``Run - a lambda's default that calls a private def of its module is filled in from a module that imports it`` () =
    let text =
        """
module text

def defaultSep = ", "

export def join = { items: list(string), sep = defaultSep -> string.join(items, sep) }
"""
    let main =
        """
module main

import text

@entry
def main = {
  println(join(["a", "b"]))
  println(["c", "d"] \join(sep = "-"))
}
"""
    let files = [ "text.nyx", text; "main.nyx", main ] |> List.map (fun (path, source) -> path, source.ReplaceLineEndings "\n")
    let outcome, _ = nanyxOnPackage files [ "run"; "{package}" ]
    assertRan "a, b\nc-d\n" outcome