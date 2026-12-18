/// A name bound twice in one pattern is NYX0215 at the second binding, with the first as a related location: each would
/// match anything and the second hide the first, so `(a, a)` doesn't match a pair of equal values (#3509).
module Nanyx.Compiler.Tests.Features.RepeatedBinders

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The one diagnostic `source` gives: its code, the line and column it is at, and the line and column of its first
/// related location.
let private reported (source: string) =
    let source = source.ReplaceLineEndings "\n"
    let diagnostic = Assert.Single (Compiler.compile source).Diagnostics
    let span = spanOf diagnostic
    let first, _ = Assert.Single diagnostic.Related
    diagnostic.Code, (span.StartLine, span.StartColumn), (first.StartLine, first.StartColumn), diagnostic.Subject

[<Fact>]
let ``A tuple pattern that binds a name twice is NYX0215 at the second`` () =
    let source = "match (\"x\", \"y\")\n  | (a, a) -> println(a)\n"
    Assert.Equal((DiagnosticCodes.NameBoundTwiceInPattern.Code, (1, 8), (1, 5), Some "a"), reported source)

[<Fact>]
let ``A tag's payload and a list that bind a name twice are NYX0215`` () =
    let tag = "def f: #pair(int, int) -> int = { p ->\n  match p\n    | #pair(n, n) -> n\n}\n"
    Assert.Equal((DiagnosticCodes.NameBoundTwiceInPattern.Code, (2, 15), (2, 12), Some "n"), reported tag)
    let list = "def f: list(int) -> int = { xs ->\n  match xs\n    | [x, x] -> x\n    | _ -> 0\n}\n"
    Assert.Equal((DiagnosticCodes.NameBoundTwiceInPattern.Code, (2, 10), (2, 7), Some "x"), reported list)

[<Fact>]
let ``A string pattern that names a hole twice is NYX0215 at the second hole`` () =
    let source = "match \"x-y\"\n  | \"{a}-{a}\" -> println(a)\n  | _ -> println(\"no match\")\n"
    Assert.Equal((DiagnosticCodes.NameBoundTwiceInPattern.Code, (1, 10), (1, 6), Some "a"), reported source)

[<Fact>]
let ``A scan whose template names a hole twice is NYX0215 at the second hole, and nothing else`` () =
    let source = "match \"1-2\" \\scan(\"{a:d}-{a:d}\")\n  | #some(r) -> println(r.a)\n  | #badScan(bad) -> println(bad.at)\n"
    let code, at, first, subject = reported source
    Assert.Equal((DiagnosticCodes.NameBoundTwiceInPattern.Code, (0, 26), (0, 20), Some "a"), (code, at, first, subject))

[<Fact>]
let ``Each name bound once in each of an arm's patterns, and in arms of their own, is no error`` () =
    compileClean "def f: (int, int) -> int = { p ->\n  match p\n    | (a, 0) -> a\n    | (0, a) -> a\n    | (a, b) -> a + b\n}\n"
    |> ignore
