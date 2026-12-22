/// Where a tuple is written in brackets: only where the parser needs them (#2653).
module Nanyx.Formatter.Tests.Features.TupleBrackets

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A destructuring def's tuple has no brackets, at the top level and in a block`` () =
    unchanged "def x, y = 1, 2\n\ndef main = {\n  def a, b = 3, 4\n  def (e, f) = 7, 8\n  a + b + e + f\n}\n"

[<Fact>]
let ``A destructuring def's tuple written in brackets is written without them`` () =
    "def main = {\n  def c, d = (5, 6)\n  c + d\n}" |> formatsTo "def main = {\n  def c, d = 5, 6\n  c + d\n}"

[<Fact>]
let ``A destructuring def's tuple too long for its line is broken in brackets`` () =
    let formatted = formatWith 30 "def first, second = someLongName, anotherLongName\n"
    Assert.Equal("def first, second = (\n  someLongName\n  anotherLongName\n)\n", formatted)

[<Fact>]
let ``A def's tuple has no brackets, with a type or without, and a cell's neither`` () =
    "def point = (3, 4)\n\ndef p: (int, int) = (3, 4)\n\ndef main = {\n  def q = (1, \"a\")\n  memory {\n    mut m = (1, 2)\n    m\n  }\n}"
    |> formatsTo "def point = 3, 4\n\ndef p: int, int = 3, 4\n\ndef main = {\n  def q = 1, \"a\"\n\n  memory {\n    mut m = 1, 2\n    m\n  }\n}"

[<Fact>]
let ``A tuple keeps its brackets where the parser needs them`` () =
    unchanged "def main = {\n  memory {\n    mut m = 1, 2\n    m := (3, 4)\n    m\n  }\n}\n"
    unchanged "def f = { x -> (x, 1) }\n"
    unchanged "def g = { x ->\n  match x\n    | 0 -> (1, 2)\n    | _ -> (3, 4)\n}\n"
    unchanged "def h = { x ->\n  def y = x\n  (y, 2)\n}\n"
    unchanged "def pairs = [(1, 2), (3, 4)]\n"

[<Fact>]
let ``A match on a tuple, and its arms' tuple patterns, have no brackets`` () =
    "def f = { a, b ->\n  match (a, b)\n    | (0, (x, _)) -> x\n    | (1, _) | (_, (1, _)) -> 1\n    | _ -> 2\n}"
    |> formatsTo "def f = { a, b ->\n  match a, b\n    | 0, (x, _) -> x\n    | 1, _ | _, (1, _) -> 1\n    | _ -> 2\n}"
    "def g = { pair ->\n  match pair\n    | (x, y) -> x + y\n}" |> formatsTo "def g = { pair ->\n  match pair\n    | x, y -> x + y\n}"
    "def h = pair \\match\n  | (x, y) -> x + y" |> formatsTo "def h = pair \\match\n  | x, y -> x + y"
    "def main = {\n  for pairs | (x, y) -> println(x + y)\n}" |> formatsTo "def main = {\n  for pairs | x, y -> println(x + y)\n}"

[<Fact>]
let ``A match on several values too long for its line is broken in brackets`` () =
    let formatted = formatWith 30 "def f = match someLongName, anotherLongName\n  | a, b -> a\n"
    Assert.Equal("def f = match (\n  someLongName\n  anotherLongName\n)\n  | a, b -> a\n", formatted)
    Assert.Equal(formatted, formatWith 30 formatted)

[<Fact>]
let ``A tuple pattern keeps its brackets where they say something`` () =
    // A lambda takes as many arguments as its arms have patterns, a `...` leaves fields out, and an `is` and an
    // `except` take one pattern.
    unchanged "def f = {\n  | (0, y) -> y\n  | (x, _) -> x\n}\n"
    unchanged "def g = { pair ->\n  match pair\n    | (x, ...) -> x\n}\n"
    unchanged "def h = { pair -> if pair is (x, 0) then x else 0 }\n"
    unchanged "def i = { pair -> pair except (0, y) -> (1, y) }\n"

[<Fact>]
let ``An arm's if or match has no brackets before another arm`` () =
    "def f = { x, y ->\n  match x\n    | 0 -> (if y then 1 else 2)\n    | 1 -> (match y\n      | true -> 3\n      | _ -> 4)\n    | _ -> 5\n}"
    |> formatsTo "def f = { x, y ->\n  match x\n    | 0 -> if y then 1 else 2\n    | 1 -> match y\n      | true -> 3\n      | _ -> 4\n    | _ -> 5\n}"
    "def g = { x, y ->\n  if\n    | x -> (match y\n      | 1 -> 2)\n    | y -> (if x then 2)\n    | else -> 3\n}"
    |> formatsTo "def g = { x, y ->\n  if\n    | x -> match y\n      | 1 -> 2\n    | y -> if x then 2\n    | else -> 3\n}"

[<Fact>]
let ``A match directly in a list is bracketed when an arm before its last ends in arms`` () =
    // Lines in a list's brackets don't end an arm, so without brackets the inner match would take `| _ -> 3`.
    "def f = { x, y ->\n  [\n    match x\n      | 0 -> (match y\n        | 0 -> 1\n        | _ -> 2)\n      | _ -> 3\n  ]\n}"
    |> formatsTo "def f = { x, y ->\n  [\n    (match x\n      | 0 -> match y\n        | 0 -> 1\n        | _ -> 2\n      | _ -> 3)\n  ]\n}"
    unchanged "def g = { x, y ->\n  [\n    match x\n      | 0 -> if y then 1 else 2\n      | _ -> 3\n  ]\n}\n"
