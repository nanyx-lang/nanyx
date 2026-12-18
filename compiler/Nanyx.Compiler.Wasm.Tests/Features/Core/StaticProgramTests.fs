/// A program whose output is known when it is compiled compiles to writes of static text and nothing else (#3655): the
/// end-to-end check that constant folding (#3648), static text for a `bool` (#3653), joining a line in one string
/// (#3654) and leaving out the drop functions nothing calls (#3651) work together. Each of those has tests of its own on
/// values known only as the program runs.
module TranspilerWasmTests.Features.Core.StaticProgram

open Xunit
open TranspilerWasmTestHelpers

let private charExample =
    normalized """import nanyx/text

def initial: char = "A"
def smile: char = "\u{1F600}"

def isVowel: char -> bool = { c ->
  match c
    | "a" | "e" | "i" | "o" | "u" -> true
    | _ -> false
}

println(isVowel(initial))
println(initial < "B")
"""

/// The comparisons of WebAssembly's integer types.
let private comparisons =
    [ for width in [ "i32"; "i64" ] do
          for op in [ "eq"; "ne"; "eqz"; "lt_s"; "lt_u"; "le_s"; "le_u"; "gt_s"; "gt_u"; "ge_s"; "ge_u" ] do
              yield $"{width}.{op}" ]

[<Fact>]
let ``The char example compiles to two static writes, with no allocator and no comparison`` () =
    let wat = transpileWat charExample
    Assert.DoesNotContain("$__nanyx_alloc", wat)
    Assert.DoesNotContain("$__nanyx_free", wat)
    let start = functionText "__nanyx_start" wat
    for comparison in comparisons do
        Assert.DoesNotContain(comparison, start)
    Assert.Equal(2, countOccurrences "call $fd_write" start)
    let outcome = runWithMemoryReport charExample
    Assert.Equal(0, outcome.ExitCode)
    Assert.Equal("false\ntrue\n", outcome.StandardOutput.ReplaceLineEndings "\n")
    Assert.Equal(0L, reportedMemory "allocations" outcome)
