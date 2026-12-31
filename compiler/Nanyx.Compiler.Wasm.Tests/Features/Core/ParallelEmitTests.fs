[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.ParallelEmit

open Xunit
open Transpiler.Wasm
open TranspilerWasmTestHelpers

// A module's functions are written on many threads where there are enough of them (see `ParallelEmit`), to the text
// they have written one after another: what a function's text names by a number the module gives out as it is
// written, a record layout or a slot in the function table, it names by a token, and the numbers are given out
// afterwards, in the order the functions come in.

/// A program of `count` functions that each make a record of fields of their own, a closure and a string, and a
/// call of each. The tests compile it with nothing inlined, so that each is a function of the module.
let private program (count: int) =
    let one (index: int) =
        $"def make{index} = {{ n: int ->\n  def kept = (field{index} = n, shared = n + {index})\n  def add = {{ m: int -> m + kept.field{index} + kept.shared }}\n  \"{index}: {{add(n)}}\"\n}}\n"
    let calls = [ for index in 1 .. count -> $"println(make{index}({index}))" ] |> String.concat "\n"
    String.concat "\n" [ for index in 1 .. count -> one index ] + "\n" + calls + "\n"

[<Fact>]
let ``A module of many functions is written on many threads, to the text it has written on one`` () =
    let source = program 120
    let before = ParallelEmit.Modules
    let apart = transpileWatNotInlined source
    Assert.True(ParallelEmit.Modules > before || System.Environment.ProcessorCount < 2, "the module was written on many threads")
    ParallelEmit.Apart <- false
    let alone = try transpileWatNotInlined source finally ParallelEmit.Apart <- true
    Assert.Equal(alone, apart)

[<Fact>]
let ``A module written on many threads is the same text each time`` () =
    let source = program 120
    Assert.Equal(transpileWatNotInlined source, transpileWatNotInlined source)

[<Fact>]
let ``A module written on many threads runs as it does written on one`` () =
    let output = (runSourceWithOptions true false "" (program 80)).StandardOutput
    Assert.Equal<string list>([ for index in 1 .. 80 -> $"{index}: {4 * index}" ], output.TrimEnd().Split('\n') |> Array.map _.TrimEnd() |> List.ofArray)

[<Fact>]
let ``A module of few functions is written on one thread`` () =
    let before = ParallelEmit.Modules
    transpileWatNotInlined (program 3) |> ignore
    Assert.Equal(before, ParallelEmit.Modules)