/// Tidying a function's WebAssembly text once it is emitted (#3650, see `WatPeephole`): no unit pushed only to be
/// dropped, and no local set only to be read back by the next instruction.
module TranspilerWasmTests.Features.Core.Peephole

open System.Text.RegularExpressions
open Xunit
open TranspilerWasmTestHelpers

/// The instructions of a function's text, without its place markers and blank lines.
let private instructions (text: string) =
    text.Split '\n' |> Array.map _.Trim() |> Array.filter (fun line -> line <> "" && not (line.StartsWith ";;"))

/// How many times an instruction for which `first` holds is followed at once by one for which `second` does.
let private pairs (first: string -> bool) (second: string -> string -> bool) (text: string) =
    instructions text |> Array.pairwise |> Array.filter (fun (a, b) -> first a && second a b) |> Array.length

/// The `local.set $x` followed at once by `local.get $x` in `text`.
let private setThenGet (text: string) =
    pairs (fun a -> a.StartsWith "local.set ") (fun a b -> b = "local.get " + a.Substring "local.set ".Length) text

/// The constants and local reads followed at once by `drop` in `text`.
let private pushedThenDropped (text: string) =
    pairs (fun a -> a.StartsWith "i32.const " || a.StartsWith "i64.const " || a.StartsWith "local.get ") (fun _ b -> b = "drop") text

let private hello = normalized "println(\"hi\")\n"

[<Fact>]
let ``Hello world's start function drops no unit and reads back no local it just set`` () =
    let start = functionText "__nanyx_start" (transpileWat hello)
    Assert.Equal(0, pushedThenDropped start)
    Assert.Equal(0, setThenGet start)
    Assert.Equal(0, Regex.Matches(start, @"i32\.const 0\s+(;;[^\n]*\s+)*local\.get \$\S+\s+call \$__nanyx_drop_string\s+drop").Count)
    runSource hello |> assertRan "hi\n"

[<Fact>]
let ``No function of a program drops a unit it pushed or reads back a local it just set`` () =
    let source =
        normalized """import nanyx/collections.mutable

def total: int -> int = { n ->
  memory {
    def items = MList.empty()
    for 1..n | i -> items += i * 2
    MList.set(items, 0, 7)
    MList.length(items) + someOr(MList.at(items, 0), 0)
  }
}

println(total(5))
"""
    let wat = transpileWat source
    Assert.Equal(0, pushedThenDropped wat)
    Assert.Equal(0, setThenGet wat)
    runSource source |> assertRan "12\n"

[<Fact>]
let ``A local set and read later as well as at once is kept, with a tee`` () =
    let source =
        normalized """def twice: int -> int = { n ->
  def m = n * 3
  m + m
}

def run: int -> int = { n -> if n == 0 then twice(n + 1) else run(n - 1) }

println(run(2))
"""
    let body = functionText "run" (transpileWat source)
    Assert.Equal(0, setThenGet body)
    runSource source |> assertRan "6\n"
