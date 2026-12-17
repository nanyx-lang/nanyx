module Nanyx.Compiler.Tests.Features.MergedImportTables

open Xunit
open NyxCompiler

let private table (entries: (int * string) list) = Map.ofList entries

[<Fact>]
let ``An import's table merged into a smaller one keeps the import's entries over those of the same key`` () =
    let from = table [ for i in 1..50 -> i, $"from {i}" ]
    let into = table [ 3, "into 3"; 99, "into 99" ]
    let merged = ImportMerging.addEntries from into
    Assert.Equal<Map<int, string>>(from |> Map.add 99 "into 99", merged)

[<Fact>]
let ``An import's table merged into a larger one takes the place of its entries of the same key`` () =
    let from = table [ 3, "from 3"; 99, "from 99" ]
    let into = table [ for i in 1..50 -> i, $"into {i}" ]
    let merged = ImportMerging.addEntries from into
    Assert.Equal<Map<int, string>>(into |> Map.add 3 "from 3" |> Map.add 99 "from 99", merged)

[<Fact>]
let ``An import's table whose entries a table has already leaves it as it is`` () =
    // Each module of the standard library gives again the names the prelude's definitions are written by.
    let into = table [ for i in 1..50 -> i, $"written {i}" ]
    let from = table [ 1, "written 1"; 2, "written 2" ]
    Assert.Same(into, ImportMerging.addEntries from into)
    Assert.Same(into, ImportMerging.addEntries Map.empty into)
    Assert.Same(from, ImportMerging.addEntries from Map.empty)
