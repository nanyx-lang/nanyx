module Nanyx.Compiler.Tests.Features.LambdaContexts

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A lambda's type carries the contexts it uses, which it requires where it is called: `{ n -> println(n) }` is
// `[Console] int -> ()`. A function that requires fewer contexts fits where one that requires more is expected.

let private mk =
    """
def mk: [Console] () -> ([Console] int -> int) = {
  { n ->
    println("side effect {n}")
    n
  }
}
"""

let private withMk (source: string) = $"{mk}{source}"

[<Fact>]
let ``A lambda's type carries the contexts it uses`` () =
    Assert.Equal("() -> ([Console] int -> int)", typeOf mk "mk")
    Assert.Equal(Some "[Console] int -> int", hoverType mk "{ n ->")

[<Fact>]
let ``A function that requires a context cannot be passed where a pure one is expected`` () =
    let code, text =
        singleError (
            withMk
                """
def runPure: (int -> int) -> int = { g -> g(5) }

def main: [Console] () -> int = { runPure(mk()) }
"""
        )
    Assert.Equal(DiagnosticCodes.ContextsNotAllowed.Code, code)
    Assert.Equal("mk()", text)

[<Fact>]
let ``A function that takes a context variable runs a lambda that requires a context`` () =
    compileClean (
        withMk
            """
def run: [c] ([c] int -> int) -> int = { g -> g(5) }

def main: [Console] () -> int = { run(mk()) }
"""
    )
    |> ignore

[<Fact>]
let ``Calling a function value requires the contexts its type says`` () =
    let code, text =
        singleError
            """
def call: ([Console] int -> int) -> int = { g -> g(5) }
"""
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Equal("g", text)

[<Fact>]
let ``A lambda that returns a function requiring a context must say so`` () =
    let code, _ =
        singleError
            """
def mk: [Console] () -> (int -> int) = {
  { n ->
    println("side effect {n}")
    n
  }
}
"""
    Assert.Equal(DiagnosticCodes.ContextsNotAllowed.Code, code)

[<Fact>]
let ``A context at a concrete type is settled where the lambda is made`` () =
    // The interpolation finds its `ToString(int)` where the lambda is made, so the lambda's type does not carry it.
    let source =
        """
def describe = { n: int -> "{n}" }
"""
    Assert.Equal("int -> string", typeOf source "describe")

[<Fact>]
let ``A function named as a value has its contexts in its type`` () =
    let source =
        """
def show: [Console] int -> () = { n -> println(n) }

def main: [Console] () -> () = {
  def f = show
  f(1)
}
"""
    Assert.Equal(Some "f: [Console] int -> ()", hoverType source "f(1)")

[<Fact>]
let ``println passes to list.map in a def that declares Console`` () =
    compileClean
        """
def main: [Console] list(int) -> list(()) = { xs -> xs \list.map(println) }

def each: [Console] list(int) -> list(int) = { xs ->
  xs \list.map { n ->
    println(n)
    n + 1
  }
}
"""
    |> ignore

[<Fact>]
let ``A lambda that requires Console cannot be mapped in a def that does not declare it`` () =
    let code, text =
        singleError
            """
def each: list(int) -> list(int) = { xs ->
  xs \list.map { n ->
    println(n)
    n + 1
  }
}
"""
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Equal("println", text)

[<Fact>]
let ``A function value that requires Console makes list.map require it`` () =
    let code, text =
        singleError
            """
def each: ([Console] int -> ()) -> list(()) = { g -> [1, 2] \list.map(g) }
"""
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Equal("list.map", text)

[<Fact>]
let ``A pure lambda passes to each of the prelude's higher-order functions`` () =
    compileClean
        """
def xs = [3, 1, 2]
def mapped = xs \list.map { x -> x + 1 }
def kept = xs \list.filter { x -> x > 1 }
def total = xs \list.fold(0, { acc, x -> acc + x })
def found = xs \list.find { x -> x == 2 }
def some = xs \list.any { x -> x > 2 }
def every = xs \list.all { x -> x > 0 }
def counted = xs \list.count { x -> x > 1 }
def sorted = xs \list.sortBy { x -> 0 - x }
def grouped = xs \list.groupBy { x -> x % 2 }
def flat = xs \list.flatMap { x -> [x, x] }
def indexed = xs \list.mapIndexed { i, x -> i + x }
def parts = xs \list.partition { x -> x > 1 }
def option = #some(1) \mapSome { x -> x + 1 }
def described = #some(1) \mapSomeOr("none", { x -> "{x}" })
def counts = map.fromList([("a", 1)]) \map.map { v -> v + 1 }
def odd = set.fromList(xs) \set.filter { x -> x % 2 == 1 }
def cell = memory { 1 }
"""
    |> ignore

[<Fact>]
let ``An unannotated higher-order function infers a context variable`` () =
    let source =
        """
def apply = { f, x -> f(x) }

def twice = { f, xs -> list.map(xs, f) }

def show: [Console] int -> () = { n -> println(n) }
"""
    Assert.Equal(Some "def apply: [κ] ([κ] α -> β), α -> β", hoverType source "apply =")
    Assert.Equal(Some "def twice: [κ] ([κ] α -> β), list(α) -> list(β)", hoverType source "twice =")

[<Fact>]
let ``Calling an inferred higher-order function with a function that requires Console requires it`` () =
    let code, text =
        singleError
            """
def apply = { f, x -> f(x) }

def run: ([Console] int -> ()) -> () = { g -> apply(g, 1) }
"""
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Equal("apply", text)

[<Fact>]
let ``Calling a member that declares a context requires it`` () =
    let source =
        """
context Log = (log: [Console] string -> ())

def heading: [Log] string -> () = { title -> log(title) }
"""
    let code, text = singleError source
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Equal("log", text)
    compileClean (
        source.Replace("def heading: [Log]", "def heading: [Log, Console]")
        + """
def main: [Console] () -> () = {
  use Log(log = { (s: string) -> println(s) })
  heading("hi")
}
"""
    )
    |> ignore
[<Fact>]
let ``A lambda does not require a context that a use inside it supplies`` () =
    let source =
        """
context Log = (log: string -> ())

def greet: [Log] string -> () = { name -> log("hello {name}") }

def nested = {
  { use Log(log = { m -> () }) in greet("inner") }
}

def blocky = {
  {
    use Log(log = { m -> () })
    greet("block")
  }
}

def before: [Log] () -> ([Log] () -> ()) = {
  {
    greet("first")
    use Log(log = { m -> () })
    greet("second")
  }
}
"""
    let source = source.ReplaceLineEndings "\n"
    Assert.Equal(Some "def nested: () -> () -> ()", hoverType source "nested")
    Assert.Equal(Some "def blocky: () -> () -> ()", hoverType source "blocky")

/// Two unannotated defs in a cycle: `a`'s lambda calls `b`, which is not inferred yet where the lambda is (#2590).
let private cycle (expected: string) =
    $"""
def {expected}

def a = {{ (n: int) ->
  if n == 0 then 0 else apply({{ x -> b(x) }}, n)
}}

def b = {{ (x: int) ->
  println("b")
  a(x - 1) + 1
}}
"""

[<Fact>]
let ``A lambda that calls a def in a cycle with its own requires the contexts that def does`` () =
    let source = cycle "apply: [c] ([c] int -> int), int -> int = { f, x -> f(x) }"
    Assert.Equal(Some "[Console] int -> int", hoverType source "{ x -> b")

[<Fact>]
let ``A lambda that calls a def in a cycle with its own cannot be given where a pure function is expected`` () =
    let code, text = singleError (cycle "apply: (int -> int), int -> int = { f, x -> f(x) }")
    Assert.Equal(DiagnosticCodes.ContextsNotAllowed.Code, code)
    Assert.Equal("b", text)

/// `a`'s lambda calls `b`, which writes its type and is in a cycle with `a`, so `a` is inferred first (#2610).
let private cycleWithWritten (apply: string) =
    $"""
def {apply}

def a = {{ (n: int) ->
  if n == 0 then 0 else apply({{ x -> b(x) }}, n)
}}

def b: [Console] int -> int = {{ x ->
  println("b")
  a(x - 1) + 1
}}
"""

[<Fact>]
let ``A lambda that calls a def that writes its type, in a cycle with its own, requires the contexts it writes`` () =
    let source = cycleWithWritten "apply: [c] ([c] int -> int), int -> int = { f, x -> f(x) }"
    Assert.Equal(Some "[Console] int -> int", hoverType source "{ x -> b")

[<Fact>]
let ``A lambda that calls a def that writes its type, in a cycle with its own, cannot be given where a pure function is expected`` () =
    let code, text = singleError (cycleWithWritten "apply: (int -> int), int -> int = { f, x -> f(x) }")
    Assert.Equal(DiagnosticCodes.ContextsNotAllowed.Code, code)
    Assert.Equal("{ x -> b(x) }", text)

// A lambda that uses a parameterised context's instance carries it in its type too, so it can't be given back where a
// pure function is expected, and an instance can't leave its `use` inside one (#4007).

/// The codes of `source`'s diagnostics.
let private codes (source: string) =
    (Compiler.compile (normalized source)).Diagnostics |> List.map _.Code

let private contextsNotAllowed = [ DiagnosticCodes.ContextsNotAllowed.Code ]

[<Fact>]
let ``A lambda that calls a parameterised context's member carries the instance`` () =
    let source =
        """context Hook(a) = (hook: a -> a)

def capture: [Hook(int)] () -> ([Hook(int)] int -> int) = { { x -> hook(x) } }"""
    Assert.Equal("() -> ([Hook(int)] int -> int)", typeOf source "capture")

[<Fact>]
let ``A lambda over a use's instance, holding a memory block's cell, can't be returned as a pure function`` () =
    let source =
        """context Hook(a) = (hook: a -> a)

def capture: [Hook(int)] () -> (int -> int) = { { x -> hook(x) } }

def counter: () -> (int -> int) = {
  memory {
    mut total = 0
    use Hook(hook = { x ->
      total := total + x
      total
    }) in capture()
  }
}"""
    Assert.Contains(DiagnosticCodes.ContextsNotAllowed.Code, codes source)

[<Fact>]
let ``A lambda that uses a parameterised context can't be a record's pure field`` () =
    let source =
        """context Hook(a) = (hook: a -> a)

type Handler = (f: int -> int)

def build: [Hook(int)] () -> Handler = { Handler(f = { x -> hook(x) }) }"""
    Assert.Equal<string list>(contextsNotAllowed, codes source)

[<Theory>]
[<InlineData("context Hook(a) = (hook: a -> a)")>]
[<InlineData("context Hook(a) = protected (hook: a -> a)")>]
[<InlineData("context Hook(a) = private (hook: a -> a)")>]
let ``A lambda that calls a function requiring a parameterised context can't be returned as a pure function`` (declaration: string) =
    let source =
        $"""{declaration}

def call: [Hook(a)] a -> a = {{ x -> hook(x) }}

def grab: [Hook(int)] () -> (int -> int) = {{ {{ x -> call(x) }} }}

def field: [Hook(int)] () -> (f: int -> int) = {{ (f = {{ x -> call(x) }}) }}"""
    Assert.Equal<string list>(contextsNotAllowed @ contextsNotAllowed, codes source)

[<Fact>]
let ``A scoped context's instance can't leave its use inside a lambda`` () =
    let source =
        """scoped context Key(a) = private (unlock: a -> a)

def open: [Key(a)] a -> a = { x -> unlock(x) }

def grab: [Key(int)] () -> (int -> int) = { { x -> open(x) } }"""
    Assert.Equal<string list>(contextsNotAllowed, codes source)

[<Fact>]
let ``A lambda that loads the instance its def was given with use doesn't require it`` () =
    let source =
        """context Hook(a) = (hook: a -> a)

def keep: [Hook(a)] a -> (() -> a) = { context h: Hook(a), x ->
  {
    use h
    hook(x)
  }
}"""
    Assert.Equal("[Hook(a)] a -> () -> a", typeOf source "keep")
