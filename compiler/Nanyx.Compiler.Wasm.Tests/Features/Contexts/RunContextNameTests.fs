/// A lambda that names the instance of a context it is given, `context l`, and loads it again with `use l` (#1445).
module TranspilerWasmTests.Features.Contexts.ContextNames

open Xunit
open TranspilerWasmTestHelpers

let private log = """context Log = (log: string -> ())

def inner: [Log] () -> () = { log("from inner") }
"""

[<Fact>]
let ``Run - a def shadows its Log with a use, then loads its own again with use l`` () =
    let source =
        log
        + """
def run: [Log] () -> () = { context l ->
  use Log(log = { m -> log("[shadowed] {m}") })
  inner()
  use l
  inner()
}

def main = {
  use Log(log = { m -> println(m) })
  run()
}

main()
"""
    runSource source |> assertRan "[shadowed] from inner\nfrom inner\n"

[<Fact>]
let ``Run - use l in, and an inner lambda that captures l to use it`` () =
    let source =
        log
        + """
def run: [Log] () -> () = { context l ->
  use Log(log = { m -> log("[shadowed] {m}") })
  def again = { use l in inner() }
  again()
  use l in log("direct")
}

def main = {
  use Log(log = { m -> println(m) })
  run()
}

main()
"""
    runSource source |> assertRan "from inner\ndirect\n"

[<Fact>]
let ``Run - a lambda passed to a handler names the contexts the handler gives it`` () =
    let source =
        log
        + """
context Tick = (tick: () -> ())

def withBoth: [Console, c] ([Log, Tick, c] int -> ()) -> () = { f ->
  use Log(log = { m -> println("handler: {m}") })
  use Tick(tick = { println("tick") })
  f(1)
}

def main = {
  withBoth { context t: Tick, context g: Log, n ->
    use Log(log = { m -> () })
    use g
    inner()
    use t in tick()
  }
}

main()
"""
    runSource source |> assertRan "handler: from inner\ntick\n"

[<Fact>]
let ``Run - a def shadows its Show(int) with a use, then loads its own again with use s`` () =
    // An instance of a parameterised context can be named too (#1870).
    let source =
        """context Show(a) = (show: a -> string)

def describe: [Show(int)] int -> string = { n -> Show(int).show(n) }

def run: [Show(int), Console] int -> () = { context s: Show(int), n ->
  use Show(int)(show = { m -> "shadowed {m}" })
  println(describe(n))
  use s
  println(describe(n))
}

def main = {
  use Show(int)(show = { m -> "#{m}" })
  run(4)
}

main()
"""
    runSource source |> assertRan "shadowed 4\n#4\n"

[<Fact>]
let ``Run - an inner lambda loads with use h the instance of a context with parameters its def names, at the def's own type`` () =
    // The def is generic in `a`, so the instance the lambda loads, `Hook(a)`, is left open where it is written: its
    // members are names, bound as they are, not a value the backend evaluates.
    let source =
        """context Hook(a) = (hook: a -> a)

def keep: [Hook(a)] a -> (() -> a) = { context h: Hook(a), x ->
  {
    use h
    hook(x)
  }
}

def main = {
  use Hook(int)(hook = { x -> x * 10 })
  def f = keep(4)
  println(f())
}

main()
"""
    runSource source |> assertRan "40\n"

/// Handlers of a plain context and of one with a parameter, for the tests below.
let private handlers = """context Db = (ask: () -> int)

def with: [c] int, ([c, Db] () -> a) -> a = { n, f -> use Db(ask = { n }) in f() }

context Show(a) = (show: a -> string)

def showing: [c] string, ([c, Show(int)] () -> a) -> a = { mark, f ->
  use Show(int)(show = { n -> "{mark}{n}" }) in f()
}

def asked: [Db] () -> int = { ask() }
"""

[<Fact>]
let ``Run - a lambda that names the context it is given and doesn't use it is given it`` () =
    let source =
        handlers
        + """
def main = {
  with(1) { context a: Db -> println("plain") }
  showing("#") { context s: Show(int) -> println("parameterised") }
}

main()
"""
    runSource source |> assertRan "plain\nparameterised\n"

[<Fact>]
let ``Run - handlers of one context within each other, each instance loaded by its name`` () =
    let source =
        handlers
        + """
def main = {
  with(1) { context first: Db ->
    with(2) { context second: Db ->
      def a = use first in asked()
      def b = use second in ask()
      println("{a} {b} {asked()}")
    }
  }

  showing("#") { context first: Show(int) ->
    showing("$") { context second: Show(int) ->
      def a = use first in show(1)
      def b = use second in show(2)
      println("{a} {b}")
    }
  }
}

main()
"""
    runSource source |> assertRan "1 2 2\n#1 $2\n"
