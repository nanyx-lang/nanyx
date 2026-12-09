module TranspilerWasmTests.Features.Matching.RangePatterns

open Xunit
open TranspilerWasmTestHelpers

// Range patterns: `| 1..9 ->` matches the integers from 1 to 9, and `| 0..<10 ->` leaves its end out.

[<Fact>]
let ``Run - a range pattern matches its ints, and one written with ..< leaves out its end`` () =
    let source = """
def size: int -> string = { n ->
  match n
    | 0..<10 -> "one digit"
    | 10..99 -> "two digits"
    | -9..<0 -> "small negative"
    | _ -> "other"
}

for [0, 9, 10, 99, 100, -1, -9, -10] | n -> println("{n}: {size(n)}")
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "0: one digit\n9: one digit\n10: two digits\n99: two digits\n100: other\n-1: small negative\n-9: small negative\n-10: other\n"

[<Fact>]
let ``Run - a range pattern on an unsigned sized integer compares without its sign`` () =
    let source = """
def half: UInt8 -> string = { b ->
  match b
    | 0..<128 -> "low"
    | _ -> "high"
}

def low: UInt8 = 127
def high: UInt8 = 200

println(half(low))
println(half(high))
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "low\nhigh\n"

[<Fact>]
let ``Run - a range pattern inside a tag and a tuple`` () =
    let source = """
def describe: (#some(int) | #none), int -> string = { o, n ->
  match o, n
    | #some(1..3), 0..<2 -> "both small"
    | #some(_), _ -> "some"
    | #none, _ -> "none"
}

println(describe(#some(2), 1))
println(describe(#some(2), 2))
println(describe(#none, 0))
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "both small\nsome\nnone\n"

[<Fact>]
let ``Run - an empty range pattern matches nothing, at the first value of its type too`` () =
    // `..<` leaving out `int.minValue`, or `0` on an unsigned type, holds no value: its last value isn't one less.
    let source = """
def f: int -> string = { n ->
  match n
    | -9223372036854775808..<-9223372036854775808 -> "empty"
    | 3..<3 -> "empty"
    | _ -> "other"
}

def g: UInt8 -> string = { n ->
  match n
    | 0..<0 -> "empty"
    | _ -> "other"
}

def three: UInt8 = 3

println(f(0))
println(f(-9223372036854775808))
println(f(9223372036854775807))
println(g(three))
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "other\nother\nother\nother\n"
