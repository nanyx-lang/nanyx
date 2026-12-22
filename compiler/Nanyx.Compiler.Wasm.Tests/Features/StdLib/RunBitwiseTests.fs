module TranspilerWasmTests.Features.StdLib.RunBitwise

open Xunit
open TranspilerWasmTestHelpers

// #1259: `int.bitAnd`, `bitOr`, `bitXor`, `bitNot` and the shifts, and those of `UInt32` and `UInt64`, which rotate too.

[<Fact>]
let ``Run - the bitwise functions on ints combine and flip bits, negative ones too`` () =
    let source =
        normalized """println("{int.bitAnd(12, 10)} {int.bitOr(12, 10)} {int.bitXor(12, 10)}")
println("{int.bitNot(0)} {int.bitNot(5)} {int.bitAnd(-1, 255)} {int.bitOr(-16, 3)} {int.bitXor(-1, 1)}")
"""
    runSource source |> assertRan "8 14 6\n-1 -6 255 -13 -2\n"

[<Fact>]
let ``Run - a shift keeps the sign or fills with zeros, and takes its count modulo 64`` () =
    let source =
        normalized """println("{1 \int.shiftLeft(4)} {int.shiftLeft(1, 63)} {int.shiftLeft(3, 64)} {int.shiftLeft(1, 65)}")
println("{int.shiftRight(-8, 1)} {int.shiftRight(16, 2)} {int.shiftRight(-1, 63)}")
println("{int.shiftRightUnsigned(-1, 60)} {int.shiftRightUnsigned(16, 2)} {int.shiftRightUnsigned(-8, 1)}")
"""
    runSource source
    |> assertRan "16 -9223372036854775808 3 2\n-4 4 -1\n15 4 9223372036854775804\n"

[<Fact>]
let ``Run - a bitwise function is a value, as a monoid's combine`` () =
    // The bitwise monoids of `examples/traitsAndTypeclasses.nyx`.
    let source =
        normalized """def andAll = { xs: list(int) -> xs \list.fold(-1, { x, y -> int.bitAnd(x, y) }) }
def orAll = { xs: list(int) -> xs \list.fold(0, int.bitOr) }

println("{andAll([15, 6, 7])} {orAll([1, 2, 8])}")
"""
    runSource source |> assertRan "6 11\n"

[<Fact>]
let ``Run - the bitwise functions of UInt32 and UInt64 use every bit of the type`` () =
    let source =
        normalized """println("{UInt32.bitAnd(12, 10)} {UInt32.bitOr(12, 10)} {UInt32.bitXor(4294967295, 10)} {UInt32.bitNot(0)}")
println("{UInt64.bitAnd(12, 10)} {UInt64.bitOr(12, 10)} {UInt64.bitXor(UInt64.maxValue, 10)} {UInt64.bitNot(0)}")
"""
    runSource source |> assertRan "8 14 4294967285 4294967295\n8 14 18446744073709551605 18446744073709551615\n"

[<Fact>]
let ``Run - shifting an unsigned integer drops what falls off, fills with zeros, and takes its count modulo its bits`` () =
    let source =
        normalized """println("{UInt32.shiftLeft(4294967295, 4)} {UInt32.shiftRight(4294967295, 28)} {UInt32.shiftLeft(1, 33)} {UInt32.shiftRight(8, 32)}")
println("{UInt64.shiftLeft(UInt64.maxValue, 4)} {UInt64.shiftRight(UInt64.maxValue, 60)} {UInt64.shiftLeft(1, 65)}")
"""
    runSource source |> assertRan "4294967280 15 2 8\n18446744073709551600 15 2\n"

[<Fact>]
let ``Run - rotating brings the bits that fall off one end in at the other`` () =
    let source =
        normalized """println("{UInt32.rotateLeft(2147483649, 1)} {UInt32.rotateRight(1, 1)} {UInt32.rotateRight(6, 33)} {UInt32.rotateLeft(6, -1)}")
println("{UInt64.rotateLeft(9223372036854775809, 1)} {UInt64.rotateRight(1, 1)}")
"""
    runSource source |> assertRan "3 2147483648 3 3\n3 9223372036854775808\n"

[<Fact>]
let ``A rotate is the one instruction, with nothing masked`` () =
    let source =
        normalized """def turned: int, UInt32 -> UInt32 = { n, x ->
  if n == 0 then x else turned(n - 1, UInt32.rotateLeft(x, n))
}

println(turned(3, 1))
"""
    let code = functionText "turned" (transpileWat source)
    Assert.Contains("i32.rotl", code)
    Assert.DoesNotContain("i32.and", code)
    runSource source |> assertRan "64\n"

[<Fact>]
let ``Run - every sized number has a default, so an MArray of them can be created`` () =
    let types = [ "Int8"; "Int16"; "Int32"; "UInt8"; "UInt16"; "UInt32"; "UInt64" ]
    let source =
        normalized """import nanyx/collections.mutable

def two: [Default(a)] () -> Array(a) = { () -> memory { MArray.toArray(MArray.defaults(2)) } }

"""
        + (types |> List.map (fun ty -> $"def of{ty}: Array({ty}) = two()\nprintln(of{ty})\n") |> String.concat "")
        + "def floats: Array(Float32) = two()\nprintln(floats)\n"
    runSource source |> assertRan (String.replicate 7 "[0, 0]\n" + "[0.0, 0.0]\n")
