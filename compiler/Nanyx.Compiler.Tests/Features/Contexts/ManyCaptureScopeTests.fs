module Nanyx.Compiler.Tests.Features.ManyCaptureScopes

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A call that supplies a scoped context, a `memory` block or `Async.concurrent`, ends once, so its block can't require
// a context with a member that may resume its continuation more than once (#4130, see `ScopedCalls`): the member's
// handler is outside the call, and each resume after the first would end the call again.

let private choose =
    """context Choose = (
  answer: type
  @resumes(#many)
  choose: [c] (list(int), ([c] int -> answer)) -> answer
)

def pick: [Choose] () -> int = { choose([1, 2]) }
"""

let private messageFor (callee: string) =
    $"The block of this '{callee}' call requires 'Choose', whose member 'choose' may resume its continuation more than once, and a call of '{callee}' can't end more than once: call 'choose' outside the '{callee}' call, or handle 'Choose' with a `use` inside it"

/// Asserts that the one diagnostic of `source` is the error, at the call of `callee`.
let private assertRefusedAt (callee: string) (source: string) =
    let code, message, text = onlyDiagnostic (normalized source)
    Assert.Equal((DiagnosticCodes.CaptureAcrossScopedCall.Code, messageFor callee), (code, message))
    Assert.StartsWith(callee + " {", text)

[<Fact>]
let ``A call of a member that resumes more than once in a memory block is an error at the block`` () =
    let source =
        choose
        + """
def total: [Choose] () -> int = {
  memory {
    mut n = 0
    n := choose([1, 2])
    n
  }
}
"""
    assertRefusedAt "memory" source

[<Fact>]
let ``A call of a def that requires the member's context is one too`` () =
    let source =
        choose
        + """
def total: [Choose] () -> int = {
  memory {
    mut n = 0
    n := pick()
    n
  }
}
"""
    assertRefusedAt "memory" source

[<Fact>]
let ``So is one in the block of Async.concurrent`` () =
    let source =
        choose
        + """
def total: [Choose, Async] () -> int = {
  Async.concurrent {
    pick()
  }
}
"""
    assertRefusedAt "Async.concurrent" source

[<Fact>]
let ``A capture outside the block, and a handler inside it, are fine`` () =
    let source =
        choose
        + """
def after: [Choose] () -> int = {
  def total = memory {
    mut n = 0
    n := 5
    n
  }
  total + choose([1, 2])
}

def within: () -> list(int) = {
  memory {
    mut n = 0
    n := 3
    use Choose(choose = { options, k -> list.flatMap(options, { o -> k(o) }) }) in [pick() + n]
  }
}
"""
    compileClean (normalized source) |> ignore

[<Fact>]
let ``A member that resumes at most once may capture across a memory block`` () =
    let source =
        """context Ask = (
  answer: type
  @resumes(#once)
  ask: [c] (string, ([c] int -> answer)) -> answer
)

def total: [Ask] () -> int = {
  memory {
    mut n = 0
    n := ask("how many")
    n
  }
}
"""
    compileClean (normalized source) |> ignore
