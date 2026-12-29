module TranspilerWasmTests.Features.Binary.HotModule

open System
open System.IO
open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.WatSyntax
open TranspilerWasmTestHelpers

// A module split in two output modules (`HotModule.split`, `WasmBinary.assembleSplit`): the hot module, some of its
// functions, and the rest, which the runtime links when it instantiates them. A program runs the same split as whole.

/// What running the binary `wasm` with the CLI's runtime writes to stdout and stderr, and how it ended.
let private run (wasm: byte array) =
    let input = Path.GetTempFileName()
    try
        use output = new MemoryStream()
        use error = new MemoryStream()
        let outcome = Nanyx.Runtime.WasmRunner.runBinary (Nanyx.Runtime.Redirected(input, output, error, [])) [ "program" ] [] wasm
        Text.Encoding.UTF8.GetString(output.ToArray()), Text.Encoding.UTF8.GetString(error.ToArray()), $"%A{outcome}"
    finally
        File.Delete input

/// Which functions of a module are hot, for a test: the program's own, or all the others, the standard library's and
/// the runtime's helpers.
type private Hot =
    | Program
    | Others

/// Whether the function written as `field` is one of `hot`, by its name: a test's own source is the module `main` of
/// the package `script` (see `ownDefinition`).
let private isHot (hot: Hot) (field: SExpr) =
    match field with
    | List(Atom "func" :: Atom name :: _) -> (hot = Program) = name.StartsWith("$" + ownDefinition "")
    | _ -> false
/// Asserts that the program `source` runs the same whole as split with its own functions hot and with all the others,
/// each of which is a split, and gives how it ran.
let private assertRunsTheSame (source: string) =
    let wat = transpileWatWith { Backend.WasmOptions.Default with Places = true } source
    let whole = run (WasmBinary.assemble wat)
    for hot in [ Program; Others ] do
        let split = WasmBinary.assembleSplit (isHot hot) wat
        Assert.True((Nanyx.Runtime.SpanTable.hotModule split).IsSome, $"no hot module with {hot} hot")
        Assert.Equal(whole, run split)
    whole

[<Fact>]
let ``A program split in two prints the same`` () =
    let output, _, ended =
        assertRunsTheSame
            """def fib: int -> int = { n ->
  if n < 2 then n else fib(n - 1) + fib(n - 2)
}

def shout: string -> string = { s -> "{s}!" }

def doubled = [1, 2, 3] \map { x -> x * 2 } \map { x -> shout("{x}") }

@entry
def main = {
  println("fib {fib(20)}")
  println("{doubled}")
}
"""
    Assert.Equal("Ok ()", ended)
    Assert.Equal("fib 6765\n[2!, 4!, 6!]\n", normalized output)

[<Fact>]
let ``A program split in two crashes with the same stack, its places in both modules`` () =
    let _, error, ended =
        assertRunsTheSame
            """def check: int -> int = { n ->
  if n > 2 then crash("too big: {n}") else n
}

@entry
def main = {
  println("{[1, 2, 3] \map(check)}")
}
"""
    Assert.Contains("too big: 3", error)
    // The frame of the program's own function, and of the library's it crashed in.
    Assert.Contains("Name = \"check\"", ended)
    Assert.Contains("Name = \"crash\"", ended)

[<Fact>]
let ``A module with no hot function is assembled whole`` () =
    let wat = transpileWat """@entry
def main = { println("hello") }
"""
    Assert.Equal<byte array>(WasmBinary.assemble wat, WasmBinary.assembleSplit (fun _ -> false) wat)