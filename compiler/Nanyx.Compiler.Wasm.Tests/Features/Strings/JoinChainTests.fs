/// A chain of `++` on strings, and `println`'s line, built with one allocation (#3654): the chain is the interpolated
/// string of its operands, and a string built from parts and read only in a hole of another is built as part of it.
/// The strings and numbers are known only as the program runs: they come from functions that call themselves, which
/// are not inlined.
module TranspilerWasmTests.Features.Strings.JoinChains

open Xunit
open TranspilerWasmTestHelpers

let private definitions =
    normalized """def word: int -> string = { n -> if n == 0 then "x" else word(n - 1) }

def num: int -> int = { n -> if n == 0 then 42 else num(n - 1) }

def flag: int -> bool = { n -> if n == 0 then true else flag(n - 1) }

def noisy: [Console] string -> string = { text ->
  println("evaluating {text}")
  text
}
"""

/// What `nanyx run --memory` gives for a program that runs `body`.
let private running (body: string) =
    runWithMemoryReport (definitions + normalized $"\n@entry\ndef main = {{\n  def s = word(1)\n  {body}\n}}\n")

[<Theory>]
[<InlineData("write(\"a\" ++ s ++ \"b\" ++ s ++ \"c\")", "axbxc", 1)>]
[<InlineData("println(\"a\" ++ s ++ \"b\")", "axb\n", 1)>]
[<InlineData("println(s)", "x\n", 1)>]
[<InlineData("println(num(1))", "42\n", 1)>]
[<InlineData("println(flag(1))", "true\n", 1)>]
[<InlineData("println(\"a{s}b{num(1)}\")", "axb42\n", 1)>]
[<InlineData("println(\"hi\")", "hi\n", 0)>]
[<InlineData("write(\"a\" ++ \"b\" ++ \"c\")", "abc", 0)>]
let ``A chain of joins, and a line, allocate once`` (body: string, printed: string, allocations: int) =
    let outcome = running body
    Assert.Equal(0, outcome.ExitCode)
    Assert.Equal(printed, outcome.StandardOutput)
    Assert.Equal(int64 allocations, reportedMemory "allocations" outcome)

[<Fact>]
let ``The operands of a chain are evaluated once each, left to right`` () =
    let outcome = running "println(noisy(\"one\") ++ \"-\" ++ noisy(\"two\") ++ s ++ noisy(\"three\"))"
    Assert.Equal("evaluating one\nevaluating two\nevaluating three\none-twoxthree\n", outcome.StandardOutput)
    // Each `noisy`, inlined, writes a literal line of its own, so the chain's line is the one allocation.
    Assert.Equal(1L, reportedMemory "allocations" outcome)

[<Fact>]
let ``A chain with a dbg in it shows it once, before the join`` () =
    let outcome = running "println(\"a\" ++ dbg(s) ++ \"b\")"
    Assert.Equal("axb\n", outcome.StandardOutput)
    Assert.Equal(1, countOccurrences "\"x\"" outcome.StandardError)

[<Fact>]
let ``A chain of joins compiles to no call to join two strings`` () =
    let source = definitions + normalized "\ndef joined: int -> string = { n -> \"a\" ++ word(n) ++ \"b\" ++ word(n) ++ \"c\" }\n"
    let body = functionText "joined" (transpileWat source)
    Assert.Equal(0, countOccurrences "call $__nanyx_string_concat" body)
    Assert.Equal(1, countOccurrences "call $__nanyx_string_alloc" body)
