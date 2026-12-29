[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Binary.EditedAssembly

open System
open System.IO
open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

// A process that builds a program again after each edit (`WasmBinary.assembleEdited`) splits it in two once a file
// has been edited, its functions the hot module, and gives the rest it assembled before for as long as an edit
// changes those functions alone. Each build runs as the program assembled whole does.

/// What running the binary `wasm` writes to stdout, and how it ended.
let private run (wasm: byte array) =
    let input = Path.GetTempFileName()
    try
        use output = new MemoryStream()
        use error = new MemoryStream()
        let outcome = Nanyx.Runtime.WasmRunner.runBinary (Nanyx.Runtime.Redirected(input, output, error, [])) [ "program" ] [] wasm
        Text.Encoding.UTF8.GetString(output.ToArray()), $"%A{outcome}"
    finally
        File.Delete input

/// A program whose `scale` multiplies by `factor` and whose `shift` adds `added`, each calling itself so that neither
/// is inlined into `main`.
let private program (factor: int) (added: int) =
    $"""def scale: int, int -> int = {{ n, times -> if times == 0 then n else scale(n * {factor}, times - 1) }}

def shift: int, int -> int = {{ n, times -> if times == 0 then n else shift(n + {added}, times - 1) }}

@entry
def main = {{
  println("{{scale(1, 3)}} {{shift(1, 3)}}")
}}
"""

/// Assembles each of `sources` in turn, as a process that keeps its builds does after each edit, having checked that
/// each runs as it does assembled whole, and gives for each whether it was split, the stamp of its rest, and whether
/// the rest was the one assembled before.
let private assembledInTurn (sources: string list) =
    // The program is a file, since a function's marker names the file it is defined in.
    use directory = new TempDirectory()
    let file = Path.Combine(directory.Path, "main.nyx")
    let options = { WasmOptions.Default with Places = true; SourceRoot = Some directory.Path }
    WasmBinary.forgetEdits ()
    LastBuild.Enabled <- true
    try
        sources
        |> List.map (fun source ->
            File.WriteAllText(file, source)
            let wat = transpileWatFileWith options file
            let kept = WasmBinary.RestsKept
            let wasm = WasmBinary.assembleEdited wat
            // A copy of the text, as the binary of a text assembled before, the same object, is kept.
            Assert.Equal(run (WasmBinary.assemble (String(wat.ToCharArray()))), run wasm)
            (Nanyx.Runtime.SpanTable.hotModule wasm).IsSome, Nanyx.Runtime.SpanTable.restStamp wasm, WasmBinary.RestsKept - kept)
    finally
        LastBuild.Enabled <- false
        WasmBinary.forgetEdits ()

[<Fact>]
let ``Edited assembly - the first build of a program is assembled whole`` () =
    match assembledInTurn [ program 2 1 ] with
    | [ (split, stamp, kept) ] ->
        Assert.False split
        Assert.Equal(None, stamp)
        Assert.Equal(0, kept)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Edited assembly - a build after an edit is split, and one after another edit to the file has the rest it had`` () =
    match assembledInTurn [ program 2 1; program 3 1; program 4 1; program 4 5 ] with
    | [ _; (firstSplit, firstStamp, firstKept); (secondSplit, secondStamp, secondKept); (_, thirdStamp, thirdKept) ] ->
        // The first edit makes the file hot, and the rest is written with stubs for its functions.
        Assert.True firstSplit
        Assert.True firstStamp.IsSome
        Assert.Equal(0, firstKept)
        // The second changes a hot function alone: the rest is the one written before, by its stamp.
        Assert.True secondSplit
        Assert.Equal(firstStamp, secondStamp)
        Assert.Equal(1, secondKept)
        // So does the third, to another function of the file.
        Assert.Equal(firstStamp, thirdStamp)
        Assert.Equal(1, thirdKept)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Edited assembly - a build that changes no function is the build before`` () =
    match assembledInTurn [ program 2 1; program 3 1; program 3 1 + "-- a comment at the end\n" ] with
    | [ _; (_, firstStamp, _); (split, stamp, kept) ] ->
        Assert.True split
        Assert.Equal(firstStamp, stamp)
        Assert.Equal(1, kept)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Edited assembly - another program's build is assembled whole`` () =
    let other = """def greet: string -> string = { name -> "hello {name}" }

@entry
def main = { println(greet("ada")) }
"""
    match assembledInTurn [ program 2 1; program 3 1; other ] with
    | [ _; (split, _, _); (otherSplit, otherStamp, _) ] ->
        Assert.True split
        Assert.False otherSplit
        Assert.Equal(None, otherStamp)
    | other -> Assert.Fail $"%A{other}"