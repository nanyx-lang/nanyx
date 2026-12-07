/// A deferred error leaves the code around it a type the backend can compile, so a program runs up to it: a cell made
/// outside a `memory` block that a lambda captures, a cell given a value of another type, a named parameter passed by
/// position through a pipe, and `if` branches of different types (#3915, #3471).
module TranspilerWasmTests.Features.Errors.DeferredErrorTypes

open Xunit
open TranspilerWasmTestHelpers

/// `outcome` printed `output`, then stopped with the deferred error `code` at `place`, and no other.
let private assertStopsAt (place: string) (code: string) (output: string) (outcome: RunOutcome) =
    Assert.Equal(1, outcome.ExitCode)
    Assert.Equal(output, outcome.StandardOutput)
    Assert.Contains($"{place}: error {code}: ", outcome.StandardError)
    Assert.Contains("(deferred from compile time)", outcome.StandardError)
    Assert.DoesNotContain("NYX0301", outcome.StandardError)
    Assert.DoesNotContain("NYX0302", outcome.StandardError)

[<Fact>]
let ``Run - a cell made outside a memory block that a lambda captures stops where it is made`` () =
    let source =
        normalized """def counter = { () ->
  mut n = 0
  def bump = { () -> n := n + 1 }
  bump()
  n
}

println("start")
println(counter())
"""
    runSource source |> assertStopsAt ":2:3" "NYX0221" "start\n"

[<Fact>]
let ``Run - a cell given a value of another type stops at the assignment`` () =
    let source =
        normalized """def f = { () ->
  memory {
    mut n = 0
    n := "x"
    n
  }
}

println("start")
println(f())
"""
    runSource source |> assertStopsAt ":4:5" "NYX0223" "start\n"

[<Fact>]
let ``Run - a pipe that passes a named parameter by position stops at the pipe`` () =
    let source =
        normalized """println("start")
println("abc" \replace("b", "XX"))
"""
    runSource source |> assertStopsAt ":2:9" "NYX0218" "start\n"

/// A def whose `else` gives a string where its `then` gives a number.
let private branches = "def g = { x -> if x == 0 then 1 else \"s\" }\n\nprintln(\"start\")\n"

[<Fact>]
let ``Run - a def whose if branches give different types runs where the branch that differs isn't taken`` () =
    let outcome = runSource (branches + "println(\"g = {g(0)}\")\n")
    Assert.Equal(0, outcome.ExitCode)
    Assert.Equal("start\ng = 1\n", outcome.StandardOutput)
    Assert.Contains("Running with 1 deferred error", outcome.StandardError)

[<Fact>]
let ``Run - a def whose if branches give different types stops at the branch that differs`` () =
    runSource (branches + "println(\"g = {g(0)}\")\nprintln(\"g = {g(5)}\")\n") |> assertStopsAt ":1:38" "NYX0201" "start\ng = 1\n"
