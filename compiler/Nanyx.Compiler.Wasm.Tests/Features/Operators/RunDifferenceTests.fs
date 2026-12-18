module TranspilerWasmTests.Features.Operators.RunDifference

open Xunit
open TranspilerWasmTestHelpers

// `-` gives its operands' `delta`, and `Offset` moves a value by a scaled `delta` (see the Intervals and ranges page).

[<Fact>]
let ``Run - generic code subtracts to each type's delta, and offsets by a scaled one`` () =
    let source =
        normalized """def between: [Sub(a)] a, a -> delta = { x, y -> x - y }
def nth: [Offset(a)] a, delta, int -> a = { start, step, n -> offset(start, scale(step, n)) }
def sub = { x, y -> x - y }
@entry
def main = {
  def start = Instant.epoch
  def later = start \shift(90s)
  println("{between(7, 2)} {between(7.5, 2.0)} {between(5ms, 2ms) // 1ms} {between(later, start) // 1s}")
  println("{sub(10, 4)} {sub(later, start) // 1s}")
  println("{nth(10, 3, 4)} {nth(0.0, 0.1, 10)} {nth(1s, 250ms, 2) // 1ms} {(nth(start, 15min, 4) - start) // 1min}")
}
"""
    runSource source |> assertRan "5 5.5 3 90\n6 90\n22 1.0 1500 60\n"
