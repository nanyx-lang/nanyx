module TranspilerWasmTests.Features.StdLib.RunByteIntegers

open Xunit
open TranspilerWasmTestHelpers

// Integers written as bytes, high or low byte first, and read back, in `nanyx/encoding`.

[<Fact>]
let ``Run - an integer comes back from each size it fits, both ways round`` () =
    runSource
        """
import nanyx/encoding as encoding

def returns: int, int -> bool = { n, size ->
  def big = encoding.signedBigEndianAt(encoding.toBigEndian(n, size), 0, size) == #some(n)
  def little = encoding.signedLittleEndianAt(encoding.toLittleEndian(n, size), 0, size) == #some(n)
  big and little
}

for [1..8] | size ->
  def high = int.shiftLeft(1, size * 8 - 1) \int.wrappingSub(1)
  println([0, 1, -1, high, -high, int.wrappingSub(-high, 1)] \list.all { n -> returns(n, size) })
"""
    |> assertRan (String.replicate 8 "true\n")

[<Fact>]
let ``Run - bytes are read as unsigned or signed, the high or the low one first`` () =
    runSource
        """
import nanyx/encoding as encoding

def bytes: Array(byte) = Array[7, 255, 1, 2, 7]

println(encoding.bigEndianAt(bytes, 1, 3), encoding.signedBigEndianAt(bytes, 1, 3))
println(encoding.littleEndianAt(bytes, 1, 2), encoding.littleEndianAt(Array[0, 128], 0, 2))
println(encoding.signedLittleEndianAt(Array[0, 128], 0, 2))
println(encoding.bigEndianAt(array.init(8, { _ -> 255 }), 0, 8))
println(encoding.toBigEndian(0x01020304, 4), encoding.toLittleEndian(0x01020304, 4))
println(encoding.toBigEndian(0x01020304, 2))
"""
    |> assertRan (
        "(#some(16711938), #some(-65278))\n"
        + "(#some(511), #some(32768))\n"
        + "#some(-32768)\n"
        + "#some(-1)\n"
        + "([1, 2, 3, 4], [4, 3, 2, 1])\n"
        + "[3, 4]\n"
    )

[<Fact>]
let ``Run - an integer whose bytes aren't all there is not found`` () =
    runSource
        """
import nanyx/encoding as encoding

def bytes: Array(byte) = Array[1, 2, 3]
println([-1, 0, 1, 2, 3, 9] \map { at -> encoding.bigEndianAt(bytes, at, 2) })
println(encoding.littleEndianAt(bytes, 2, 2), encoding.signedBigEndianAt(bytes, 0, 4), encoding.signedLittleEndianAt(bytes, -1, 1))
"""
    |> assertRan "[#notFound, #some(258), #some(515), #notFound, #notFound, #notFound]\n(#notFound, #notFound, #notFound)\n"

[<Theory>]
[<InlineData("toBigEndian(1, 9)", "toBigEndian", 9)>]
[<InlineData("toLittleEndian(1, 0)", "toLittleEndian", 0)>]
[<InlineData("bigEndianAt(Array[1], 0, 0)", "bigEndianAt", 0)>]
let ``Run - a size that isn't from 1 to 8 bytes stops the program`` (call: string, name: string, size: int) =
    let outcome = runSource $"import nanyx/encoding as encoding\n\nprintln(encoding.{call})\n"
    Assert.Equal($"crash: encoding.{name} needs a size from 1 to 8 bytes, and was given {size}\n", withoutStack outcome.StandardError)
