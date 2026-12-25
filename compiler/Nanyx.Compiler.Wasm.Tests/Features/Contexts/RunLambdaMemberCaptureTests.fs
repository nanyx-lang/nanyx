/// A lifted lambda captures the context members of its owner and of the `use`s in scope only when it may call them
/// (#934).
module TranspilerWasmTests.Features.Contexts.LambdaMemberCaptures

open System
open Xunit
open TranspilerWasmTestHelpers

/// The text of the one lifted lambda in `wat`, up to its export.
let private lambdaText (wat: string) =
    let lambdas = Text.RegularExpressions.Regex.Matches(wat, @"\(func \$([\w/:]+\$lambda\d+) ")
    Assert.Equal(1, lambdas.Count)
    let name = lambdas.[0].Groups.[1].Value
    wat.Substring(lambdas.[0].Index, wat.IndexOf($"(export \"{name}\"", lambdas.[0].Index) - lambdas.[0].Index)

[<Fact>]
let ``A lambda in a function that requires a context captures none of its members when it names none`` () =
    let source = """context Greet = (greet: string -> string)

def shout: [Greet] list(string) -> list(string) = { names ->
  names \list.map({ s -> s ++ "!" }) \list.map(greet)
}

def hello = { s -> "hi " ++ s }

@entry
def main = {
  use Greet(greet = hello)
  for shout(["a", "b"]) | s -> println(s)
}
"""
    Assert.DoesNotContain("__ctx", lambdaText (transpileWat source))
    runSource source |> assertRan "hi a!\nhi b!\n"

[<Fact>]
let ``A lambda in a function that requires a context captures the member it names`` () =
    let source = """context Greet = (greet: string -> string)

def shout: [Greet] list(string) -> list(string) = { names ->
  names \list.map({ s -> greet(s) ++ "!" })
}

def hello = { s -> "hi " ++ s }

@entry
def main = {
  use Greet(greet = hello)
  for shout(["a", "b"]) | s -> println(s)
}
"""
    Assert.Contains("__ctx_Greet_greet", lambdaText (transpileWat source))
    runSource source |> assertRan "hi a!\nhi b!\n"

[<Fact>]
let ``A lambda after a use captures none of its members when it names none`` () =
    let source = """context Greet = (greet: string -> string)

def hello = { s -> "hi " ++ s }

@entry
def main = {
  use Greet(greet = hello)
  def marked = ["a", "b"] \list.map({ s -> s ++ "?" })
  for marked | s -> println(greet(s))
}
"""
    Assert.DoesNotContain("__use_", lambdaText (transpileWat source))
    runSource source |> assertRan "hi a?\nhi b?\n"

// A lambda inside one each call passes a parameterised context at a type variable of its owner's, `Emit(a)` in a
// `list.build` block of a function generic in `a`, captures the context's members from it (#3755).
[<Fact>]
let ``Run - a lambda inside a block passed a context at a type variable captures its members`` () =
    let source =
        """
context Shout(a) = (shout: a -> ())

def shouted: [c] ([c, Shout(a)] () -> ()) -> list(a) = { block ->
  list.build {
    use Shout(shout = { s -> emit(s) }) in block()
  }
}

def twice: list(a) -> list(a) = { xs ->
  list.build {
    def each = { x ->
      emit(x)
      emit(x)
    }
    for xs | x -> each(x)
  }
}

println(shouted { shout(1); shout(2) })
println(twice(["a", "b"]))
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "[1, 2]\n[a, a, b, b]\n"

// A lambda passed a context's members doesn't capture the locals a `use` statement around it loaded them from, so a
// lambda inside it that calls nothing of the context doesn't either: it had been given a local that isn't in scope
// there (#4123).
[<Fact>]
let ``Run - a lambda inside one passed a use statement's context doesn't capture the instance`` () =
    let source =
        """
def wrap: [c] ([c] () -> a) -> a = { block -> block() }

def stamp: [Clock, Console] () -> () = { println(now()) }

def demo: [Console] () -> () = {
  use Clock(now = { Instant.epoch }, ticks = { 0ns }, sleep = { _ -> () })

  wrap {
    wrap { println("plain") }
    wrap { stamp() }
  }
}

demo()
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "plain\n1970-01-01T00:00:00Z\n"
