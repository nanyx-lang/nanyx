module TranspilerWasmTests.Features.StdLib.RunCrypto

open System.Security.Cryptography
open System.Text
open Xunit
open TranspilerWasmTestHelpers

// SHA-256, HMAC and PBKDF2 in `nanyx/crypto`, against their standards' vectors and .NET's own.

let private hex (bytes: byte[]) = System.Convert.ToHexString(bytes).ToLowerInvariant()

[<Fact>]
let ``Run - sha256 gives FIPS 180-2's digests`` () =
    runSource
        """
import (
  nanyx/crypto as crypto
  nanyx/encoding as encoding
)

for ["abc", "", "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq"] | message ->
  println(encoding.toHex(crypto.sha256(string.toUtf8(message))))
"""
    |> assertRan (
        "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad\n"
        + "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855\n"
        + "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1\n"
    )

[<Fact>]
let ``Run - sha256 and hmacSha256 agree with .NET at every length around a block's end`` () =
    // 55 and 56 bytes are where the padding starts to need a second block, 64 where a key fills one.
    let lengths = [ 1; 54; 55; 56; 57; 63; 64; 65; 119; 120; 128; 1000 ]

    let expected =
        [ for length in lengths do
              let bytes = Array.init length (fun i -> byte (i * 7))
              $"{hex (SHA256.HashData bytes)} {hex (HMACSHA256.HashData(bytes, bytes))}\n" ]
        |> String.concat ""

    runSource
        $"""
import (
  nanyx/crypto as crypto
  nanyx/encoding as encoding
)

for [{lengths |> List.map string |> String.concat ", "}] | length ->
  def bytes = array.init(length, {{ i -> UInt8.fromInt(i * 7 %% 256) }})
  println("{{encoding.toHex(crypto.sha256(bytes))}} {{encoding.toHex(crypto.hmacSha256(bytes, bytes))}}")
"""
    |> assertRan expected

[<Fact>]
let ``Run - hmacSha256 gives RFC 4231's codes, with a key longer than a block too`` () =
    runSource
        """
import (
  nanyx/crypto as crypto
  nanyx/encoding as encoding
)

def text = string.toUtf8
println(encoding.toHex(crypto.hmacSha256(text("Jefe"), text("what do ya want for nothing?"))))

def long = array.init(131, { _ -> UInt8.fromInt(170) })
def message = text("Test Using Larger Than Block-Size Key - Hash Key First")
println(encoding.toHex(crypto.hmacSha256(long, message)))
"""
    |> assertRan (
        "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843\n"
        + "60e431591ee0b67f0d8a26aacbf5b77f8e0bc6213728c5140546040f0ee37f54\n"
    )

[<Fact>]
let ``Run - pbkdf2Sha256 derives the keys .NET does, of any length`` () =
    let cases = [ 1, 32; 2, 20; 4096, 32; 3, 0; 3, 33; 3, 100 ]

    let expected =
        [ for rounds, length in cases do
              let key =
                  Rfc2898DeriveBytes.Pbkdf2(
                      Encoding.UTF8.GetBytes "password",
                      Encoding.UTF8.GetBytes "salt",
                      rounds,
                      HashAlgorithmName.SHA256,
                      length
                  )

              $"[{hex key}]\n" ]
        |> String.concat ""

    let written = cases |> List.map (fun (rounds, length) -> $"({rounds}, {length})") |> String.concat ", "

    runSource
        $"""
import (
  nanyx/crypto as crypto
  nanyx/encoding as encoding
)

def text = string.toUtf8

for [{written}] | (rounds, length) ->
  def key = crypto.pbkdf2Sha256(text("password"), text("salt"), rounds, length)
  println("[{{encoding.toHex(key)}}]")
"""
    |> assertRan expected

[<Fact>]
let ``Run - constantTimeEquals tells bytes apart by any byte, and by their length`` () =
    runSource
        """
import nanyx/crypto as crypto

def same = crypto.constantTimeEquals
println(same(Array[], Array[]))
println(same(Array[1, 2, 3], Array[1, 2, 3]))
println(same(Array[1, 2, 3], Array[0, 2, 3]))
println(same(Array[1, 2, 3], Array[1, 2, 131]))
println(same(Array[1, 2, 3], Array[1, 2]))
"""
    |> assertRan "true\ntrue\nfalse\nfalse\nfalse\n"

[<Theory>]
[<InlineData(0, 32, "crypto.pbkdf2Sha256 needs at least 1 iteration, and was given 0")>]
[<InlineData(1, -1, "crypto.pbkdf2Sha256 needs a length of at least 0, and was given -1")>]
let ``Run - pbkdf2Sha256 stops the program for no iterations or a negative length`` (rounds: int, length: int, message: string) =
    let outcome =
        runSource
            $"""
import nanyx/crypto as crypto

println(crypto.pbkdf2Sha256(Array[1], Array[2], {rounds}, {length}))
"""

    Assert.Equal($"crash: {message}\n", withoutStack outcome.StandardError)
