/// A context's member marked `@resumes(#once)` or `@resumes(#never)` captures the rest of the code its `use` handles
/// and gives it to its handler as a function (#4129, see docs/src/content/deep-dives/resuming-handlers.md). Each
/// program must print what it prints and leave no block allocated, inlined and not: no frame is leaked, and nothing a
/// frame keeps is freed twice. Those whose handled code waits run with every wait stopping once first too
/// (`WasmOptions.YieldAtEveryWait`).
module TranspilerWasmTests.Features.Contexts.RunResumingHandlers

open Xunit
open NyxCompiler
open Transpiler.Wasm.CodeGen
open TranspilerWasmTestHelpers

/// What `source` prints, with the blocks it left allocated, compiled with memory checks, inlined or not, and with every
/// wait stopping once when `yielding`. Any diagnostic fails.
let private run (inlining: bool) (yielding: bool) (source: string) =
    let typed =
        match Compiler.compile (withFinalNewline source) with
        | { Typed = Some typed; Diagnostics = [] } -> typed
        | result -> failwith $"""Compile error: {result.Diagnostics |> List.map _.Message |> String.concat "\n"}"""
    let options = { checkedOptions with Inline = inlining; YieldAtEveryWait = yielding }
    let wat = transpileTypedModuleWithOptions options typed |> fst
    match runCheckedHost [ "program" ] wat with
    | Ok (output, liveBlocks) -> output.ReplaceLineEndings "\n", liveBlocks
    | Error error -> failwith $"%A{error}"

/// Asserts that `source` prints `expected` and leaves nothing allocated, inlined and not.
let private assertRuns (expected: string) (source: string) =
    for inlining in [ true; false ] do
        Assert.Equal((normalized expected, 0), run inlining false source)

/// Asserts that `source`, whose handled code waits, prints `expected` and leaves nothing allocated, inlined and not,
/// run straight through and stopping at every wait.
let private assertRunsWaiting (expected: string) (source: string) =
    for inlining in [ true; false ] do
        for yielding in [ false; true ] do
            Assert.Equal((normalized expected, 0), run inlining yielding source)

/// A coroutine: `pause` gives the handler the rest of the handled code, which the handlers here keep in a `Step`.
let private coroutine =
    """context Coroutine = (
  answer: type
  @resumes(#once)
  pause: [c] (string, ([c] () -> answer)) -> answer
)

type Step = #paused(string, ([Console] () -> Step)) | #done(int)

def drive: [Console] Step -> int = {
  | #done(n) -> n
  | #paused(why, next) ->
    println("paused: {why}")
    drive(next())
}
"""

/// An early exit: `stop` gives the handler a continuation it may not resume, and the handler's value is the answer.
let private stopping =
    """context Stop = (
  answer: type
  @resumes(#never)
  stop: [c] (string, ([c] undefined -> answer)) -> answer
)
"""

[<Fact>]
let ``A handler that resumes its continuation at once gives the call its value`` () =
    assertRuns
        "asked first\nasked second\n11\n"
        """context Ask = (
  answer: type
  @resumes(#once)
  ask: [c] (string, ([c] int -> answer)) -> answer
)

def total: [Ask(a), Console] () -> int = {
  ask("first") + ask("second")
}

println(use Ask(ask = { question, k -> println("asked {question}"); k(string.length(question)) }) in total())"""

[<Fact>]
let ``A continuation kept by its handler runs the rest of the handled code when it is resumed`` () =
    assertRuns
        "start\npaused: one\npaused: inner 1\npaused: inner 2\npaused: loop 10\npaused: loop 20\nend\n6\n"
        (coroutine
         + """
def inner: [Coroutine(a), Console] int -> int = { n ->
  pause("inner {n}")
  n * 2
}

def work: [Coroutine(a), Console] () -> int = {
  println("start")
  pause("one")
  def total = inner(1) + inner(2)
  for [10, 20] | n -> pause("loop {n}")
  println("end")
  total
}

def first: Step = use Coroutine(pause = { why, k -> #paused(why, { k(()) }) }) in #done(work())
println(drive(first))""")

[<Fact>]
let ``A use statement handles the statements after it`` () =
    assertRuns
        "before\npaused: one\nafter\n3\n"
        (coroutine
         + """
def work: [Coroutine(a), Console] () -> int = {
  pause("one")
  println("after")
  3
}

def start: [Console] () -> Step = {
  println("before")
  use Coroutine(pause = { why, k -> #paused(why, { k(()) }) })
  def done = work()
  #done(done)
}

println(drive(start()))""")

[<Fact>]
let ``A continuation that is dropped without being resumed frees the frames it holds`` () =
    assertRuns
        "paused: number 1\n"
        (coroutine
         + """
def work: [Coroutine(a), Console] () -> int = {
  def kept = [1, 2, 3]
  for kept | n -> pause("number {n}")
  println("never printed {kept}")
  list.length(kept)
}

def first: Step = use Coroutine(pause = { why, k -> #paused(why, { k(()) }) }) in #done(work())
match first
  | #done(n) -> println("done {n}")
  | #paused(why, _) -> println("paused: {why}")""")

[<Fact>]
let ``A continuation resumed a second time crashes, with its stack`` () =
    let outcome =
        runSource (
            coroutine
            + """
def work: [Coroutine(a), Console] () -> int = {
  pause("one")
  println("after one")
  7
}

def first: Step = use Coroutine(pause = { why, k -> #paused(why, { k(()) }) }) in #done(work())
match first
  | #done(n) -> println("done {n}")
  | #paused(_, next) ->
    next()
    println("again")
    next()
    println("not reached")"""
        )
    Assert.Equal("after one\nagain\n", outcome.StandardOutput.ReplaceLineEndings "\n")
    Assert.NotEqual(0, outcome.ExitCode)
    Assert.Contains("crash: This continuation can't be resumed: it was resumed already, or its member never resumes", outcome.StandardError)
    Assert.Contains("<top level> (", outcome.StandardError)

[<Fact>]
let ``A member that never resumes ends the handled code with its handler's value`` () =
    assertRuns
        "stopped: bottom\nstopped: found 3 after [1, 2, 3]\nfinished 0\n"
        (stopping
         + """
def deep: [Stop(a), Console] int -> int = { n ->
  if n == 0 then stop("bottom") else deep(n - 1) + 1
}

def search: [Stop(a), Console] list(int) -> int = { items ->
  def kept = [1, 2, 3]
  for items | n -> if n > 2 then stop("found {n} after {kept}")
  0
}

println(use Stop(stop = { why, k -> "stopped: {why}" }) in "finished {deep(5)}")
println(use Stop(stop = { why, k -> "stopped: {why}" }) in "finished {search([1, 2, 3, 4])}")
println(use Stop(stop = { why, k -> "stopped: {why}" }) in "finished {search([1])}")""")

[<Fact>]
let ``Resuming the continuation of a member that never resumes crashes`` () =
    let outcome =
        runSource
            """context Stop = (
  answer: type
  @resumes(#never)
  stop: [c] (string, ([c] int -> answer)) -> answer
)

def one: [Stop(a)] int -> int = { n -> stop("bottom") + n }

println(use Stop(stop = { why, k -> k(1) }) in one(5))"""
    Assert.NotEqual(0, outcome.ExitCode)
    Assert.Contains("crash: This continuation can't be resumed: it was resumed already, or its member never resumes", outcome.StandardError)

[<Fact>]
let ``A handler is a named function, under a signature that declares what it requires`` () =
    assertRuns
        "asked q\n7\n"
        """context Ask = (
  answer: type
  @resumes(#once)
  ask: [c] (string, ([c] int -> answer)) -> answer
)

def one: [Ask(a), Console] int -> int = { n -> ask("q") + n }

def onAsk: [Console] (string, ([Console] int -> int)) -> int = { question, k ->
  println("asked {question}")
  k(2)
}

def run: [Console] () -> int = {
  use Ask(ask = onAsk) in one(5)
}

println(run())"""

[<Fact>]
let ``The code a handler handles calls the member of a handler around it`` () =
    assertRuns
        "asked first\ngot 5\nasked second\ntotal 22\nasked first\ngot 5\nstopped: too big: 5\n"
        (stopping
         + """
context Ask = (
  answer: type
  @resumes(#once)
  ask: [c] (string, ([c] int -> answer)) -> answer
)

def inner: [Ask(a), Stop(b), Console] int -> int = { limit ->
  def x = ask("first")
  println("got {x}")
  if x > limit then stop("too big: {x}")
  def y = ask("second")
  x + y
}

def run: [Console] int -> string = { limit ->
  use Stop(stop = { why, k -> "stopped: {why}" })
  use Ask(ask = { question, k -> println("asked {question}"); k(string.length(question)) })
  def total = inner(limit) * 2
  "total {total}"
}

println(run(10))
println(run(3))""")

/// The functions the programs wait through: `call` calls the function it is given, which can wait.
let private waiting =
    """import nanyx/async as (Async)

def call: [Async] ([Async] () -> a) -> a = { f -> f() }

context Coroutine = (
  answer: type
  @resumes(#once)
  pause: [c] (string, ([c] () -> answer)) -> answer
)

type Step = #paused(string, ([Console, Async] () -> Step)) | #done(int)

def work: [Coroutine(a), Console, Async] string -> int = { name ->
  println("{name} starts")
  def first = call({ 1 })
  pause("{name} one")
  def kept = [first, call({ 2 })]
  for kept | n -> pause("{name} loop {n}")
  list.length(kept) + call({ 3 })
}

def drive: [Console, Async] Step -> int = {
  | #done(n) -> n
  | #paused(why, next) ->
    println("paused: {why}")
    call({ 0 }) + drive(next())
}
"""

[<Fact>]
let ``A wait in handled code reaches the scheduler, and the code carries on under its handler`` () =
    assertRunsWaiting
        "a starts\npaused: a one\npaused: a loop 1\npaused: a loop 2\n5\n"
        (waiting
         + """
def first: Step = use Coroutine(pause = { why, k -> #paused(why, { k(()) }) }) in #done(work("a"))
println(drive(first))""")

[<Fact>]
let ``A capture in a task reaches the handler in that task`` () =
    assertRunsWaiting
        "10\n"
        (waiting
         + """
def quiet: [Async] string -> int = { name ->
  use Console(write = { _ -> () }, writeError = { _ -> () }, readLine = { #endOfInput }, readToEnd = { #endOfInput }, flush = { () })
  drive(use Coroutine(pause = { why, k -> #paused(why, { k(()) }) }) in #done(work(name)))
}

def both = { _ ->
  def one = start! quiet("a")
  def two = start! quiet("b")
  await(one) + await(two)
}

println(both(()))""")

[<Fact>]
let ``A member that takes more than three arguments is not supported yet, at the call`` () =
    let source =
        """context Wide = (
  answer: type
  @resumes(#once)
  wide: [c] (int, int, int, int, ([c] int -> answer)) -> answer
)

def four: [Wide(a)] () -> int = {
  wide(1, 2, 3, 4)
}
"""
    let result = Compiler.compile (normalized source)
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    match tryTranspileTypedModuleToWat result.Typed.Value with
    | Ok _ -> failwith "Expected the backend to fail"
    | Error diagnostic ->
        Assert.Equal(DiagnosticCodes.UnsupportedByBackend.Code, diagnostic.Code)
        Assert.Equal("It can't compile a call of 'wide', a member that captures its continuation and takes more than three arguments, yet", diagnostic.Message)
        Assert.Equal(7, diagnostic.Span.Value.StartLine)
