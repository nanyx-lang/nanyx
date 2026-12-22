/// A program that asks for more memory than there is stops in the allocator, and the runner reports that as out of
/// memory rather than as a trap (#1349, see docs/src/content/deep-dives/memory-management.md).
module TranspilerWasmTests.Features.Memory.OutOfMemory

open Xunit
open Transpiler.Wasm.CodeGen
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

/// A host whose start calls `main`, defined in `definitions`, with `nanyx/host.memory` imported.
let private host (definitions: string) =
    $"""module test.host

import (
  nanyx/host
)

{definitions}
main()
"""

[<Fact>]
let ``A block that would end past 4 GB is out of memory`` () =
    let source =
        host
            """def main: [HostRuntime] () -> () = { ->
  -- Read as unsigned, a size of -16 is 16 bytes short of 4 GB.
  free(allocate(-16))
}
"""
    let errors =
        [ runHost [ "test" ] (hostWatWith WasmOptions.Default source) |> Result.map ignore
          runHost [ "test" ] (hostWatWith { WasmOptions.Default with Inline = false } source) |> Result.map ignore
          runCheckedHost [ "test" ] (hostWatWith checkedOptions source) |> Result.map ignore ]
    Assert.Equal<Result<unit, Nanyx.Runtime.RunError> list>(List.replicate 3 (Error Nanyx.Runtime.OutOfMemory), errors)

[<Fact>]
let ``A block after one that ends at the last word below 4 GB is out of memory, not a block at address 0 (#3734)`` () =
    // The second block takes the heap to the last word below 4 GB, so the third's pointer wraps round to 0: the
    // allocator once handed that out, and the program went on over the memory at the start, its constants among it.
    let source =
        host
            """def main: [HostRuntime] () -> () = { ->
  def first = allocate(Int32.fromInt(4))
  -- Read as unsigned, 4 GB less 12 bytes and less where the first block is.
  ignore(allocate(Int32.fromInt(-12 - Int32.toInt(first))))
  ignore(allocate(Int32.fromInt(4)))
}
"""
    let errors =
        [ runHost [ "test" ] (hostWatWith WasmOptions.Default source) |> Result.map ignore
          runCheckedHost [ "test" ] (hostWatWith checkedOptions source) |> Result.map ignore ]
    Assert.Equal<Result<unit, Nanyx.Runtime.RunError> list>(List.replicate 2 (Error Nanyx.Runtime.OutOfMemory), errors)

/// What `main`, which runs `body`, ends with when the runtime runs it.
let private runMain (body: string) =
    runHost [ "main" ] (transpileWatWith WasmOptions.Default $"@entry\ndef main = {{\n{body}\n}}\n") |> Result.map ignore

[<Theory>]
// 2^29 + 1 ints is 2^32 + 8 bytes, which cut to 32 bits is 8.
[<InlineData(536870913L)>]
// Cut to 32 bits, 2^32 + 5 is 5.
[<InlineData(4294967301L)>]
let ``An array too large for memory is out of memory, not a smaller block (#3644)`` (count: int64) =
    let outcome = runMain $"  def xs: array(int) = array.defaults({count})\n  println(array.length(xs))"
    Assert.Equal(Error Nanyx.Runtime.OutOfMemory, outcome)

[<Fact>]
let ``A string too large for memory is out of memory, not a smaller block (#3644)`` () =
    // 2 bytes 2^31 times is 2^32 bytes, which cut to 32 bits is 0.
    let outcome = runMain "  println(string.length(string.repeat(\"ab\", 2147483648)))"
    Assert.Equal(Error Nanyx.Runtime.OutOfMemory, outcome)

[<Fact>]
let ``The checks on sizes cost an ordinary allocation nothing (#3644)`` () =
    // Each pair is a record and a list cell, two blocks of a few bytes, the most common allocations there are. Before the
    // checks, a pair cost 616: `alloc` now tests a size against the small blocks' limit once rather than twice, which
    // pays for `newObject` and `newCell` testing theirs.
    let source =
        """type Pair = (a: int, b: int)

def build: int, list(Pair) -> list(Pair) = { n, acc -> if n == 0 then acc else build(n - 1, [Pair(a = n, b = n), ...acc]) }

def made: int -> int = { n -> list.length(build(n, [])) }
"""
    use program = instantiateWasm source []
    let perPair = (program.Work("made", 2000) - program.Work("made", 1000)) / 1000UL
    Assert.True(perPair <= 616UL, $"A pair cost {perPair}")

[<Fact>]
let ``A trap outside the allocator is not out of memory`` () =
    let source =
        host
            """def main: [HostRuntime] () -> () = { ->
  ignore(readI32(-4))
}
"""
    match runHost [ "test" ] (hostWatWith WasmOptions.Default source) with
    | Error(Nanyx.Runtime.Trapped(message, _)) -> Assert.Contains("out of bounds", message)
    | other -> Assert.Fail $"Expected a trap, got {other}"
