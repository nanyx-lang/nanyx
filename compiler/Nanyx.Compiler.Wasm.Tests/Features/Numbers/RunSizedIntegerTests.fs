module TranspilerWasmTests.Features.Numbers.RunSizedIntegers

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - sized integers compute, compare and print as their types`` () =
    let source =
        """
def total: [Num(a)] list(a) -> a = {
  | [] -> zero
  | [x, ...rest] -> x + total(rest)
}

@entry
def main = {
  def a = Int32.fromInt(2_000_000_000)
  def b = UInt8.fromInt(200)
  def c = UInt64.fromInt(9_000_000_000_000_000_000)
  println("{Int32.fromInt(5) + Int32.fromInt(-7)} {b} {c + c} {a < Int32.fromInt(3)} {c > UInt64.fromInt(1)}")
  println("{total([UInt8.fromInt(1), UInt8.fromInt(2)])} {-Int16.fromInt(300)} {Int8.fromInt(-128) // Int8.fromInt(3)}")
  println("{UInt32.fromInt(4_000_000_000) // UInt32.fromInt(3)} {UInt32.fromInt(4_000_000_000) > UInt32.fromInt(1)}")
  println("{a == a} {Int32.compare(a, Int32.zero)} {UInt16.hash(UInt16.fromInt(65535))} {Int8.toString(Int8.fromInt(-5))}")
  dbg(b)
}
"""
    runSource (source.ReplaceLineEndings "\n")
    |> withoutDbgLocations |> assertRan "-2 200 18000000000000000000 false true\n3 -300 -43\n1333333333 true\ntrue #greater 65535 -5\n200\n"

[<Fact>]
let ``Run - sized integers are kept in fields, payloads, lists and closures`` () =
    let source =
        """
type Pixel = (r: UInt8, g: UInt8, big: UInt64, n: Int16)

@entry
def main = {
  def p: Pixel = (r = UInt8.fromInt(255), g = UInt8.fromInt(7), big = UInt64.fromInt(5_000_000_000), n = Int16.fromInt(-2))
  println("{p.r} {p.g} {p.big} {p.n}")
  match #some(Int32.fromInt(-9))
  | #some(n) -> println("{n}")
  for [UInt64.fromInt(1), UInt64.fromInt(2)] | n -> println("{n}")
  def add = { x: Int8 -> x + Int8.fromInt(1) }
  println("{add(Int8.fromInt(3))} {[Int32.fromInt(1)] == [Int32.fromInt(1)]}")
}
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "255 7 5000000000 -2\n-9\n1\n2\n4 true\n"

/// A program that holds `Int8`, `Int16`, `UInt8` and `UInt16` values, at the ends of their ranges, in record fields, list cells,
/// tag payloads and a closure, and reads them back, compares, orders, hashes and copies them there.
let private narrowStorageSource =
    """
type Colour = (r: UInt8, g: UInt8, b: UInt8, depth: Int16, wide: int)

def widen = { (n: Int8) -> Int8.toInt(n) }

def sameHash: [Hash(a)] a, a -> bool = { x, y -> hash(x) == hash(y) }

@entry
def main = {
  def c: Colour = (r = 255, g = 0, b = 128, depth = -32_768, wide = -1)
  println("{c.r} {c.g} {c.b} {c.depth} {c.wide}")
  def brighter = c with (b = 7, depth = 32_767)
  println("{brighter.b} {brighter.depth} {c == brighter} {c == c} {sameHash(c, c)}")
  def bytes: list(Int8) = [-128, -1, 0, 127]
  println(list.map(bytes ++ [5], widen) \list.fold("", { acc, n -> acc ++ "{n} " }))
  println("{[Int8.fromInt(-1)] < [Int8.fromInt(1)]} {bytes == bytes}")
  match #some(UInt16.fromInt(65_535))
  | #some(n) -> println("{n}")
  def level: Int16 = -2
  def shifted = { x: Int16 -> x + level }
  println("{shifted(Int16.fromInt(-5))}")
}
"""

[<Fact>]
let ``Run - narrow sized integers keep their values at their own width`` () =
    runSource (narrowStorageSource.ReplaceLineEndings "\n")
    |> assertRan "255 0 128 -32768 -1\n7 32767 false true true\n-128 -1 0 127 5 \ntrue true\n65535\n-7\n"

[<Fact>]
let ``Transpile - narrow sized integers are stored in 1 and 2 bytes`` () =
    let wat = transpileWat (narrowStorageSource.ReplaceLineEndings "\n")
    Assert.Contains("i32.store8", wat)
    Assert.Contains("i32.store16", wat)
    Assert.Contains("i32.load8_u", wat)
    Assert.Contains("i32.load8_s", wat)
    Assert.Contains("i32.load16_s", wat)

[<Fact>]
let ``Run - a literal is of the sized type the code around it expects`` () =
    let source =
        """
def classify = { (b: UInt8) ->
  match b
  | 0 -> "zero"
  | 255 -> "max"
  | _ -> "other"
}

@entry
def main = {
  def small: UInt8 = 200
  def huge: UInt64 = 18_446_744_073_709_551_615
  def local: Int16 = -300
  def ratio: Float32 = 0.1
  def wide: UInt32 = 4_000_000_000
  println("{small} {huge} {local * 2} {classify(255)} {classify(3)} {ratio} {wide > 3_000_000_000}")
  println("{[1, 2] ++ [3]} {Int8.zero} {3_000_000_000 + 1}")
}
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "200 18446744073709551615 -600 max other 0.1 true\n[1, 2, 3] 0 3000000001\n"

[<Theory>]
[<InlineData("Int8.fromInt(127) + Int8.fromInt(1)", "integer overflow: the result is out of the range of Int8")>]
[<InlineData("Int16.fromInt(-32768) - Int16.fromInt(1)", "integer overflow: the result is out of the range of Int16")>]
[<InlineData("Int32.fromInt(65536) * Int32.fromInt(65536)", "integer overflow: the result is out of the range of Int32")>]
[<InlineData("Int32.fromInt(-2_147_483_648) // Int32.fromInt(-1)", "integer overflow: the result is out of the range of Int32")>]
[<InlineData("UInt8.fromInt(0) - UInt8.fromInt(1)", "integer overflow: the result is out of the range of UInt8")>]
[<InlineData("UInt16.fromInt(256) * UInt16.fromInt(256)", "integer overflow: the result is out of the range of UInt16")>]
[<InlineData("UInt32.fromInt(4_294_967_295) + UInt32.fromInt(1)", "integer overflow: the result is out of the range of UInt32")>]
[<InlineData("UInt64.fromInt(1) - UInt64.fromInt(2)", "integer overflow: the result is out of the range of UInt64")>]
[<InlineData("UInt64.fromInt(5_000_000_000) * UInt64.fromInt(5_000_000_000)", "integer overflow: the result is out of the range of UInt64")>]
[<InlineData("-UInt8.fromInt(1)", "integer overflow: the result is out of the range of UInt8")>]
[<InlineData("UInt8.fromInt(256)", "an int out of the range of UInt8 converted to UInt8")>]
[<InlineData("UInt64.fromInt(-1)", "an int out of the range of UInt64 converted to UInt64")>]
let ``Run - sized integer arithmetic that does not fit stops the program`` (expression: string, message: string) =
    let source =
        $"""
@entry
def main = {{
  println("before")
  println("{{{expression}}}")
}}
"""
    let outcome = runSource (source.ReplaceLineEndings "\n")
    Assert.Equal(1, outcome.ExitCode)
    Assert.Equal("before\n", outcome.StandardOutput)
    Assert.Equal($"Runtime error: {message}\n", withoutStack outcome.StandardError)

[<Fact>]
let ``Run - sized integer arithmetic that comes close to not fitting does not stop the program`` () =
    let source =
        """
@entry
def main = {
  println("{Int8.fromInt(126) + Int8.fromInt(1)} {Int8.fromInt(-127) - Int8.fromInt(1)} {UInt8.fromInt(15) * UInt8.fromInt(17)}")
  println("{UInt32.fromInt(65535) * UInt32.fromInt(65537)} {Int32.fromInt(-2_147_483_648) // Int32.fromInt(1)}")
  println("{UInt64.fromInt(9_223_372_036_854_775_807) + UInt64.fromInt(9_223_372_036_854_775_807) + UInt64.fromInt(1)}")
}
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "127 -128 255\n4294967295 -2147483648\n18446744073709551615\n"

[<Fact>]
let ``Run - the wrapping operations keep the low bits of the result`` () =
    let source =
        """
def fnv: list(UInt32) -> UInt32 = {
  | [] -> 2_166_136_261
  | [x, ...rest] -> UInt32.wrappingMul(fnv(rest), 16_777_619) \UInt32.wrappingAdd(x)
}

@entry
def main = {
  def big: Int8 = 127
  def zero: UInt8 = 0
  println("{Int8.wrappingAdd(big, 1)} {UInt8.wrappingSub(zero, 1)} {Int16.wrappingMul(300, 300)} {UInt16.wrappingAdd(65535, 2)}")
  println("{int.wrappingAdd(9_223_372_036_854_775_807, 1)} {UInt64.wrappingSub(0, 1)} {Int32.wrappingMul(65536, 65536)} {UInt32.wrappingSub(0, 1)}")
  println("{fnv([1, 2, 3])} {Int8.wrappingSub(-128, 1)} {Int64.wrappingMul(3, 4)}")
}
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "-128 255 24464 1\n-9223372036854775808 18446744073709551615 0 4294967295\n3199756825 127 12\n"

[<Fact>]
let ``Run - a number converts to another type, keeping its value or saying it is out of range`` () =
    let source =
        """
import nanyx/math as math

@entry
def main = {
  def n: Int32 = -5
  def big = 300
  def huge: UInt64 = 18_446_744_073_709_551_615
  println("{Int32.toInt(n)} {n \toInt} {int.toUInt8(big)} {int.toUInt8(200)} {Int32.toUInt32(n)} {UInt64.toInt(huge)} {UInt64.toInt8(huge)}")
  println("{UInt8.toInt8(255)} {Int8.toUInt16(-1)} {Int16.toInt8(-128)} {UInt32.toInt(4_000_000_000)} {int.toUInt64(-1)} {Int8.toUInt64(5)}")
  println("{Int64.toFloat(3)} {UInt64.toFloat(huge)} {Int32.toFloat32(16_777_217)} {float.toFloat32(0.1)} {Float32.toFloat(0.1)} {float.toFloat32(1.0e300)}")
  println("{float.toInt(2.5, #round)} {float.toInt(-2.5, #round)} {float.toInt(2.7, #floor)} {float.toInt(-2.7, #ceil)} {float.toInt(-2.7, #truncate)}")
  println("{float.tryToInt(1.0e19, #round)} {float.tryToInt(0.0 / 0.0, #round)} {float.tryToInt(42.4, #round)} {Float32.toInt(3.5, #round)} {Float32.tryToInt(1.0e30, #floor)}")
  println("{math.round(2.5)} {math.floor(-0.5)} {math.ceil(0.1)} {math.truncate(-9.9)}")
}
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan (
        """-5 -5 #outOfRange #some(200) #outOfRange #outOfRange #outOfRange
#outOfRange #outOfRange #some(-128) 4000000000 #outOfRange #some(5)
3.0 18446744073709552000.0 16777216.0 0.1 0.10000000149011612 Infinity
3 -3 2 -2 -2
#outOfRange #outOfRange #some(42) 4 #outOfRange
3 -1 1 -9
""".ReplaceLineEndings "\n")

[<Fact>]
let ``Run - converting a float that is not a whole int stops the program`` () =
    let source =
        """
@entry
def main = {
  println("before")
  println("{float.toInt(1.0e19, #round)}")
}
"""
    let outcome = runSource (source.ReplaceLineEndings "\n")
    Assert.Equal(1, outcome.ExitCode)
    Assert.Equal("before\n", outcome.StandardOutput)