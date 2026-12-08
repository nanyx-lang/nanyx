/// A context member generic in a context variable of its own, as a workflow's `bind` or `Proc`'s `try` is, has a
/// version that waits, with the variable holding `Async`, beside the one that doesn't: a call whose continuation waits
/// calls that one, so that it waits for the continuation (#3506, see docs/src/content/deep-dives/context-calls.md).
module TranspilerWasmTests.Features.Async.WaitingMember

open System.Text.RegularExpressions
open Xunit
open TranspilerWasmTestHelpers

/// A workflow context whose `bind` takes a continuation that requires whatever its context variable holds, run by a
/// `use` of a lambda, and a function that calls `bind` through a lambda it gives `each`, which captures the member.
let private flow =
    """context Flow = (
  bind: [c] (int, ([c] int -> int)) -> int
)

def flowing: [c] ([Flow, c] () -> int) -> int = { block ->
  use Flow(bind = { n, k -> k(n) })
  block()
}

def each: [c] list(int), ([c] int -> int) -> int = { xs, f ->
  match xs
    | [] -> 0
    | [x, ...rest] -> f(x) + each(rest, f)
}
"""

[<Fact>]
let ``Run - a workflow member called with a continuation that waits waits for it`` () =
    let source =
        flow
        + """
def summed: [Flow, Async, Clock] list(int) -> int = { xs ->
  each(xs, { n ->
    bind(n, { x ->
      sleep(1ms)
      x * 2
    })
  })
}

println(flowing { summed([1, 2, 3]) })
"""
    runSource (normalized source) |> assertRan "12\n"

[<Fact>]
let ``Run - a workflow member called from a local function generic in a context variable of its own waits for its continuation`` () =
    let source =
        flow
        + """
def summed: [Flow, Async, Clock] list(int) -> int = { xs ->
  def through: [c] int, ([c] int -> int) -> int = { n, k -> bind(n, k) }
  each(xs, { n ->
    through(n, { x ->
      sleep(1ms)
      x * 2
    })
  })
}

println(flowing { summed([1, 2, 3]) })
"""
    let inlined, notInlined = runSourceBothWays (normalized source)
    assertRan "12\n" inlined
    assertRan "12\n" notInlined

/// The functions `wat` defines that are state machines: those with a resume entry (see `TaskLowering`).
let private stateMachines (wat: string) =
    Regex.Matches(wat, @"\(func \$(\S+)__resume") |> Seq.map _.Groups[1].Value |> List.ofSeq

[<Fact>]
let ``A workflow member called with a continuation that doesn't wait makes no state machine`` () =
    let wat =
        transpileWat (
            normalized (
                "import nanyx/async as (Async)\n\n"
                + flow
                + """
def summed: [Flow] list(int) -> int = { xs -> each(xs, { n -> bind(n, { x -> x * 2 }) }) }

def total = flowing { summed([1, 2, 3]) }
"""
            )
        )
    Assert.Equal<string list>([], stateMachines wat)
