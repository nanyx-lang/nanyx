module Nanyx.Formatter.Tests.Features.Workflows.WorkflowKeywords

open Xunit
open Nanyx.Formatter
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A workflow keyword in an argument is written without brackets, as it ends at the argument's comma`` () =
    unchanged "def f = proc { return P(a = try num(x), b = try num(y)) }\n"
    unchanged "def f = proc { return g(try a + 1, try! b, return c, d) }\n"
    unchanged "def f = proc { return [try a, try b] }\n"
    unchanged "def f = proc { return [try a => 1, 2 => try b] }\n"
    unchanged "def f = proc { return r with (a = try a, b = try b) }\n"
    formatsTo "def f = proc { return P(a = try num(x), b = try num(y)) }" "def f = proc { return P(a = (try num(x)), b = (try num(y))) }"

[<Fact>]
let ``A workflow keyword in an argument on a line of its own is written without brackets`` () =
    let source (major: string) (minor: string) =
        lines [
            "def f = proc {"
            "  return SemanticVersion("
            $"    major = {major}"
            $"    minor = {minor}"
            "    patch = parseNumber(patch) \\orElse(0) \\withTheDefaultsOfTheLibrary(defaults)"
            "    tag = tag"
            "  )"
            "}"
        ]
        |> _.TrimEnd('\n')
    formatsTo (source "try parseNumber(major)" "try parseNumber(minor)") (source "(try parseNumber(major))" "(try parseNumber(minor))")

[<Fact>]
let ``A workflow keyword an operator follows keeps its brackets`` () =
    unchanged "def f = proc { return [(try a) + 1, b] }\n"
    unchanged "def f = proc { return g((try a) \\h, b) }\n"

[<Fact>]
let ``A workflow keyword that is an arm's body is written without brackets, as it ends at the arm's line break`` () =
    let source (fizz: string) (buzz: string) =
        lines [
            "def fizzbuzz = seq {"
            "  for 1..100"
            $"    | #DivisibleBy(3) & #DivisibleBy(5) -> {fizz}"
            $"    | #DivisibleBy(5) -> {buzz}"
            "    | i -> yield \"{i}\""
            "}"
        ]
        |> _.TrimEnd('\n')
    formatsTo (source "yield \"fizzbuzz\"" "return 5") (source "(yield \"fizzbuzz\")" "(return 5)")
    unchanged "def f = proc {\n  match x\n    | 1 -> try a\n    | _ -> try b\n}\n"

[<Fact>]
let ``A workflow keyword's value that ends in arms needs no brackets in an arm that is not the last`` () =
    let source (open': string) (close: string) =
        lines [
            "def f = seq {"
            "  for xs"
            $"    | 1 -> {open'}match b"
            "      | true -> 1"
            $"      | false -> 2{close}"
            "    | i -> yield i"
            "}"
        ]
        |> _.TrimEnd('\n')
    formatsTo (source "yield " "") (source "(yield " ")")
    formatsTo (source "yield " "") (source "yield (" ")")
