module Nanyx.Compiler.Tests.Features.Tooling.LibrarySearch

open System
open Xunit
open NyxCompiler
open NyxCompiler.LibrarySearch
open Nanyx.Compiler.Tests.TestSupport

// Searching the standard library, and the packages a build can use, by name, by type, or both (`nanyx search`).

/// What matches `query`, best first.
let private search (query: string) =
    match parse query with
    | Ok parsed -> LibrarySearch.search (Func<_, _>(fun _ -> "")) [] parsed
    | Error message -> failwith message

/// The match named `name` among those for `query`, and its place in them.
let private find (query: string) (name: string) =
    let matches = search query
    match matches |> List.tryFindIndex (fun found -> found.Name = name) with
    | Some index -> index, matches.[index]
    | None -> failwith $"""{name} does not match {query}; these do: {matches |> List.map _.Name |> String.concat ", "}"""

let private parsed (query: string) = parse query |> Result.defaultWith failwith

let private isFound (query: string) (name: string) =
    search query |> List.exists (fun found -> found.Name = name)

[<Fact>]
let ``A query is a name, a type, or a name and a type`` () =
    Assert.Equal(Ok { Name = Some "string.trim"; Type = None }, parse "string.trim")
    Assert.Equal(Some (TyFunc(TyPrimitive "bool", TyPrimitive "string", [])), (parse "bool -> string" |> Result.toOption |> Option.get).Type)
    Assert.Equal(Some "trim", (parse "trim: string -> string" |> Result.toOption |> Option.get).Name)

[<Fact>]
let ``A query that is not a type is reported`` () =
    match parse "bool -> " with
    | Error message -> Assert.StartsWith("`bool ->` is not a type", message)
    | Ok parsed -> failwith $"%A{parsed}"

[<Fact>]
let ``A name finds the names that contain it, the one it names first`` () =
    let matches = search "trim"
    Assert.Equal("string.trim", matches.Head.Name)
    Assert.Contains(matches, fun found -> found.Name = "string.trimStart")
    Assert.Equal(Some "import nanyx/string", matches.Head.Import)

[<Fact>]
let ``An export's type variables are instantiated`` () =
    let _, length = find "list(int) -> int" "list.length"
    Assert.Equal(Instantiated, length.Rank)

[<Fact>]
let ``A query's variables stand for any type, but the same one each time`` () =
    let _, hash = find "a -> a" "int.hash"
    Assert.Equal(Instantiated, hash.Rank)
    Assert.False(isFound "a -> a" "int.toString")

[<Fact>]
let ``A variable never stands for a generic nominal type that holds it`` () =
    // `MRef.new: a -> MRef(a)` against `a -> a` would bind `a` to `MRef(a)`.
    Assert.False(isFound "a -> a" "MRef.new")

[<Fact>]
let ``A generic nominal type is matched by its arguments too`` () =
    // `MRef(a)` is in `Memory`'s scope, which the query does not write.
    let _, made = find "a -> MRef(a)" "MRef.new"
    Assert.Equal(Equal, made.Rank)
    let _, atInt = find "int -> MRef(int)" "MRef.new"
    Assert.Equal(Instantiated, atInt.Rank)
    Assert.False(isFound "MRef(int) -> string" "MRef.new")

[<Fact>]
let ``A function's inputs may come in any order`` () =
    let _, filter = find "(a -> bool), list(a) -> list(a)" "list.filter"
    Assert.Equal(Reordered, filter.Rank)
    let _, inOrder = find "list(a), (a -> bool) -> list(a)" "list.filter"
    Assert.Equal(Equal, inOrder.Rank)

[<Fact>]
let ``A context is satisfied by an instance at the matched type, or shown as still needed`` () =
    let _, atBool = find "bool -> string" "ToString(a).toString"
    Assert.Equal(Instantiated, atBool.Rank)
    Assert.Empty(atBool.Needs)
    let _, atAny = find "a -> string" "ToString(a).toString"
    Assert.Equal(NeedsContexts, atAny.Rank)
    Assert.Equal<string list>([ "ToString(a)" ], atAny.Needs)

[<Fact>]
let ``A context is satisfied by an instance derived from the type's parts`` () =
    let _, atList = find "list(int) -> string" "ToString(a).toString"
    Assert.Equal(Instantiated, atList.Rank)
    Assert.Empty(atList.Needs)
    let _, atNested = find "list((int, #some(string) | #none)) -> string" "ToString(a).toString"
    Assert.Empty(atNested.Needs)
    // A part with no instance of its own, a function, leaves the context needed.
    let _, atFunctions = find "list(int -> int) -> string" "ToString(a).toString"
    Assert.Equal<string list>([ "ToString(list(int -> int))" ], atFunctions.Needs)

[<Fact>]
let ``An attached definition is found by the type it attaches to, as its first input`` () =
    let _, lines = find "string -> list(string)" "string.lines"
    Assert.Equal(Equal, lines.Rank)
    let _, contains = find "string, string -> bool" "string.contains"
    Assert.Equal(Equal, contains.Rank)

[<Fact>]
let ``Equal types come first, then instantiated ones, then reordered ones, then ones that need contexts`` () =
    let equalIndex, _ = find "bool -> string" "bool.toString"
    let instantiatedIndex, _ = find "bool -> string" "ToString(a).toString"
    Assert.True(equalIndex < instantiatedIndex)
    let matches = search "(a -> bool), list(a) -> list(a)"
    let ranks = matches |> List.map _.Rank
    Assert.Equal<MatchRank list>(List.sort ranks, ranks)
    Assert.Contains(Reordered, ranks)
    Assert.Contains(NeedsContexts, ranks)

[<Fact>]
let ``Within a rank shorter names come first`` () =
    let matches = search "string -> list(string)" |> List.filter (fun found -> found.Rank = Equal)
    let lengths = matches |> List.map _.Name.Length
    Assert.Equal<int list>(List.sort lengths, lengths)

[<Fact>]
let ``Reserved names are never shown`` () =
    Assert.Empty(search "__")
    Assert.DoesNotContain(search "a -> string", fun found -> found.Name.Contains "__")

[<Fact>]
let ``A name and a type together find what has both`` () =
    let matches = search "trim: string -> string"
    Assert.Equal("string.trim", matches.Head.Name)
    Assert.All(matches, fun found -> Assert.Contains("trim", found.Name, StringComparison.OrdinalIgnoreCase))

[<Fact>]
let ``A match has its doc comment`` () =
    let _, trim = find "trim" "string.trim"
    Assert.True(trim.Doc |> Option.exists (fun doc -> doc.Length > 0), $"%A{trim.Doc}")

[<Fact>]
let ``A module's exports are read once per process`` () =
    Assert.Same(LibraryCatalog.moduleExports "text", LibraryCatalog.moduleExports "text")

[<Fact>]
let ``A library module is compiled from the checked library, checking nothing`` () =
    let started = Collections.Concurrent.ConcurrentBag<string>()
    let listener =
        { new CompileListener with
            member _.FileStarted _ = ()
            member _.ModuleStarted name = started.Add name
            member _.ModuleFinished(_, _) = ()
            member _.ModuleReused _ = () }
    let result = Compiler.compileStandardLibraryModuleReporting listener "text"
    Assert.True(result.TypeChecked)
    Assert.Empty(started)

[<Fact>]
let ``A search finds a path dependency's exports, with their import and doc comment`` () =
    use package =
        appWithPathDependency
            [ "strings.nyx",
              """--| Shouting.
export module strings

--| `s`, shouted.
export def shout: string -> string = { s -> s ++ "!" }
""" ]
    let matches = LibrarySearch.search (Func<_, _>(fun _ -> "")) (dependenciesOfApp package) (parsed "string -> string")
    let shout = matches |> List.find (fun found -> found.Name = "shout")
    Assert.Equal((Equal, Some "import acme.util/strings", Some "`s`, shouted."), (shout.Rank, shout.Import, shout.Doc))
    Assert.DoesNotContain(search "string -> string", fun found -> found.Name = "shout")

[<Fact>]
let ``A query is unified only with the exports whose shape fits it`` () =
    use package = appWithPathDependency [ "many.nyx", manyDefs 2_000 ]
    let packages = dependenciesOfApp package
    // The dependency's 2,000 `int -> int` defs give a query of another result no more work.
    Assert.Equal(typeMatchesTried [] (parsed "int -> string"), typeMatchesTried packages (parsed "int -> string"))
    Assert.True(typeMatchesTried [] (parsed "int -> string") * 4 < typeMatchesTried [] (parsed "a"))
    let matches = LibrarySearch.search (Func<_, _>(fun _ -> "")) packages (parsed "int -> int")
    Assert.Equal(2_000, matches |> List.filter (fun found -> found.Import = Some "import acme.util/many") |> List.length)