/// `scan(text, "{name}: {age:d}")` (#3495): `#some` of a record of the holes that name one, typed as a string pattern's
/// holes are, or `#badScan(BadScan)`; its template is checked as a string pattern's is.
module Nanyx.Compiler.Tests.Features.Scan

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The code and the text of each diagnostic compiling `source` gives, in the order reported.
let private errorsIn (source: string) =
    let source = withFinalNewline source
    (Compiler.compile source).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, textAt source (spanOf diagnostic))

[<Fact>]
let ``A scan gives a record of its named holes, each of its hole's type`` () =
    compileClean (
        withFinalNewline
            """
def read: string -> #some((name: string, age: int, height: float)) | #badScan(BadScan) = { line ->
  line \scan("{name}: {age:d}, {_} {height:.1f}")
}

def id: string -> #some((n: Int8)) | #badScan(BadScan) = { s -> scan(s, "#{(n: Int8)}") }

def none: string -> #some(()) | #badScan(BadScan) = { s -> scan(s, "# {_}") }
"""
    )
    |> ignore

[<Fact>]
let ``A scan's holes are checked as a string pattern's are`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.UnreadableStringPattern.Code, "a"; DiagnosticCodes.BadFormatSpec.Code, "." ],
        errorsIn "def a = scan(\"x\", \"{a}{b}\")\ndef b = scan(\"x\", \"{n:.2d}\")")

[<Fact>]
let ``A pipe to scan with something besides a template is the list's scan`` () =
    compileClean (withFinalNewline "def totals: list(int) = [1, 2, 3] \\scan(0) { + }") |> ignore
