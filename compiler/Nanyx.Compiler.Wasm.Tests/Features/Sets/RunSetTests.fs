module TranspilerWasmTests.Features.Sets.Run

open Xunit
open TranspilerWasmTestHelpers

/// A program that runs `lines` in its entry point, after the definitions in `definitions`. `show` writes a bool as `T`
/// or `F`, and `ints` writes a set of ints in order.
let private program (definitions: string list) (lines: string list) =
    [ """def show = { b -> if b then "T" else "F" }"""
      """def ints = { (s: Set(int)) -> Set.toList(s) \list.map(int.toString) \list.fold("", { acc, n -> acc ++ n }) }"""
      yield! definitions
      ""
      "@entry"
      "def main = {"
      yield! lines |> List.map (fun line -> "  " + line)
      "}" ]
    |> String.concat "\n"

[<Fact>]
let ``Run - a set holds each element once, in one order however it was built`` () =
    program
        []
        [ "def s = Set.fromList([3, 1, 3, 2, 1])"
          "println(ints(s))"
          """println("{Set.length(s)}")"""
          "println(ints(s \\insert(4) \\insert(1)))"
          "println(ints(Set.remove(s, 1)))"
          """println("{Set.length(Set.empty \insert(5))}")""" ]
    |> runSource
    |> assertRan "123\n3\n1234\n23\n1\n"

[<Fact>]
let ``Run - contains says whether a set holds an element`` () =
    program
        []
        [ """def s = Set.fromList(["tea", "cake"])"""
          """println(show(Set.contains(s, "te" ++ "a")))"""
          """println(show(s \contains("pie")))""" ]
    |> runSource
    |> assertRan "T\nF\n"

[<Fact>]
let ``Run - union, intersection and difference`` () =
    program
        []
        [ "def a = Set.fromList([1, 2, 3])"
          "def b = Set.fromList([2, 3, 4])"
          "println(ints(Set.union(a, b)))"
          "println(ints(Set.intersection(a, b)))"
          "println(ints(Set.difference(a, b)))" ]
    |> runSource
    |> assertRan "1234\n23\n1\n"

[<Fact>]
let ``Run - records, tuples and tags can be elements, compared by their structure`` () =
    program
        [ "type Point = (x: int, y: int)"
          "type Colour = #red | #green | #blue"
          "def add: Set(Colour), Colour -> Set(Colour) = { s, c -> s \\insert(c) }" ]
        [ "def points = Set.fromList([Point(x = 1, y = 2), Point(x = 1, y = 2), Point(x = 3, y = 4)])"
          """println("{Set.length(points)} {show(Set.contains(points, Point(x = 3, y = 4)))}")"""
          """def pairs = Set.fromList([(1, "a"), (1, "a"), (2, "a")])"""
          """println("{Set.length(pairs)}")"""
          "def colours = add(add(add(Set.empty, #red), #green), #red)"
          """println("{Set.length(colours)} {show(Set.contains(colours, #blue))}")""" ]
    |> runSource
    |> assertRan "2 T\n2\n2 F\n"

[<Fact>]
let ``Run - a for loop walks a set's elements`` () =
    program
        []
        [ """for Set.fromList([2, 1, 2]) | n -> println("{n}")""" ]
    |> runSource
    |> assertRan "1\n2\n"

[<Fact>]
let ``Run - isEmpty says whether a set has no elements`` () =
    program
        []
        [ """def none: Set(int) = Set.empty"""
          """println(show(Set.isEmpty(none)))"""
          """println(show(Set.fromList([1]) \Set.isEmpty))"""
          """println(show(Set.isEmpty(Set.remove(Set.fromList([1]), 1))))""" ]
    |> runSource
    |> assertRan "T\nF\nT\n"

[<Fact>]
let ``Run - fold walks a set's elements in order`` () =
    program
        []
        [ """def s = Set.fromList([3, 1, 2])"""
          """println("{s \Set.fold(0, { total, n -> total + n })}")"""
          """println(s \Set.fold("", { acc, n -> acc ++ "{n}" }))""" ]
    |> runSource
    |> assertRan "6\n123\n"

[<Fact>]
let ``Run - map gives the set of what a function makes of each element`` () =
    program
        []
        [ """def s = Set.fromList([1, 2, 3])"""
          """println("{s \Set.map { % 2 } \Set.length}")"""
          """println(ints(s \Set.map { % 2 }))"""
          """println(ints(s \Set.map { * 10 }))""" ]
    |> runSource
    |> assertRan "2\n01\n102030\n"

[<Fact>]
let ``Run - filter keeps the elements that pass the test`` () =
    program
        []
        [ """def s = Set.fromList([1, 2, 3, 4])"""
          """println(ints(s \Set.filter { n -> n % 2 == 0 }))"""
          """println(show(s \Set.filter({ n -> n > 9 }) \Set.isEmpty))""" ]
    |> runSource
    |> assertRan "24\nT\n"

[<Fact>]
let ``Run - isSubset says whether another set holds every element`` () =
    program
        []
        [ """println(show(Set.isSubset(Set.fromList([1]), Set.fromList([1, 2]))))"""
          """println(show(Set.isSubset(Set.fromList([1, 3]), Set.fromList([1, 2]))))"""
          """println(show(Set.isSubset(Set.empty, Set.fromList([1]))))"""
          """println(show(Set.fromList([2, 1]) \Set.isSubset(Set.fromList([1, 2]))))""" ]
    |> runSource
    |> assertRan "T\nF\nT\nT\n"

[<Fact>]
let ``Run - a set is written as a list of its elements is`` () =
    program
        [ """def noElements: Set(int) = Set.empty""" ]
        [ """println(Set.fromList([3, 1, 3]))"""
          """println("{Set.fromList(["tea", "cake"])}")"""
          """println((name = "s", s = Set.fromList([#a, #b])))"""
          """println([Set.fromList([1]), noElements])""" ]
    |> runSource
    |> assertRan "[1, 3]\n[tea, cake]\n(name = s, s = [#a, #b])\n[[1], []]\n"

[<Fact>]
let ``Run - Set.find and Set.selectOne give an element that passes, or #notFound`` () =
    program
        []
        [ "def s = Set.fromList([3, 8, 5])"
          """println(s \Set.find { n -> n % 2 == 0 })"""
          """println(s \Set.find { n -> n > 10 })"""
          """println(s \Set.selectOne { n -> seq { if n > 6 then yield n * 2 } })"""
          """println(s \Set.selectOne { n -> seq { if n > 10 then yield n } })""" ]
    |> runSource
    |> assertRan "#some(8)\n#notFound\n#some(16)\n#notFound\n"
[<Fact>]
let ``Run - a set of a type that holds a function and has its own equality and hash`` () =
    // Issue #4020: the order a bucket keeps its keys in met the function and stopped with NYX0302.
    program
        [ "type Box = private (f: () -> int)"
          "def Box.compare: Box, Box -> #less | #equal | #greater = { a, b -> int.compare(a.f(), b.f()) }"
          "def Box.`==`: Box, Box -> bool = { a, b -> a.f() == b.f() }"
          "def Box.hash: Box -> int = { b -> b.f() }"
          "type Clash = private (f: () -> int)"
          "def Clash.`==`: Clash, Clash -> bool = { a, b -> a.f() == b.f() }"
          "def Clash.hash: Clash -> int = { _ -> 0 }" ]
        [ """println("{Set.fromList([Box(f = { 2 }), Box(f = { 1 })]) \length}")"""
          // Every key's hash is the same, so they share one bucket.
          """def clashes = Set.fromList([Clash(f = { 1 }), Clash(f = { 2 }), Clash(f = { 1 }), Clash(f = { 3 })])"""
          """println("{Set.length(clashes)}")"""
          """println(show(Set.contains(clashes, Clash(f = { 2 }))))"""
          """println(show(Set.fromList([Clash(f = { 1 }), Clash(f = { 2 })]) == Set.fromList([Clash(f = { 2 }), Clash(f = { 1 })])))""" ]
    |> runSource
    |> assertRan "2\n3\nT\nT\n"

[<Fact>]
let ``Run - a set of a type that holds a Lazy and has its own equality and hash`` () =
    // Issue #4020: a lazy value holds a function until it is read.
    program
        [ "type Cell = private (n: int, l: Lazy(int))"
          "def Cell.`==`: Cell, Cell -> bool = { a, b -> a.n == b.n }"
          "def Cell.hash: Cell -> int = { _ -> 0 }"
          "def cell = { n -> Cell(n = n, l = lazy({ n * 10 })) }" ]
        [ "def cells = Set.fromList([cell(1), cell(2), cell(1), cell(3)])"
          """println("{Set.length(cells)}")"""
          """println(show(Set.contains(cells, cell(3))))"""
          """println(show(Set.remove(cells, cell(2)) \contains(cell(2))))""" ]
    |> runSource
    |> assertRan "3\nT\nF\n"
