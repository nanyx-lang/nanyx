/// A record literal checked against a named record type reports each field's fault at that field, with its own message,
/// however many of its fields have one (#3545).
module Nanyx.Compiler.Tests.Features.RecordFieldFaults

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The code, message and text of each diagnostic compiling `source` gives.
let private errorsIn (source: string) =
    let source = normalized source
    (Compiler.compile source).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, diagnostic.Message, textAt source (spanOf diagnostic))

let private types =
    """type P = (name: string, sources?: list(string), tests: list(string) = [])
type F = (lineWidth?: int)
type M = (package: P, formatter?: F)
"""

[<Fact>]
let ``Two faults in one record literal are each reported at their own field`` () =
    let source =
        types
        + """def m: M = (
  package = (name = "bad", sorces = ["x"])
  formatter = (lineWidth = "wide")
)
"""
    Assert.Equal<(string * string * string) list>(
        [ DiagnosticCodes.TypeMismatch.Code, "'sorces' is not a field of P: did you mean 'sources'?", "sorces"
          DiagnosticCodes.TypeMismatch.Code, "'string' vs 'int'", "\"wide\"" ],
        errorsIn source)

[<Fact>]
let ``A field of the wrong type is reported at its value`` () =
    let source = types + "def m: M = (package = (name = 1))\n"
    Assert.Equal<(string * string * string) list>([ DiagnosticCodes.TypeMismatch.Code, "'int' vs 'string'", "1" ], errorsIn source)
