/// A context's member marked `@resumes(#many)` gives its handler a continuation it may resume more than once (#4130,
/// see docs/src/content/deep-dives/resuming-handlers.md): a resume copies the frames when something else holds the
/// continuation, and runs them in place when nothing does. Each program must print what it prints and leave no block
/// allocated, inlined and not: no copy is leaked, and nothing two copies keep is freed twice.
module TranspilerWasmTests.Features.Contexts.RunManyResumptions

open Xunit
open NyxCompiler
open Transpiler.Wasm.CodeGen
open TranspilerWasmTestHelpers

/// `source` compiled with memory checks, inlined or not. Any diagnostic fails.
let private compiled (inlining: bool) (source: string) =
    let typed =
        match Compiler.compile (withFinalNewline source) with
        | { Typed = Some typed; Diagnostics = [] } -> typed
        | result -> failwith $"""Compile error: {result.Diagnostics |> List.map _.Message |> String.concat "\n"}"""
    transpileTypedModuleWithOptions { checkedOptions with Inline = inlining } typed |> fst

/// Asserts that `source` prints `expected` and leaves nothing allocated, inlined and not.
let private assertRuns (expected: string) (source: string) =
    for inlining in [ true; false ] do
        match runCheckedHost [ "program" ] (compiled inlining source) with
        | Ok (output, liveBlocks) -> Assert.Equal((normalized expected, 0), (output.ReplaceLineEndings "\n", liveBlocks))
        | Error error -> failwith $"%A{error}"

/// How many blocks `source` allocates, compiled inlined or not, having left none allocated.
let private allocations (inlining: bool) (source: string) =
    use program = instantiateWat (compiled inlining source) []
    Assert.Equal(0, program.LiveBlocks)
    program.Allocations

/// `Choose`, whose handlers here resume the handled code once for each option and join what each run gives.
let private choose =
    """context Choose = (
  answer: type
  @resumes(#many)
  choose: [c] (list(int), ([c] int -> answer)) -> answer
)
"""

[<Fact>]
let ``A handler that resumes for each choice gives every result of code that chooses twice, several functions deep`` () =
    choose
    + """
def pick: [Choose] () -> int = { choose([1, 2, 3]) }

def tens: [Choose] () -> int = { pick() * 10 }

def pair: [Choose] () -> string = {
  def a = tens()
  def b = pick()
  "{a + b}"
}

def all: () -> list(string) = {
  use Choose(choose = { options, k -> list.flatMap(options, { o -> k(o) }) }) in [pair()]
}

println(all())
"""
    |> assertRuns "[11, 12, 13, 21, 22, 23, 31, 32, 33]\n"

[<Fact>]
let ``A continuation resumed once, where its handler ends, makes no copy of its frames`` () =
    // The handler's last call is the resume, so nothing else holds the continuation, and its frames run in place: the
    // program allocates what it does with a member that resumes at most once.
    let source (resumption: string) =
        $"""context Choose = (
  answer: type
  @resumes(#{resumption})
  choose: [c] (list(int), ([c] int -> answer)) -> answer
)

def pair: [Choose] () -> int = {{
  def a = choose([1, 2, 3])
  def b = choose([4, 5])
  a + b
}}

def first: () -> int = {{
  use Choose(choose = {{ options, k -> k(7) }}) in pair()
}}

println(first())
"""
    assertRuns "14\n" (source "many")
    for inlining in [ true; false ] do
        Assert.Equal(allocations inlining (source "once"), allocations inlining (source "many"))

[<Fact>]
let ``A continuation its handler still holds when it resumes is copied`` () =
    // The handler adds to what the resume gives, so it holds the continuation while the handled code runs on.
    let source (after: string) =
        choose
        + $"""
def pair: [Choose] () -> int = {{
  def a = choose([1, 2, 3])
  def b = choose([4, 5])
  a + b
}}

def first: () -> int = {{
  use Choose(choose = {{ options, k -> k(7){after} }}) in pair()
}}

println(first())
"""
    assertRuns "14\n" (source " + 0")
    let held, last = allocations false (source " + 0"), allocations false (source "")
    Assert.True(held > last, $"Expected more than {last} allocations, got {held}")

[<Fact>]
let ``A frame that holds a reuse token is copied without it`` () =
    // `bump` takes its list apart before it chooses and builds one after, in the cell it took apart where it can: the
    // first run of a continuation has the cell, and a copy allocates its own.
    choose
    + """
def bump: [Choose] list(int) -> list(int) = {
  | [] -> []
  | [h, ...t] ->
    def c = choose([1, 2])
    [h + c, ...bump(t)]
}

def all: () -> list(list(int)) = {
  use Choose(choose = { options, k -> list.flatMap(options, { o -> k(o) }) }) in [bump([10, 20])]
}

println(all())
"""
    |> assertRuns "[[11, 21], [11, 22], [12, 21], [12, 22]]\n"

[<Fact>]
let ``A cell the handled code changes is one cell for every resumption`` () =
    // Each run adds to what the runs before it left: [1 + 10, 11 + 20, 31 + 2 + 10, 43 + 20]. A cell no lambda
    // captures would be a local of the frame otherwise, which each copy would have its own of.
    choose
    + """
println(memory {
  use Choose(choose = { options, k -> list.flatMap(options, { o -> k(o) }) })
  mut n = 0
  def c = choose([1, 2])
  n := n + c
  def d = choose([10, 20])
  n := n + d
  [n]
})
"""
    |> assertRuns "[11, 31, 43, 63]\n"

[<Fact>]
let ``So is a cell a lambda captures`` () =
    choose
    + """
println(memory {
  use Choose(choose = { options, k -> list.flatMap(options, { o -> k(o) }) })
  mut n = 0
  def add = { x -> n := n + x }
  add(choose([1, 2]))
  add(choose([10, 20]))
  [n]
})
"""
    |> assertRuns "[11, 31, 43, 63]\n"

[<Fact>]
let ``A cell declared before the handler is the one cell too`` () =
    choose
    + """
println(memory {
  mut n = 0
  use Choose(choose = { options, k -> list.flatMap(options, { o -> k(o) }) })
  def c = choose([1, 2])
  n := n + c
  def d = choose([10, 20])
  n := n + d
  [n]
})
"""
    |> assertRuns "[11, 31, 43, 63]\n"

[<Fact>]
let ``What a workflow defers runs once for each resumption of the rest of its block`` () =
    choose
    + """
context Cleanup = (
  @customKeywordType(#bindF)
  defer: [c] (([c] () -> ()), ([c] () -> list(int))) -> list(int)
  return: list(int) -> list(int)
)

def cleaning: [c] ([Cleanup, c] () -> list(int)) -> list(int) = { block ->
  use Cleanup(
    defer = { cleanUp, continue ->
      def result = continue(())
      cleanUp()
      result
    }
    return = { value -> value }
  ) in block()
}

def pick: [Choose] () -> int = { choose([1, 2]) }

def all = {
  use Choose(choose = { options, k -> list.flatMap(options, { o -> k(o) }) })
  cleaning {
    defer! println("cleaned up")
    println("working")
    def c = pick()
    println("chose {c}")
    return [c]
  }
}

println(all())
"""
    // Inlined only: the builder's block is a lambda that can stop, which isn't compiled as a function value of the
    // member's type yet (#4146).
    |> fun source ->
        match runCheckedHost [ "program" ] (compiled true source) with
        | Ok (output, liveBlocks) ->
            Assert.Equal(("working\nchose 1\ncleaned up\nchose 2\ncleaned up\n[1, 2]\n", 0), (output.ReplaceLineEndings "\n", liveBlocks))
        | Error error -> failwith $"%A{error}"

[<Fact>]
let ``A handler inside a memory block resumes more than once within it`` () =
    choose
    + """
println(memory {
  mut n = 0
  n := 3
  use Choose(choose = { options, k -> list.flatMap(options, { o -> k(o) }) }) in [choose([1, 2]) + n]
})
"""
    |> assertRuns "[4, 5]\n"
