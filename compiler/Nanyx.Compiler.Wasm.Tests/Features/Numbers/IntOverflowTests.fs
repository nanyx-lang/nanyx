/// `+`, `-` and `*` on ints are written where they are used, with a test of whether the result fits (#4306, see
/// `IntArithmeticCode`). The test depends on which operand is a constant, so each operator is tried with none, with the
/// first and with the second, at the edges of an int and of what the test decides by itself.
module TranspilerWasmTests.Features.Numbers.IntOverflows

open Xunit
open TranspilerWasmTestHelpers

/// The edges of an int, the values around 0, and those around the ends of an `Int32` and the root of the largest int,
/// where the test of a product changes its answer.
let private edges =
    [ System.Int64.MinValue; System.Int64.MinValue + 1L; -4611686018427387904L; -3037000500L; -2147483649L; -2147483648L; -2147483647L
      -2L; -1L; 0L; 1L; 2L
      2147483647L; 2147483648L; 3037000499L; 3037000500L; 4611686018427387904L; System.Int64.MaxValue - 1L; System.Int64.MaxValue ]

/// `value` as Nanyx writes it: the smallest int has no literal.
let private literal (value: int64) = if value = System.Int64.MinValue then $"({value + 1L} - 1)" else $"({value})"

let private exact (op: string) (left: int64) (right: int64) =
    match op with
    | "+" -> bigint left + bigint right
    | "-" -> bigint left - bigint right
    | _ -> bigint left * bigint right

let private fits (value: bigint) = value >= bigint System.Int64.MinValue && value <= bigint System.Int64.MaxValue

/// `hidden` gives what it is given, but calls itself, so it isn't inlined and what it gives isn't known.
let private hidden = "def hidden: int -> int = { n -> if n == 77 then hidden(n + 1) else n }\n"

/// `left op right` with neither operand known, then with the first, then with the second.
let private forms (op: string) (left: int64) (right: int64) =
    [ $"hidden({literal left}) {op} hidden({literal right})"
      $"{literal left} {op} hidden({literal right})"
      $"hidden({literal left}) {op} {literal right}" ]

[<Theory>]
[<InlineData("+")>]
[<InlineData("-")>]
[<InlineData("*")>]
let ``Run - int arithmetic that fits is exact, whichever operand is known`` (op: string) =
    let cases =
        [ for left in edges do
              for right in edges do
                  if fits (exact op left right) then left, right ]
    let checks =
        cases
        |> List.mapi (fun index (left, right) ->
            let result = literal (int64 (exact op left right))
            let compared = forms op left right |> List.map (fun form -> $"({form}) == {result}") |> String.concat " and "
            $"def case{index}: () -> bool = {{ -> {compared} }}\nif not case{index}() then println(\"{left} {op} {right}\")\n")
    runSource (hidden + String.concat "" checks + "println(\"done\")\n") |> assertRan "done\n"

[<Theory>]
[<InlineData("+", 9223372036854775807L, 1L)>]
[<InlineData("+", 1L, 9223372036854775807L)>]
[<InlineData("+", -9223372036854775808L, -1L)>]
[<InlineData("+", -9223372036854775808L, -9223372036854775808L)>]
[<InlineData("-", -9223372036854775808L, 1L)>]
[<InlineData("-", 9223372036854775807L, -1L)>]
[<InlineData("-", 0L, -9223372036854775808L)>]
[<InlineData("*", 4611686018427387904L, 2L)>]
[<InlineData("*", 2L, 4611686018427387904L)>]
[<InlineData("*", -9223372036854775808L, -1L)>]
[<InlineData("*", -1L, -9223372036854775808L)>]
[<InlineData("*", 3037000500L, 3037000500L)>]
let ``Run - int arithmetic that doesn't fit stops the program, whichever operand is known`` (op: string, left: int64, right: int64) =
    Assert.False(fits (exact op left right))
    for form in forms op left right do
        let outcome = runSource $"{hidden}println(\"before\")\nprintln({form})\n"
        Assert.Equal("before\n", outcome.StandardOutput)
        Assert.StartsWith("Runtime error: integer overflow: the result is out of the range of int", outcome.StandardError)
        Assert.Equal(1, outcome.ExitCode)

[<Fact>]
let ``Run - operands are evaluated in order, once each`` () =
    normalized """def noisy: [Console] int -> int = { n ->
  println("{n}")
  if n == 77 then noisy(n + 1) else n
}

println(noisy(1) + noisy(2))
println(noisy(3) - noisy(4))
println(noisy(5) * noisy(6))
"""
    |> runSource
    |> assertRan "1\n2\n3\n3\n4\n-1\n5\n6\n30\n"

[<Fact>]
let ``A range's count needs no check, since the range ends before it could overflow`` () =
    let source = "for 9_223_372_036_854_775_806..9_223_372_036_854_775_807 | i -> println(i)\nfor 0..<2 | i -> println(i)\n"
    Assert.Equal(0, countOccurrences "$__nanyx_int_add" (transpileWat source))
    runSource source |> assertRan "9223372036854775806\n9223372036854775807\n0\n1\n"
