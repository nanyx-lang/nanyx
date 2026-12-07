module Nanyx.Compiler.Tests.Features.Linters.UnmarkedDocExamples

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// What `default/unmarkedDocExamples` reports for `source`, compiled with every linter on: each diagnostic with the text
/// it is reported at. The module must type-check, or no linter would run. Its line endings are made `\n`, as for spans.
let private reported (source: string) =
    let source = source.ReplaceLineEndings "\n"
    let result = Compiler.compileWith (everyLinter ()) source
    Assert.True(result.TypeChecked && not (result.Diagnostics |> List.exists Diagnostics.isError), sprintf "%A" result.Diagnostics)
    result.Diagnostics
    |> List.filter (fun diagnostic -> diagnostic.Code = "default/unmarkedDocExamples")
    |> List.map (fun diagnostic ->
        Assert.Equal(Severity.Warning, diagnostic.Severity)
        let span = diagnostic.Span.Value
        diagnostic, source.Substring(span.Start, span.End - span.Start))

let private unmarked =
    "--| Doubles `n`.\n\n  ```nanyx\n  double(2)\n  ```\nexport def double: int -> int = { n -> n * 2 }\n"

[<Fact>]
let ``An example in a doc comment fenced nanyx alone is reported, with fixes that make it a test or a fragment`` () =
    match reported unmarked with
    | [ diagnostic, text ] ->
        Assert.Equal("--| Doubles `n`.\n\n  ```nanyx\n  double(2)\n  ```", text)
        Assert.Equal(
            "An example in this doc comment is fenced ```nanyx, which makes it neither a test nor a fragment: fence it ```nanyx test, which nanyx test runs, or ```nanyx fragment",
            diagnostic.Message)
        Assert.Equal<string list>([ "Make it a test"; "Make it a fragment" ], diagnostic.Fixes |> List.map _.Title)
        Assert.Equal(unmarked.Replace("```nanyx\n", "```nanyx test\n"), applyFix unmarked diagnostic.Fixes.[0])
        Assert.Equal(unmarked.Replace("```nanyx\n", "```nanyx fragment\n"), applyFix unmarked diagnostic.Fixes.[1])
    | other -> failwith $"Expected one report, got %A{other}"

[<Fact>]
let ``An example that is a test or a fragment, and a block of another language, are not reported`` () =
    let marked =
        "--| Doubles `n`.\n\n  ```nanyx test\n  assert(double(2) == 4)\n  ```\n\n  ```nanyx fragment\n  double(x)\n  ```\n\n  ```text\n  4\n  ```\nexport def double: int -> int = { n -> n * 2 }\n"
    Assert.Empty(reported marked)

[<Fact>]
let ``DocTests finds the opening fence of each example that is neither a test nor a fragment`` () =
    let fences = DocTests.unmarkedFences "geometry.nyx" unmarked
    Assert.Equal<(int * int) list>([ (2, 2) ], fences |> List.map (fun span -> span.StartLine, span.StartColumn))
    Assert.Equal("```nanyx", unmarked.Substring(fences.Head.Start, fences.Head.End - fences.Head.Start))
