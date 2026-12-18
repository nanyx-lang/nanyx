module TranspilerWasmTests.Features.Contexts.RunUseDischarge

open Xunit
open TranspilerWasmTestHelpers

// A member a `use` gives a lambda that needs more contexts runs with the instances in scope at the `use` (#1054).

let private log =
    """
context Log = (log: string -> ())

def greet: [Log] string -> () = { name ->
  log("hello {name}")
}
"""

[<Fact>]
let ``Run - a use's member prints through the Console in scope where the use is written`` () =
    let source =
        log
        + """
@entry
def main = {
  use Log(
    log = { message ->
      println("")
      println(message)
    }
  )
  greet("world")
}
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "\nhello world\n"

[<Fact>]
let ``Run - a use's member calls the outer instance of the context it gives`` () =
    let source =
        log
        + """
def tagged: [Log] () -> () = {
  use Log(log = { m -> log("[app] {m}") })
  greet("world")
}

@entry
def main = {
  use Log(log = { m -> println(m) })
  tagged()
}
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "[app] hello world\n"


[<Fact>]
let ``Run - a use's member that requires Async prints through the Console in scope where the use is written`` () =
    let source =
        """context Nap = (nap: [Async] int -> ())

def go: [Async, Nap] () -> string = { _ ->
  nap(1)
  "done"
}

def faked = { _ ->
  use Nap(nap = { ms -> println("nap {ms}") })
  go()
}

println(faked())
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "nap 1\ndone\n"


[<Fact>]
let ``Run - a script's use statement runs its member with the Console of the top level`` () =
    let source = "context Greeter = (greet: string -> ())\n\nuse Greeter(greet = { name -> println(name) }) in greet(\"world\")\n"
    runSource source |> assertRan "world\n"

let private choose =
    """
context Choose = (choose: () -> bool)
context Move = (move: int -> int)

def chooser: [Choose] int -> int = { n -> if choose() then n else 1 }
"""

[<Fact>]
let ``Run - a use's member given by its name runs with the instance in scope where the use is written`` () =
    let source =
        choose
        + """
@entry
def main: [Console] () -> () = {
  use Choose(choose = { true })
  use Move(move = chooser)
  println("{move(5)}")
}
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "5\n"

[<Fact>]
let ``Run - a use's member given by its name runs with the instance the def around it requires`` () =
    let source =
        choose
        + """
def go: [Choose, Console] () -> () = {
  use Move(move = chooser)
  println("{move(7)}")
}

@entry
def main: [Console] () -> () = {
  use Choose(choose = { false })
  go()
}
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "1\n"

[<Fact>]
let ``Run - a for loop's body calls a function value with the instance a use in its memory block loads`` () =
    let source = """context Emit(b) = (emit: b -> ())

def each: list(int), ([Emit(int)] int -> ()) -> int = { xs, f ->
  memory {
    mut n = 0
    use Emit(int)(emit = { x -> n := n + 1 })
    for xs | x -> f(x)
    n
  }
}

println([1, 2, 3] \each { x -> emit(x) })
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "3\n"
[<Fact>]
let ``Run - a use's member starts a task that reads a Clock a use earlier in the same memory block loads`` () =
    // #3804: the memory block does not require `Clock`, which the task the member starts reads.
    let source = """import nanyx/clock as (Clock)

context Later = (startLater: [Async] ([Async, Clock] () -> int) -> ())

def run: [Async, Console] ([Async, Clock, Later] () -> ()) -> () = { body ->
  memory {
    mut pending = []
    use Clock(now = { _ -> Instant.epoch }, ticks = { _ -> 5ms }, sleep = { _ -> () })
    use Later(startLater = { work -> pending := [Async.start({ work() }), ...pending] })
    body()
    for pending | task -> println(Async.await(task))
  }
}

run({ startLater({ if ticks() == 5ms then 5 else 0 }) })
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "5\n"
[<Fact>]
let ``Run - a use's member that does not require Async given a lambda that waits stops there, with no internal error`` () =
    // The member is called through a context variable's instance, as a test's are, so it is a function value the
    // backend would otherwise hold as one that doesn't wait (#3491).
    let source =
        """context Store = (remove: int -> ())

def gone: [Store] int -> () = { n -> remove(n) }

def withStore: [Async, Clock, c] ([c, Store] () -> a) -> a = { block ->
  use Store(remove = { n -> sleep(1ms) })
  block()
}

println("start")
withStore { gone(1) }
println("after")
"""
    let outcome = runSource (source.ReplaceLineEndings "\n")
    Assert.Equal(1, outcome.ExitCode)
    Assert.Equal("start\n", outcome.StandardOutput)
    Assert.Contains("error NYX0227: ", outcome.StandardError)
    Assert.Contains("(deferred from compile time)", outcome.StandardError)
    Assert.DoesNotContain("NYX0302", outcome.StandardError)
