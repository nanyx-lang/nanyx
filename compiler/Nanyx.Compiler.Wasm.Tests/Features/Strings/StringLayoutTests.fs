/// How a string is laid out in memory (see the memory-management deep dive): its count and its length before its bytes,
/// and nothing after them (#3647).
module TranspilerWasmTests.Features.Strings.StringLayout

open Xunit
open TranspilerWasmTestHelpers

/// A program that makes a string of `1 + rest.Length` bytes as it runs, and prints its length.
let private making (rest: string) =
    normalized $"""def letter: int -> string = {{ n -> if n == 0 then "a" else letter(n - 1) }}

@entry
def main = {{
  def word = letter(1) ++ "{rest}"
  println(string.length(word))
}}
"""

[<Fact>]
let ``A string whose length is a multiple of 4 takes a block of exactly its length and its header`` () =
    // The word, then the line, built at once with its newline: each block is 8 bytes of count and length and then the
    // bytes, rounded up to a multiple of 4. A word of 4 bytes takes 12, as one of 3 does: with a 0 byte after it, it
    // took 16.
    let three, four = runWithMemoryReport (making "bc"), runWithMemoryReport (making "bcd")
    assertRan "3\n" { three with StandardError = "" }
    assertRan "4\n" { four with StandardError = "" }
    Assert.Equal(24L, reportedMemory "bytes allocated" four)
    Assert.Equal(reportedMemory "bytes allocated" three, reportedMemory "bytes allocated" four)

[<Fact>]
let ``A string literal in the data segment has no 0 byte after it`` () =
    let wat = transpileWat (normalized "println(string.length(\"abcd\"))\n")
    Assert.Contains("\\04\\00\\00\\00abcd\")", wat)
