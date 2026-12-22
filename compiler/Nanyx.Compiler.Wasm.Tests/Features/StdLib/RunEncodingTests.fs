module TranspilerWasmTests.Features.StdLib.RunEncoding

open Xunit
open TranspilerWasmTestHelpers

// Bytes as hexadecimal and base64, and back, in `nanyx/encoding`.

[<Fact>]
let ``Run - base64 writes RFC 4648's examples and reads them back`` () =
    runSource
        """
import nanyx/encoding as encoding

for ["", "f", "fo", "foo", "foob", "fooba", "foobar"] | plain ->
  def bytes = string.toUtf8(plain)
  def padded = encoding.toBase64(bytes)
  def bare = encoding.toBase64Url(bytes)
  def back = encoding.fromBase64(padded) == #some(bytes) and
    encoding.fromBase64Url(bare) == #some(bytes) and
    encoding.fromBase64Url(padded) == #some(bytes)
  println("[{padded}] [{bare}] {back}")
"""
    |> assertRan (
        "[] [] true\n"
        + "[Zg==] [Zg] true\n"
        + "[Zm8=] [Zm8] true\n"
        + "[Zm9v] [Zm9v] true\n"
        + "[Zm9vYg==] [Zm9vYg] true\n"
        + "[Zm9vYmE=] [Zm9vYmE] true\n"
        + "[Zm9vYmFy] [Zm9vYmFy] true\n"
    )

[<Fact>]
let ``Run - every byte comes back from hexadecimal and both base64s, at each length`` () =
    runSource
        """
import nanyx/encoding as encoding

def bytes = array.init(256, { i -> UInt8.fromInt(i) })

def returns = { (xs: Array(UInt8)) ->
  def hex = encoding.fromHex(encoding.toHex(xs)) == #some(xs)
  def base64 = encoding.fromBase64(encoding.toBase64(xs)) == #some(xs)
  def base64Url = encoding.fromBase64Url(encoding.toBase64Url(xs)) == #some(xs)
  hex and base64 and base64Url
}

println(list.all([0..3], { n -> returns(array.skip(bytes, n)) }))
println(encoding.toHex(array.skip(bytes, 250)))
println(encoding.toBase64(Array[251, 239, 255]))
println(encoding.toBase64Url(Array[251, 239, 255]))
"""
    |> assertRan "true\nfafbfcfdfeff\n++//\n--__\n"

[<Fact>]
let ``Run - text that isn't hexadecimal is refused, and either case is read`` () =
    runSource
        """
import nanyx/encoding as encoding

for ["", "aF", "a", "abc", "0g", "0x10", "ab ", "é"] | text ->
  println(encoding.fromHex(text))
"""
    |> assertRan (
        "#some([])\n#some([175])\n"
        + String.replicate 6 "#invalidHex\n"
    )

[<Fact>]
let ``Run - text that isn't base64 is refused, by its padding, characters, length and spare bits`` () =
    // "Zh==" and "Zm9=" have bits set past their last whole byte.
    runSource
        """
import nanyx/encoding as encoding

def refused = [
  "=", "==", "====", "A", "A===", "AA=", "Zm9v=", "Zm9v==", "Zm9v===="
  "Z=g=", "Zg==Zg==", "Zg===", "Zm9v\n", "Zm 9v", "Zm9!", "Zh==", "Zm9=", "é"
]

println(refused \filter { text -> encoding.fromBase64(text) != #invalidBase64 })
println(refused \filter { text -> encoding.fromBase64Url(text) != #invalidBase64 })

println((encoding.fromBase64("Zg"), encoding.fromBase64("-_8="), encoding.fromBase64Url("+/8")))
"""
    |> assertRan "[]\n[]\n(#invalidBase64, #invalidBase64, #invalidBase64)\n"
