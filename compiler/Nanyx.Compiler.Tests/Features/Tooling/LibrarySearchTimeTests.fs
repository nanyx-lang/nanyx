/// Searching the standard library and a large dependency by type, in time that stays short.
[<Xunit.Collection(Nanyx.TestTiming.collection)>]
module Nanyx.Compiler.Tests.Features.Tooling.LibrarySearchTime

open System
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A query is unified with every export whose shape fits it (see `LibrarySearch.typeMatchesTried`), so a dependency of
// thousands of defs costs a search for one of their shape a pass over them, and any other search nothing. Once the
// first search has indexed the library and compiled the dependency, a search over both is quick: one that matches all
// 2,000 defs took about 110 ms on a developer's machine.
[<Fact; Trait("Category", "Timing")>]
let ``A search over the standard library and a dependency of 2,000 defs takes under 500 ms`` () =
    use package = appWithPathDependency [ "many.nyx", manyDefs 2_000 ]
    let packages = dependenciesOfApp package
    let search (query: string) =
        LibrarySearch.parse query |> Result.defaultWith failwith |> LibrarySearch.search (Func<_, _>(fun _ -> "")) packages
    search "int -> int" |> ignore
    for query in [ "int -> int"; "string -> list(string)"; "(a -> bool), list(a) -> list(a)" ] do
        let milliseconds = Nanyx.TestTiming.millisecondsOf (fun () -> search query |> ignore)
        Assert.True(milliseconds < 500.0, $"Searching for {query} took {milliseconds:F0} ms")