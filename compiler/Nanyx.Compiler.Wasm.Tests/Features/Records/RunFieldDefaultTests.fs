/// Defaults on the named fields of a `type` (#3387), filled in where a literal or a constructor call leaves them out.
module TranspilerWasmTests.Features.Records.RunFieldDefaults

open System.IO
open Xunit
open TranspilerWasmTestHelpers

let private options =
    """type Options = (url: string, timeout: int = 30, tags: list(string) = ["web"])

def show: Options -> string = { o -> "{o.url} {o.timeout} {o.tags}" }
"""

[<Fact>]
let ``Run - a constructor fills in the fields it leaves out, and takes those it gives`` () =
    let source =
        normalized (
            options
            + """
println(show(Options(url = "a")))
println(show(Options(url = "b", timeout = 5)))
println(show(Options(url = "c", timeout = 1, tags = [])))
"""
        )
    runSource source |> assertRan "a 30 [web]\nb 5 [web]\nc 1 []\n"

[<Fact>]
let ``Run - a literal in a def annotated with the type is filled in`` () =
    let source =
        normalized (
            options
            + """
def o: Options = (url = "a", tags = ["x", "y"])

println(show(o))
"""
        )
    runSource source |> assertRan "a 30 [x, y]\n"

[<Fact>]
let ``Run - literals nested in a list and a tag where the type is expected are filled in`` () =
    let source =
        normalized (
            options
            + """
type Config = (all: list(Options), picked: #some(Options) | #none)

def c: Config = (all = [(url = "a"), (url = "b", timeout = 2)], picked = #some((url = "p")))

for c.all | o -> println(show(o))

match c.picked
  | #some(o) -> println(show(o))
  | #none -> println("none")
"""
        )
    runSource source |> assertRan "a 30 [web]\nb 2 [web]\np 30 [web]\n"

[<Fact>]
let ``Run - a constructor with a spread fills in only what the spread doesn't give`` () =
    let source =
        normalized (
            options
            + """
def o = Options(url = "a", timeout = 5, tags = [])
def partial = (url = "p")

println(show(Options(...o, url = "b")))
println(show(Options(...partial, timeout = 7)))
"""
        )
    runSource source |> assertRan "b 5 []\np 7 [web]\n"

[<Fact>]
let ``Run - a generic type's default is filled in at the type it is used at`` () =
    let source =
        normalized
            """type Box(a) = (label: string, items: list(a) = [])

def b: Box(int) = (label = "b")
def c = Box(label = "c", items = ["x"])

println("{b.label} {b.items} {c.items}")
"""
    runSource source |> assertRan "b [] [x]\n"

[<Fact>]
let ``A default is evaluated each time it is filled in`` () =
    // The default counts down from 2,000, much more work than making the record: two records filled in do about twice
    // the work of one. A default evaluated once and shared would make the second nearly free.
    let source =
        normalized
            """def countUp: int, list(int) -> list(int) = { n, acc ->
  if n == 0 then acc else countUp(n - 1, [n, ...acc])
}

type Counts = (label: string, counts: list(int) = countUp(2000, []))

def one: int -> int = { n -> list.length(Counts(label = "a").counts) + n }

def two: int -> int = { n -> list.length(Counts(label = "a").counts) + list.length(Counts(label = "b").counts) + n }
"""
    use program = instantiateWasm source []
    Assert.Equal(2000, program.Call("one", 0))
    Assert.Equal(4000, program.Call("two", 0))
    let one, two = float (program.Work("one", 0)), float (program.Work("two", 0))
    Assert.True(two / one > 1.8, $"Two records took {two} fuel, and one {one}")

[<Fact>]
let ``Run - a default that calls a private def of its module is filled in from a module that imports the type`` () =
    let options =
        """
module options

def base = 25

def bump: int -> int = { n -> n + base }

export type Options = (url: string, timeout: int = bump(5))
"""
    let main =
        """
module main

import options

@entry
def main = {
  def a = Options(url = "a")
  def b: Options = (url = "b")
  println("{a.timeout} {b.timeout}")
}
"""
    let files = [ "options.nyx", options; "main.nyx", main ] |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n")
    let outcome, _ = nanyxOnPackage files [ "run"; "{package}" ]
    assertRan "30 30\n" outcome

[<Fact>]
let ``Run - a default that calls a private def of its package is filled in from another package`` () =
    use directory = new TempDirectory()
    directory.Write "util/util.nyxp" """(package = (name = "acme.util", version = "0.1.0"))"""
    directory.Write
        "util/options.nyx"
        """export module options

def base = 25

def bump: int -> int = { n -> n + base }

export type Options = (url: string, timeout: int = bump(5))
"""
    directory.Write
        "app/app.nyxp"
        $"""(
  package = (name = "app", version = "0.1.0")
  dependencies = [(package = "acme.util", from = #path("../util"))]
  {consoleHostEntry}
)
"""
    directory.Write
        "app/main.nyx"
        """module main

import acme.util/options

@entry
def main = {
  def a = Options(url = "a")
  def b: Options = (url = "b")
  println("{a.timeout} {b.timeout}")
}
"""
    assertRan "30 30\n" (nanyxIn (Path.Combine(directory.Path, "app")) [ "run" ])

[<Fact>]
let ``Run - a default of a field typed with a dimension alone is filled in at the storage its literal gives`` () =
    // `timeout: Time`, not `Time(int)`: the default's function is generic in the storage, as its literal is, so the field
    // takes the storage the literal would where it is filled in: an `int` for `30s`, a `float` for `0.5ns` (#3532).
    let source =
        normalized """type W = (url: string, timeout: Time = 30s, short: Time = 0.5ns)

def o = W(url = "x")
println(o.timeout)
println(o.short)
def p: W = (url = "y")
println(p.timeout)
def q = W(url = "z", timeout = 1.5s)
println(q.timeout)
"""
    runSource source |> assertRan "30s\n0.5ns\n30s\n1500ms\n"
