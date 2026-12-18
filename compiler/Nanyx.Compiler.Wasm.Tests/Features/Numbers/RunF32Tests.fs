module TranspilerWasmTests.Features.Numbers.RunF32

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a Float32 computes as an f32 and prints the shortest digits that read back as it`` () =
    let source =
        """
def total: [Num(a)] list(a) -> a = {
  | [] -> zero
  | [x, ...rest] -> x + total(rest)
}

def pow: Float32, int -> Float32 = { x, n -> if n == 0 then Float32.fromInt(1) else x * pow(x, n - 1) }

@entry
def main = {
  def a = Float32.fromInt(1) / Float32.fromInt(10)
  def two = Float32.fromInt(2)
  println("{a} {Float32.fromInt(16_777_217)} {-a} {Float32.fromInt(7) % two} {a < two} {Float32.fromInt(1) / Float32.fromInt(3)}")
  println("{total([a, a])} {Float32.zero / Float32.zero} {Float32.fromInt(1) / Float32.zero} {a == a}")
  println("{Float32.fromInt(1) / pow(two, 126)} {Float32.fromInt(1) / pow(two, 126) / pow(two, 23)} {pow(two, 128)}")
  println("{Float32.compare(a, two)} {Float32.hash(Float32.zero) == Float32.hash(-Float32.zero)} {Float32.toString(Float32.fromInt(-3))}")
  dbg(a)
}
"""
    runSource (source.ReplaceLineEndings "\n")
    |> withoutDbgLocations |> assertRan "0.1 16777216.0 -0.1 1.0 true 0.33333334\n0.2 NaN Infinity true\n1.1754944e-38 1.0e-45 Infinity\n#less true -3.0\n0.1\n"

[<Fact>]
let ``Run - a Float32 is kept in fields, payloads, lists and closures`` () =
    let source =
        """
type Sample = (x: Float32, n: int)

@entry
def main = {
  def a = Float32.fromInt(3) / Float32.fromInt(4)
  def s: Sample = (x = a, n = 2)
  println("{s.x} {[a, a + a]}")
  match #some(a)
  | #some(x) -> println("{x}")
  def scale = { y: Float32 -> y * a }
  println("{scale(Float32.fromInt(2))} {[a] == [a]} {(a, 1) < (a, 2)}")
}
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "0.75 [0.75, 1.5]\n0.75\n1.5 true true\n"
