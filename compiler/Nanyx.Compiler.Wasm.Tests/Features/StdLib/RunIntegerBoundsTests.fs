module TranspilerWasmTests.Features.StdLib.RunIntegerBounds

open Xunit
open TranspilerWasmTestHelpers

// #2538: `maxValue` and `minValue` on `int` and each sized integer type.

[<Fact>]
let ``Run - each integer type's maxValue and minValue are its bounds`` () =
    normalized
        """@entry
def main = {
  println("{int.minValue} {int.maxValue}")
  println("{Int8.minValue} {Int8.maxValue}")
  println("{Int16.minValue} {Int16.maxValue}")
  println("{Int32.minValue} {Int32.maxValue}")
  println("{UInt8.minValue} {UInt8.maxValue}")
  println("{UInt16.minValue} {UInt16.maxValue}")
  println("{UInt32.minValue} {UInt32.maxValue}")
  println("{UInt64.minValue} {UInt64.maxValue}")
}
"""
    |> runSource
    |> assertRan (
        normalized
            """-9223372036854775808 9223372036854775807
-128 127
-32768 32767
-2147483648 2147483647
0 255
0 65535
0 4294967295
0 18446744073709551615
""")

[<Fact>]
let ``Run - converting Int32.maxValue to int and back fits, and one more is out of range`` () =
    normalized
        """@entry
def main = {
  println(int.toInt32(Int32.toInt(Int32.maxValue)))
  println(int.toInt32(Int32.toInt(Int32.maxValue) + 1))
  println(int.toInt32(Int32.toInt(Int32.minValue) - 1))
}
"""
    |> runSource
    |> assertRan "#some(2147483647)\n#outOfRange\n#outOfRange\n"

[<Fact>]
let ``Run - Int32.maxValue + 1 stops the program with Int32's overflow`` () =
    let outcome =
        normalized
            """@entry
def main = {
  def one: Int32 = 1
  println(Int32.maxValue + one)
}
"""
        |> runSource
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains("integer overflow: the result is out of the range of Int32", outcome.StandardError)
    Assert.Equal("", outcome.StandardOutput)
