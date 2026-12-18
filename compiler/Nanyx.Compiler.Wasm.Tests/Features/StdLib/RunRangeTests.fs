module TranspilerWasmTests.Features.StdLib.Ranges

open Xunit
open TranspilerWasmTestHelpers

// Ranges counted through, of any type with an `Enumerable` and an `Ord` (#1700): `seq[a..b]` is `seq.range(a, b)`, a`n// `for` loop over a range counts through it, and a range of `int`s still counts.

[<Fact>]
let ``Run - a range of ints counts, as a value and in a for loop`` () =
    let source = """
def sumTo: int -> int = { n -> seq[1..n] \seq.fold(0, { total, x -> total + x }) }

for 1..3 | i -> println(i)
for ["a", "b"], 1.. | letter, n -> println("{n}. {letter}")
println(sumTo(10))
println(seq[0..] \seq.take(3) \seq.toList)
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "1\n2\n3\n1. a\n2. b\n55\n[0, 1, 2]\n"

[<Fact>]
let ``Run - a range that reaches int.maxValue stops at it, in a for loop and as a sequence`` () =
    // Each counts on from a value only once it knows the value isn't the last, which could be `int.maxValue` (#3732).
    let source = """
for 9223372036854775806..9223372036854775807 | n -> println(n)
for 9223372036854775806..<9223372036854775807 | n -> println(n)
for [1, 2, 3], 9223372036854775806.. | a, n -> println("{a} {n}")
for seq[1..3], 9223372036854775806..9223372036854775807 | a, n -> println("{a} {n}")
for seq[1..3], 9223372036854775806.. | a, n -> println("{a} {n}")
println(seq[9223372036854775806..9223372036854775807] \seq.toList)
println(seq[9223372036854775806..] \seq.toList)
println("done")
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "9223372036854775806\n9223372036854775807\n9223372036854775806\n1 9223372036854775806\n2 9223372036854775807\n1 9223372036854775806\n2 9223372036854775807\n1 9223372036854775806\n2 9223372036854775807\n[9223372036854775806, 9223372036854775807]\n[9223372036854775806, 9223372036854775807]\ndone\n"

[<Fact>]
let ``Run - an empty range has no elements`` () =
    let source = """
for 3..1 | i -> println(i)
println(seq[5..1] \seq.toList)
println(list.length(seq[1..0] \seq.toList))
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "[]\n0\n"

[<Fact>]
let ``Run - a range of a type with an attached next and compare`` () =
    let source = """
type Point = protected (x: int, y: int)

def Point.next: Point -> #some(Point) | #last = { p -> #some(Point(x = p.x + 1, y = p.y + 1)) }

def Point.compare: Point, Point -> #less | #equal | #greater = { p1, p2 ->
  int.compare(p1.x + p1.y, p2.x + p2.y)
}

def points = Point(x = 1, y = 1)..Point(x = 3, y = 3)

for points | p -> println("{p.x}, {p.y}")
println(points \Interval.toSeq \seq.map { p -> p.x } \seq.toList)
for Point(x = 0, y = 0).., [10, 20] | p, n -> println("{n}: {p.x}")
println(list.length(seq[Point(x = 2, y = 2)..Point(x = 1, y = 1)] \seq.toList))
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "1, 1\n2, 2\n3, 3\n[1, 2, 3]\n10: 0\n20: 1\n0\n"

[<Fact>]
let ``Run - a range of chars counts through the Unicode scalar values, skipping the surrogates`` () =
    let source = """
def a: char = "a"
def e: char = "e"

for a..e | c -> println(c)

def beforeSurrogates: char = "\u{D7FE}"
def afterSurrogates: char = "\u{E001}"
println(seq[beforeSurrogates..afterSurrogates] \seq.map { c -> char.toInt(c) } \seq.toList)

def nextToLast: char = "\u{10FFFE}"
def last: char = "\u{10FFFF}"
println(seq[nextToLast..last] \seq.map { c -> char.toInt(c) } \seq.toList)
println(char.next(e))
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "a\nb\nc\nd\ne\n[55294, 55295, 57344, 57345]\n[1114110, 1114111]\n#some(f)\n"

[<Fact>]
let ``Run - the last char has no next, and a range from it ends there`` () =
    let source = """
def last: char = "\u{10FFFF}"
println(char.next(last))
println(seq[last..] \seq.map { c -> char.toInt(c) } \seq.toList)
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "#last\n[1114111]\n"

[<Fact>]
let ``Run - a function that requires Enumerable and Ord makes a range of its type variable`` () =
    let source = """
def between: [Enumerable(a), Ord(a)] a, a -> list(a) = { first, last -> seq[first..last] \seq.toList }

type Day = protected (n: int)

def Day.next: Day -> #some(Day) | #last = { d -> #some(Day(n = d.n + 1)) }

def Day.compare: Day, Day -> #less | #equal | #greater = { a, b -> int.compare(a.n, b.n) }

println(between(3, 5))
println(between(Day(n = 1), Day(n = 3)) \list.map { d -> d.n })
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "[3, 4, 5]\n[1, 2, 3]\n"

[<Fact>]
let ``A range of a type with no next is missing its Enumerable`` () =
    let source = """
type Name = protected (s: string)

def Name.compare: Name, Name -> #less | #equal | #greater = { a, b -> string.compare(a.s, b.s) }

def names = seq[Name(s = "a")..Name(s = "b")]
"""
    (checkScript (source.ReplaceLineEndings "\n")).StandardOutput
    |> assertDiagnostic "NYX0205" "Missing context 'Enumerable(Name)'" "main.nyx:6:17" "'Sequence.range' requires the context 'Enumerable(Name)'"

[<Fact>]
let ``A range of ints counts without passing an Enumerable`` () =
    let source = """
def sumTo: int -> int = { n -> seq[1..n] \seq.fold(0, { total, x -> total + x }) }

def count: int -> () = { n ->
  for 1..n | i -> println(i)
}

count(3)
println(sumTo(3))
println(seq[0..] \seq.take(2) \seq.toList)
"""
    let wat = transpileWatNotInlined (source.ReplaceLineEndings "\n")
    Assert.Equal(0, countOccurrences "call $Seq_range" wat)
    Assert.Equal(0, countOccurrences "call $Seq_from" wat)
    Assert.Equal(0, countOccurrences "Int_next" wat)
    // The `for` loop counts: only `sumTo`'s range is made.
    Assert.Equal(1, countOccurrences "call $__intRange" (functionText "sumTo" wat))
    Assert.Equal(0, countOccurrences "call $__intRange" (functionText "count" wat))

[<Fact>]
let ``Run - a range written with ..< leaves out its end`` () =
    let source = """
def digits = 0..<4

for 0..<3 | i -> println(i)
println([1..<4])
println(seq[5..<5] \seq.toList)
println(digits)
println(digits \Interval.contains(4))
println(digits \Interval.intersect(2..10))
for [1, 2, 3], 0..<2 | x, i -> println("{i}: {x}")
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "0\n1\n2\n[1, 2, 3]\n[]\n0..<4\nfalse\n2..<4\n0: 1\n1: 2\n"

[<Fact>]
let ``A range not walked is an interval`` () =
    let source = """
def r = 1..5
def endless = 3..

println(r)
println(r \Interval.contains(5))
println(endless \Interval.contains(1000000))
println(r \Interval.length)
println(endless \Interval.length)
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "1..5\ntrue\ntrue\n#some(4)\n#unbounded\n"

[<Fact>]
let ``A for loop over ..< counts without making a sequence`` () =
    let source = """
def count: int -> () = { n ->
  for 0..<n | i -> println(i)
}

count(3)
"""
    let wat = transpileWatNotInlined (source.ReplaceLineEndings "\n")
    Assert.Equal(0, countOccurrences "call $__intUntil" (functionText "count" wat))
    Assert.Equal(0, countOccurrences "Seq_until" wat)

[<Fact>]
let ``A range of string literals expected to be chars is a range of chars`` () =
    let source = """
def letters: Interval(char) = "a".."e"
def counted: seq(char) = seq["x".."z"]

for letters | c -> println(c)
println(counted \seq.toList)
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "a\nb\nc\nd\ne\n[x, y, z]\n"

[<Fact>]
let ``A string literal bound beside a char bound is a char`` () =
    let source = """
def a: char = "a"
def z: char = "z"

for a.."c" | c -> println(c)
for "x"..z | c -> println(c)
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "a\nb\nc\nx\ny\nz\n"
