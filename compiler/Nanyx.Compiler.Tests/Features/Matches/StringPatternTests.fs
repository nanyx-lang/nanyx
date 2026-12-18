/// A string pattern, `"{name}: {age:d}"` (#3494): each hole is a `string`, the type its spec gives, or the type written
/// for it, which a spec is checked against (NYX0307); a match that uses one needs a `_` arm (NYX0203); and two holes
/// with nothing between them need a width on the first (NYX0328).
module Nanyx.Compiler.Tests.Features.StringPatterns

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The code and the text of each diagnostic compiling `source` gives, in the order reported.
let private errorsIn (source: string) =
    let source = withFinalNewline source
    (Compiler.compile source).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, textAt source (spanOf diagnostic))

[<Fact>]
let ``A hole is a string, or the type its spec gives`` () =
    compileClean (
        withFinalNewline
            """
def f: string -> (string, int, float, string) = { s ->
  match s
    | "{name} {n:d} {x:.2f} {padded:>4}" -> (name, n, x, padded)
    | "{n:x}/{m:b}/{k:o}/{e:e}/{p:.0%}" -> ("", n + m + k, e + p, "")
    | _ -> ("", 0, 0.0, "")
}
"""
    )
    |> ignore

[<Fact>]
let ``A hole with a type written reads that type, through FromString without a spec`` () =
    compileClean (
        withFinalNewline
            """
type Id = (n: int)
def Id.fromString: string -> #some(Id) | #invalidId = { s ->
  match int.fromString(s)
    | #some(n) -> #some(Id(n = n))
    | _ -> #invalidId
}
def f: string -> #some((Id, Int8)) | #none = { s ->
  match s
    | "{(id: Id)}/{(small: Int8):d}" -> #some((id, small))
    | _ -> #none
}
"""
    )
    |> ignore

[<Fact>]
let ``A hole without a spec is a string, whatever its arm does with it`` () =
    let errors = errorsIn "def f: string -> int = { s ->\n  match s\n    | \"#{n}\" -> n\n    | _ -> 0\n}"
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, fst errors.Head)

[<Fact>]
let ``A spec the hole's type doesn't take is NYX0307 at the spec`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.BadFormatSpec.Code, "." ],
        errorsIn "def f: string -> int = { s ->\n  match s\n    | \"{a:.2d}\" -> a\n    | _ -> 0\n}")

[<Fact>]
let ``A spec is checked against the type written for its hole`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.BadFormatSpec.Code, "x" ],
        errorsIn "def f: string -> float = { s ->\n  match s\n    | \"{(a: float):x}\" -> a\n    | _ -> 0.0\n}")

[<Fact>]
let ``Two holes with nothing between them are NYX0328 at the first, unless it has a width`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.UnreadableStringPattern.Code, "a" ],
        errorsIn "def f: string -> string = { s ->\n  match s\n    | \"{a}{b}\" -> a ++ b\n    | _ -> \"\"\n}")
    Assert.Empty(errorsIn "def f: string -> int = { s ->\n  match s\n    | \"{y:04d}{m:02d}\" -> y + m\n    | _ -> 0\n}")

[<Fact>]
let ``A match that uses a string pattern needs a _ arm`` () =
    let code, message, _ = onlyDiagnostic (withFinalNewline "def f: string -> string = { s ->\n  match s\n    | \"{a}-{b}\" -> a\n}")
    Assert.Equal(DiagnosticCodes.NonExhaustiveMatch.Code, code)
    Assert.Contains("a `_` arm", message)

[<Fact>]
let ``A hole whose type has no Scan names the hole and the context`` () =
    let code, message, _ =
        onlyDiagnostic (withFinalNewline "type P = (x: int)\ndef f: string -> int = { s ->\n  match s\n    | \"{(p: P):d}\" -> 1\n    | _ -> 0\n}")
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Contains("A string pattern's hole that reads a value of type 'P' requires the context 'Scan(P)'", message)
