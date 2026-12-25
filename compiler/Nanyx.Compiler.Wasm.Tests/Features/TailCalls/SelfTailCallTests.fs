/// A function's call of itself in tail position is a jump back to its start, which writes only the parameters that change
/// (see `CoreIrEmitSelfCalls`).
module TranspilerWasmTests.Features.TailCalls.SelfTailCalls

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``A call of the function itself in tail position goes back to its start`` () =
    let source =
        normalized """def total: int, int, int -> int = { step, n, acc ->
  if n == 0 then acc else total(step, n - 1, acc + step)
}

println(total(3, 1_000_000, 0))
"""
    let code = functionText "total" (transpileWat source)
    Assert.DoesNotContain("call $script/main:total", code)
    Assert.Contains("br $__again", code)
    // `step` is passed on as it is, so it isn't written.
    Assert.DoesNotContain("local.set $step", code)
    runSource source |> assertRan "3000000\n"

[<Fact>]
let ``A call of itself that is not in tail position stays a call`` () =
    let source =
        normalized """def depth: int -> int = { n -> if n == 0 then 0 else 1 + depth(n - 1) }

println(depth(10))
"""
    let code = functionText "depth" (transpileWat source)
    Assert.Contains("call $script/main:depth", code)
    Assert.DoesNotContain("$__again", code)
    runSource source |> assertRan "10\n"

[<Fact>]
let ``The arguments are worked out before any parameter is written`` () =
    let source =
        normalized """def swapped: int, int, int -> (int, int) = { a, b, n ->
  if n == 0 then (a, b) else swapped(b, a + b, n - 1)
}

def turned: string, string, int -> string = { a, b, n ->
  if n == 0 then "{a}{b}" else turned(b, a, n - 1)
}

println(swapped(0, 1, 10))
println(turned("x", "y", 3))
"""
    runSource source |> assertRan "(55, 89)\nyx\n"

[<Fact>]
let ``What each time round holds on the heap is given up, and what a closure captured stays as it was`` () =
    let source =
        normalized """def readers: int, list(() -> int) -> list(() -> int) = { n, made ->
  if n == 0 then made else readers(n - 1, [{ () -> n }, ...made])
}

def joined: list(string), string -> string = { words, text ->
  match words
    | [] -> text
    | [word, ...rest] -> if word == "stop" then text ++ "." else joined(rest, text ++ word)
}

println(list.map(readers(3, []), { read -> read() }))
println(joined(["a", "b", "c"], ""))
println(joined(["a", "stop", "c"], ""))
"""
    use ran = instantiateWat (transpileWatWith checkedOptions source) []
    Assert.Equal(0, ran.LiveBlocks)
    runSource source |> assertRan "[1, 2, 3]\nabc\na.\n"
