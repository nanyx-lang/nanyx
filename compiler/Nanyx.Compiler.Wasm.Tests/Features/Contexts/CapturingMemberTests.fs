/// What the backend doesn't compile yet of a context's members marked `@resumes` (see `Resumes`): a call of one
/// marked `#many`, whose continuation's frames it doesn't copy (#4130), though a program that only loads its handler
/// runs; and a def that requires a context with a capturing member given by its name as a function value. Members
/// that resume at most once are compiled (see `RunResumingHandlers`).
module TranspilerWasmTests.Features.Contexts.CapturingMembers

open Xunit
open TranspilerWasmTestHelpers

let private dice =
    """context Dice = (
  answer: type
  @resumes(#many)
  roll: [c] (int, ([c] int -> answer)) -> answer
  sides: int
)
"""

[<Fact>]
let ``A call of a member that resumes more than once is not supported yet, at the call`` () =
    let source =
        dice
        + """
def attack: [Dice] () -> int = {
  roll(20) + roll(6)
}
"""
    let result = NyxCompiler.Compiler.compile (source.ReplaceLineEndings "\n")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    match Transpiler.Wasm.CodeGen.tryTranspileTypedModuleToWat result.Typed.Value with
    | Ok _ -> failwith "Expected the backend to fail"
    | Error diagnostic ->
        Assert.Equal(NyxCompiler.DiagnosticCodes.UnsupportedByBackend.Code, diagnostic.Code)
        Assert.Equal("It can't compile a call of 'roll', a member that resumes its continuation more than once, yet", diagnostic.Message)
        Assert.Equal(8, diagnostic.Span.Value.StartLine)

[<Fact>]
let ``A program that loads a capturing member's handler and doesn't call the member runs`` () =
    let source =
        dice
        + """
def count: [Dice] () -> int = {
  sides
}

def six: () -> int = {
  use Dice(roll = { n, k -> k(n) }, sides = 6) in count()
}

println(six())
"""
    let outcome = runSource source
    Assert.Equal("6\n", outcome.StandardOutput)
    Assert.Equal(0, outcome.ExitCode)

[<Fact>]
let ``A def that requires a context with a capturing member, given by its name, is not supported yet where it is named`` () =
    let source =
        """context Fail = (
  answer: type
  @resumes(#never)
  fail: [c] (string, ([c] () -> answer)) -> answer
)

def checked: [Fail] int -> int = { n ->
  if n < 0 then fail("{n} is negative")
  n
}

def total: list(int) -> string = { numbers ->
  use Fail(fail = { why, k -> "stopped: {why}" })
  def sum = numbers \list.map(checked) \list.fold(0, { sum, n -> sum + n })
  "total {sum}"
}
"""
    let result = NyxCompiler.Compiler.compile (source.ReplaceLineEndings "\n")
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")
    match Transpiler.Wasm.CodeGen.tryTranspileTypedModuleToWat result.Typed.Value with
    | Ok _ -> failwith "Expected the backend to fail"
    | Error diagnostic ->
        Assert.Equal(NyxCompiler.DiagnosticCodes.UnsupportedByBackend.Code, diagnostic.Code)
        Assert.Equal(
            "It can't compile 'checked' given as a function value, which requires a context with a member that captures its continuation: write a function that calls it, as in `{ x -> checked(x) }`, yet",
            diagnostic.Message)
        Assert.Equal(13, diagnostic.Span.Value.StartLine)
