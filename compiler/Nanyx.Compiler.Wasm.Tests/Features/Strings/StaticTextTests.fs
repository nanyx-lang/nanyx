/// The text of a `bool` or of a tag without a payload, picked from its string literal rather than built (#3653). The
/// values are known only as the program runs: they come from functions that call themselves, which are not inlined.
module TranspilerWasmTests.Features.Strings.StaticText

open Xunit
open TranspilerWasmTestHelpers

let private definitions =
    normalized """def flag: int -> bool = { n -> if n == 0 then true else flag(n - 1) }

def off: int -> bool = { n -> if n == 0 then false else off(n - 1) }

def color: int -> #red | #green | #blue = { n -> if n == 0 then #green else color(n - 1) }

def describe: int -> string = { n -> "is {flag(n)} and {color(n)}" }
"""

/// What `nanyx run --memory` gives for a program that runs `body`.
let private running (body: string) =
    runWithMemoryReport (definitions + normalized $"\n@entry\ndef main = {{\n  {body}\n}}\n")

[<Theory>]
[<InlineData("write(bool.toString(flag(1)))", "true")>]
[<InlineData("write(bool.toString(off(1)))", "false")>]
[<InlineData("write(\"{flag(1)}\")", "true")>]
[<InlineData("write(\"{off(1)}\")", "false")>]
[<InlineData("write(\"{color(1)}\")", "#green")>]
let ``The text of a bool or of a tag without a payload allocates nothing`` (body: string, printed: string) =
    let outcome = running body
    Assert.Equal(0, outcome.ExitCode)
    Assert.Equal(printed, outcome.StandardOutput)
    Assert.Equal(0L, reportedMemory "allocations" outcome)

[<Theory>]
[<InlineData("println(flag(1))", "true\n")>]
[<InlineData("println(color(1))", "#green\n")>]
let ``A line of a bool or a tag allocates only the line`` (body: string, printed: string) =
    let outcome = running body
    Assert.Equal(printed, outcome.StandardOutput)
    Assert.Equal(1L, reportedMemory "allocations" outcome)

[<Fact>]
let ``A bool or a tag's name in a longer text is copied from its literal, not written a byte at a time`` () =
    let body = functionText "describe" (transpileWat definitions)
    // `is `, `true`, `false`, ` and `, `#red`, `#green` and `#blue`, each copied from its literal.
    Assert.Equal(0, countOccurrences "i32.store8" body)
    Assert.Equal(7, countOccurrences "memory.copy" body)
    let outcome = running "write(describe(1))"
    Assert.Equal("is true and #green", outcome.StandardOutput)
    Assert.Equal(1L, reportedMemory "allocations" outcome)
