/// A context's member marked `@resumes(#many)` (see `Resumes`): the backend doesn't copy a continuation's frames yet
/// (#4130), so a program that calls one is not supported, and one that only loads a handler runs. Members that resume
/// at most once are compiled (see `RunResumingHandlers`).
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
