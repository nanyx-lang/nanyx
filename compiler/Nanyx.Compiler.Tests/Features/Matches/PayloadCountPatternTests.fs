module Nanyx.Compiler.Tests.Features.PayloadCountPatterns

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A tag pattern that binds another number of payload values than the tag carries is reported at the pattern, saying how
// many each has, whatever the match's other arms are (#3562).

/// The code, message and text of each diagnostic compiling `source` gives.
let private errorsIn (source: string) =
    let source = normalized source
    (Compiler.compile source).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, diagnostic.Message, textAt source (spanOf diagnostic))

/// A def that matches a `#pt` of `carried`, with `pattern` for it, and `#none` too if `withNone`.
let private matching (carried: string) (pattern: string) (withNone: bool) =
    let noneArm = if withNone then "\n    | #none -> 0" else ""
    let noneTag = if withNone then " | #none" else ""
    $"def f: (#pt({carried}){noneTag}) -> int = {{ v ->\n  match v\n    | {pattern} -> x{noneArm}\n}}\n"

[<Fact>]
let ``A tag pattern that binds more values than the tag carries is reported at it`` () =
    let expected = [ DiagnosticCodes.TypeMismatch.Code, "#pt carries 2 values, but this pattern binds 3: give it a pattern for each value", "#pt(x, y, z)" ]
    Assert.Equal<(string * string * string) list>(expected, errorsIn (matching "int, int" "#pt(x, y, z)" true))
    Assert.Equal<(string * string * string) list>(expected, errorsIn (matching "int, int" "#pt(x, y, z)" false))

[<Fact>]
let ``A tag pattern that binds fewer values than the tag carries is reported at it`` () =
    let expected = [ DiagnosticCodes.TypeMismatch.Code, "#pt carries 3 values, but this pattern binds 2: give it a pattern for each value", "#pt(x, y)" ]
    Assert.Equal<(string * string * string) list>(expected, errorsIn (matching "int, int, int" "#pt(x, y)" true))
    Assert.Equal<(string * string * string) list>(expected, errorsIn (matching "int, int, int" "#pt(x, y)" false))

[<Fact>]
let ``A tag pattern of two values for a payload of one value is reported at it`` () =
    let expected = [ DiagnosticCodes.TypeMismatch.Code, "#pt carries 1 value, but this pattern binds 2: give it a pattern for each value", "#pt(x, y)" ]
    Assert.Equal<(string * string * string) list>(expected, errorsIn (matching "int" "#pt(x, y)" true))

[<Fact>]
let ``One binder takes the whole payload, and a pattern of each value or with a rest is no error`` () =
    compileClean (matching "int, int" "#pt(x)" true |> fun source -> source.Replace("-> x", "-> x.0")) |> ignore
    compileClean (matching "int, int" "#pt(x, _)" true) |> ignore
    compileClean (matching "int, int, int" "#pt(x, ...)" true) |> ignore
