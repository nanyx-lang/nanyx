/// A generic def with a type error in its body is lowered once for each type it is used at, and each of those reports
/// the error where a use reaches it. A use that doesn't reach it runs. A branch that failed to check leaves the def's
/// type to its other branches, so the def stays generic (#2771).
module TranspilerWasmTests.Features.Errors.GenericDeferredErrors

open Xunit
open TranspilerWasmTestHelpers

/// A generic def whose `else` has an unknown function in it, so that its type comes from its `then` alone.
let private pick = "def pick = { x, flag -> if flag then x else missing(x) }\n\n"

/// A def whose type is the error type's, used by a generic def that reaches it in one branch.
let private guarded =
    "def broken = { x -> missing(x) }\ndef guarded = { x, flag -> if flag then 0 else broken(x) }\n\n"

let private deferredAt (place: string) =
    $"{place}: error NYX0102: Unknown function 'missing': 'missing' is not in scope (deferred from compile time)"

let private assertStopsAt (place: string) (output: string) (outcome: RunOutcome) =
    Assert.Equal(1, outcome.ExitCode)
    Assert.Equal(output, outcome.StandardOutput)
    Assert.Contains(deferredAt place, outcome.StandardError)
    Assert.DoesNotContain("Runtime error", outcome.StandardError)

[<Fact>]
let ``Run - a generic def with a deferred error runs at an int, a string and a record where it isn't reached`` () =
    let source =
        pick
        + """println("{pick(1, true)}")
println(pick("s", true))
println("{pick((a = 1), true).a}")
println("{pick(2, false)}")
println("after")
"""
    runSource (source.ReplaceLineEndings "\n") |> assertStopsAt ":1:45" "1\ns\n1\n"

[<Fact>]
let ``Run - a generic def with a deferred error reports it where a use at a string reaches it`` () =
    runSource (pick + "println(\"{pick(1, true)}\")\nprintln(pick(\"s\", false))\n") |> assertStopsAt ":1:45" "1\n"

[<Fact>]
let ``Run - a generic def with a deferred error reports it where a use at a record reaches it`` () =
    runSource (pick + "println(\"{pick(1, true)}\")\nprintln(\"{pick((a = 1), false).a}\")\n") |> assertStopsAt ":1:45" "1\n"

[<Fact>]
let ``Run - a generic def that calls a def of the error type runs where it doesn't and reports it where it does`` () =
    let source =
        guarded
        + """println("{guarded(1, true)}")
println("{guarded("s", true)}")
println("{guarded((a = 1), true)}")
println("{guarded("s", false)}")
println("after")
"""
    let outcome = runSource (source.ReplaceLineEndings "\n")
    assertStopsAt ":1:21" "0\n0\n0\n" outcome
    Assert.Contains("  broken (", outcome.StandardError)
    Assert.Contains("  guarded (", outcome.StandardError)
