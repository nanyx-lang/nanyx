/// The constant items of an array literal laid out in the module's data segment and copied into the array with one
/// `memory.copy` (#4001, see `ArrayData`), rather than each written by code of its own. A literal of constants alone is an
/// array in the data segment, which nothing builds or frees.
module TranspilerWasmTests.Features.Arrays.ArrayLiteralData

open Xunit
open TranspilerWasmTestHelpers

let private total =
    normalized """def total: array(int) -> int = { xs ->
  memory {
    mut s = 0
    for xs | x -> s := s + x
    s
  }
}

"""

/// A program whose table is an array literal of the ints `values`, and which prints their total.
let private tableOf (values: int list) =
    let items = values |> List.map string |> String.concat ", "
    total + normalized $"def table: array(int) = Array[{items}]\n\nprintln(total(table))\n"

/// The size of the binary module `source` compiles to.
let private wasmSize (source: string) = (Transpiler.Wasm.WasmBinary.assemble (transpileWat source)).Length

[<Fact>]
let ``An array literal of 4,000 ints takes about their size in the module, not code for each`` () =
    let many = List.init 4000 (fun index -> index % 256)
    // Lowering a literal of thousands of items takes more stack than a test's thread has (#3859).
    let grown = onLargeStack (fun () -> wasmSize (tableOf many) - wasmSize (tableOf [ 1; 2 ]))
    // 8 bytes for each int, and a little for the data segment's own encoding; each written by code took about 35.
    Assert.InRange(grown, 3998 * 8, 3998 * 9)
    onLargeStack (fun () -> runSource (tableOf many)) |> assertRan $"{List.sum many}\n"

[<Fact>]
let ``The constant items are one memory.copy from the data, and the others are written as they were`` () =
    let source =
        normalized """def seven: int -> int = { n -> if n == 0 then 7 else seven(n - 1) }

def mixed: array(int) = Array[1, 2, seven(1), 4, 5, 6]

println(mixed)
"""
    Assert.Equal(2, countOccurrences "memory.copy" (functionText "mixed__build" (transpileWat source)))
    runSource source |> assertRan "[1, 2, 7, 4, 5, 6]\n"

[<Fact>]
let ``A top-level array of constants is read as it is in the data, with nothing built`` () =
    let source =
        normalized """def table: Array(int) = Array[10, 20, 30]

def sumFrom: int -> int = { i ->
  if i == array.length(table) then 0 else (table(i) ?? 0) + sumFrom(i + 1)
}

println(sumFrom(0))
"""
    let wat = transpileWat source
    Assert.DoesNotContain("$table__build", wat)
    Assert.DoesNotContain("$table__built", wat)
    Assert.DoesNotContain("call $table", functionText "sumFrom" wat)
    runSource source |> assertRan "60\n"

[<Fact>]
let ``A literal of constants in a function allocates nothing however often it is called`` () =
    let program (calls: string) =
        normalized $"""def pick: int -> int = {{ i -> array.length(Array[1, 2, 3]) + i }}

println({calls})
"""
    let allocations (calls: string) =
        use ran = instantiateWat (transpileWatWith checkedOptions (program calls)) []
        Assert.Equal(0, ran.LiveBlocks)
        ran.Allocations
    Assert.Equal(allocations "pick(1) + pick(2)", allocations "pick(1) + pick(2) + pick(3) + pick(4)")

[<Fact>]
let ``What would change an array in place copies one in the data, which stays as it was`` () =
    let source =
        normalized """import nanyx/collections.mutable

def table: Array(int) = Array[3, 1, 2]

def doubled = { () -> array.map(table, { x -> x * 2 }) }

def changed: () -> Array(int) = { () ->
  memory {
    def held = MArray.fromArray(table)
    ignore(MArray.set(held, 0, 99))
    MArray.toArray(held)
  }
}

println(doubled())
println(changed())
println(changed())
println(array.reverse(table))
println(array.sort(table))
println(array.map(Array[3, 1, 2], { x -> x + 1 }))
println(table)
"""
    use ran = instantiateWat (transpileWatWith checkedOptions source) []
    Assert.Equal(0, ran.LiveBlocks)
    runSource source
    |> assertRan "[6, 2, 4]\n[99, 1, 2]\n[99, 1, 2]\n[2, 1, 3]\n[1, 2, 3]\n[4, 2, 3]\n[3, 1, 2]\n"

[<Fact>]
let ``Arrays of constants of every size are held in lists and records as others are`` () =
    let source =
        normalized """def flags: Array(bool) = Array[true, false, true]

def bytes: Array(UInt8) = Array[1, 2, 255]

def kept = { n: int -> (all = [Array[n], Array[7, 8]], flags = flags) }

println("{flags} {bytes} {kept(5)}")
println(flags == Array[true, false, true])
"""
    use ran = instantiateWat (transpileWatWith checkedOptions source) []
    Assert.Equal(0, ran.LiveBlocks)
    runSource source
    |> assertRan "[true, false, true] [1, 2, 255] (all = [[5], [7, 8]], flags = [true, false, true])\ntrue\n"

[<Fact>]
let ``Sized integers and negative ints are laid out as their arrays hold them`` () =
    let source =
        normalized """def bytes: array(UInt8) = Array[200, 255, 0]

def shorts: array(Int16) = Array[-1, 300, -32768]

def ints: array(int) = Array[-1, 9_223_372_036_854_775_807, -9_223_372_036_854_775_807 - 1]

println("{bytes} {shorts} {ints}")
"""
    runSource source |> assertRan "[200, 255, 0] [-1, 300, -32768] [-1, 9223372036854775807, -9223372036854775808]\n"
