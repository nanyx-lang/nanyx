/// A `list(undefined)` has the `ToString` derived for a list, as any list does (#3948): printing one is no error, nor is
/// printing what a call that failed to check gives, past the call's own error.
module Nanyx.Compiler.Tests.Features.EmptyListPrints

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private codes (source: string) = (Compiler.compile (normalized source)).Diagnostics |> List.map _.Code

[<Fact>]
let ``A list of undefined is printed with no error`` () =
    Assert.Empty(codes "def e = []\nprintln(e)\nprintln(\"{e}\")\nprintln(([], 1))\n")

[<Fact>]
let ``A call that fails to check is its own error only, not one of printing what it gives`` () =
    Assert.Equal<string list>([ DiagnosticCodes.TypeMismatch.Code ], codes "def xs = Sequence.toList(1..5)\nprintln(xs)\n")
