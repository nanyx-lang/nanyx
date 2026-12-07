/// An interval given where another type is expected is written as the `Interval` it is, not as the record it stands for,
/// and one given where a sequence is expected says how to make a sequence of its values (#3736).
module Nanyx.Compiler.Tests.Features.IntervalMismatches

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The type mismatch compiling `source` gives: its message and its help.
let private mismatchIn (source: string) =
    let diagnostic =
        (Compiler.compile (normalized source)).Diagnostics
        |> List.filter (fun diagnostic -> diagnostic.Code = DiagnosticCodes.TypeMismatch.Code)
        |> Assert.Single
    diagnostic.Message, diagnostic.Suggestions

[<Fact>]
let ``An interval given where a sequence is expected is written as an interval, with help to make a sequence of it`` () =
    let message, help = mismatchIn "def r = 1..5\ndef xs = Sequence.toList(r)\n"
    Assert.Equal("'Interval(int)' vs '[β] seq(α)'", message)
    Assert.Equal<string list>([ Seqs.intervalForSequence ], help)

[<Fact>]
let ``An interval given where an int is expected is written as an interval`` () =
    let message, _ = mismatchIn "def r = 1..5\ndef n: int = r\n"
    Assert.Equal("'Interval(int)' vs 'int'", message)
