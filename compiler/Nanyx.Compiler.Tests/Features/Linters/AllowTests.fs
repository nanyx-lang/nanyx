module Nanyx.Compiler.Tests.Features.Linters.Allow

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The codes of the diagnostics of `source`, compiled with every linter on, each with the text it is reported at.
let private reported (source: string) =
    let source = source.ReplaceLineEndings "\n"
    let result = Compiler.compileWith (everyLinter ()) source
    result.Diagnostics
    |> List.map (fun diagnostic ->
        diagnostic.Code, diagnostic.Span |> Option.map (textAt source) |> Option.defaultValue "")

[<Fact>]
let ``An allow before a def suppresses the rule inside it`` () =
    let source =
        """@allow(default/unusedBindings)
export def total: () -> int = { ->
  def taxRate = 2
  100
}

export def other: () -> int = { ->
  def unused = 2
  100
}
"""
    Assert.Equal<(string * string) list>([ "default/unusedBindings", "unused" ], reported source)

[<Fact>]
let ``An allow before a local def suppresses the rule only inside that def`` () =
    let source =
        """export def total: () -> int = { ->
  @allow(default/unusedBindings)
  def inner = { ->
    def taxRate = 2
    100
  }
  def unused = 3
  inner()
}
"""
    Assert.Equal<(string * string) list>([ "default/unusedBindings", "unused" ], reported source)

[<Fact>]
let ``An allow can name several rules`` () =
    let source =
        """@allow(default/unusedBindings, default/unusedResults)
export def total: [Console] () -> int = { ->
  def taxRate = 2
  readLine()
  100
}
"""
    Assert.Empty(reported source)

[<Fact>]
let ``An allow can stand before another attribute`` () =
    let source =
        """module main

@allow(default/unusedBindings)
@entry
def main = { ->
  def unused = 2
  ()
}
"""
    let result = compileWithConsoleCoreUsing (everyLinter ()) (source.ReplaceLineEndings "\n")
    Assert.Empty(result.Diagnostics)

[<Fact>]
let ``An allow that suppresses nothing is reported, and its fix removes it`` () =
    let source =
        """export def total: () -> int = { ->
  @allow(default/unusedBindings)
  def inner = 100
  inner
}
"""
    let source = source.ReplaceLineEndings "\n"
    let result = Compiler.compileWith (everyLinter ()) source
    match result.Diagnostics with
    | [ diagnostic ] ->
        Assert.Equal("lint/unusedAllows", diagnostic.Code)
        Assert.Equal(Severity.Warning, diagnostic.Severity)
        Assert.Equal("default/unusedBindings", textAt source diagnostic.Span.Value)
        Assert.Equal(
            "`default/unusedBindings` reports nothing in this definition, so `@allow(default/unusedBindings)` suppresses nothing: remove it",
            diagnostic.Message)
        let fixedSource = applyFix source diagnostic.Fixes.Head
        Assert.Equal("""export def total: () -> int = { ->
  def inner = 100
  inner
}
""".ReplaceLineEndings "\n", fixedSource)
    | other -> failwith $"Expected one diagnostic, got %A{other}"

[<Fact>]
let ``Only the rule that suppresses nothing is reported`` () =
    let source =
        """@allow(default/unusedBindings, default/unusedResults)
export def total: () -> int = { ->
  def taxRate = 2
  100
}
"""
    Assert.Equal<(string * string) list>([ "lint/unusedAllows", "default/unusedResults" ], reported source)

[<Fact>]
let ``An allow of a rule there is not says so`` () =
    let source =
        """@allow(default/noSuchRule, other/unusedBindings)
export def total: () -> int = { -> 100 }
"""
    let result = Compiler.compileWith (everyLinter ()) (source.ReplaceLineEndings "\n")
    Assert.Equal<string list>(
        [ "The linter 'default' has no rule 'noSuchRule', so `@allow(default/noSuchRule)` suppresses nothing: remove it"
          "No linter 'other' runs here, so `@allow(other/unusedBindings)` suppresses nothing: remove it" ],
        result.Diagnostics |> List.map _.Message)

/// An `@allow` that suppresses nothing, with a rule that reports nothing.
let private unusedAllow = "@allow(default/unusedBindings)\nexport def total: () -> int = { -> 100 }\n"

[<Fact>]
let ``An allow is not reported when no linter runs`` () =
    Assert.Empty((Compiler.compileWith Linters.none unusedAllow).Diagnostics)

[<Fact>]
let ``An allow that suppresses nothing is reported whichever linter runs, since the host reports it`` () =
    let acme = { Name = "acme"; Package = "acme.lint"; Rules = []; Lint = fun _ -> [] }
    let diagnostic = Assert.Single((Compiler.compileWith { Linters = [ acme ]; Severities = Map.empty } unusedAllow).Diagnostics)
    Assert.Equal("lint/unusedAllows", diagnostic.Code)
    Assert.Equal("No linter 'default' runs here, so `@allow(default/unusedBindings)` suppresses nothing: remove it", diagnostic.Message)

[<Theory>]
[<InlineData("(unusedAllows = #error)", "Error")>]
[<InlineData("(unusedAllows = #off)", "")>]
let ``A manifest's lint sets the severity of the host's unusedAllows, apart from the linters' rules`` (lint: string, severity: string) =
    let text = $"""(package = (name = "demo", version = "0.1.0"), linters = [(package = "nanyx.lint")], lint = {lint})"""
    match Manifest.check "demo.nyxp" text with
    | Result.Ok manifest ->
        let result = Compiler.compileWith { manifest.Linters with Linters = [ officialLinter.Value ] } unusedAllow
        Assert.Equal<string list>((if severity = "" then [] else [ severity ]), result.Diagnostics |> List.map (fun diagnostic -> string diagnostic.Severity))
    | Result.Error errors -> failwith (errors |> List.map Manifest.describe |> String.concat "\n")

[<Fact>]
let ``A manifest's lint names only the host's checks`` () =
    match Manifest.check "demo.nyxp" """(package = (name = "demo", version = "0.1.0"), lint = (unusedBindings = #off))""" with
    | Result.Error [ error ] ->
        // `lint` is a `LintChecks` of `nanyx/manifest`, whose fields are the host's checks.
        Assert.Equal(DiagnosticCodes.TypeMismatch.Code, error.Code)
        Assert.EndsWith("where only the first has 'unusedBindings'", error.Message)
    | other -> failwith $"Expected one error, got %A{other}"

[<Fact>]
let ``A script's ::lint lint/unusedAllows sets its severity, with no ::linter above it`` () =
    let directives = Script.readFrom (SeededPackages.user ()) "" "::lint lint/unusedAllows #off\n::linter nanyx.lint\n"
    Assert.Empty(directives.Diagnostics)
    Assert.Equal(Some None, directives.Linters.Value.Severities |> Map.tryFind "lint/unusedAllows")

[<Fact>]
let ``A script's ::lint names only the host's checks under lint/`` () =
    let directives = Script.readFrom (SeededPackages.user ()) "" "::lint lint/unusedBindings #off\n"
    let diagnostic = Assert.Single(directives.Diagnostics)
    Assert.Equal(DiagnosticCodes.UnknownManifestField.Code, diagnostic.Code)
    Assert.Equal("`lint/` has no field 'unusedBindings': its fields are 'unusedAllows'", diagnostic.Message)

[<Theory>]
[<InlineData("@allow\ndef total: () -> int = { -> 100 }\n")>]
[<InlineData("@allow(unusedBindings)\ndef total: () -> int = { -> 100 }\n")>]
[<InlineData("def total: () -> int = { ->\n  @allow(\"default/unusedBindings\")\n  def x = 1\n  x\n}\n")>]
let ``An allow must name the rules it allows`` (source: string) =
    let diagnostic = diagnosticOf source
    Assert.Equal(DiagnosticCodes.UnexpectedAttributeArgument.Code, diagnostic.Code)
    Assert.Equal(
        "It takes the linter rules it allows, separated by commas, as `@allow(default/unusedBindings)`",
        diagnostic.Message)

[<Fact>]
let ``An allow must be followed by a def`` () =
    let source =
        """def total: () -> int = { ->
  @allow(default/unusedBindings)
  100
}
"""
    let diagnostic = diagnosticOf (source.ReplaceLineEndings "\n")
    Assert.Equal(DiagnosticCodes.MisplacedAttribute.Code, diagnostic.Code)
    Assert.Equal("It must be followed by a definition", diagnostic.Message)

[<Fact>]
let ``Only allow can be written in a block`` () =
    let source =
        """def total: () -> int = { ->
  @entry
  def x = 1
  x
}
"""
    let diagnostic = diagnosticOf (source.ReplaceLineEndings "\n")
    Assert.Equal(DiagnosticCodes.UnknownAttribute.Code, diagnostic.Code)
    Assert.Equal("Unknown attribute '@entry'", Diagnostics.headline diagnostic)
    Assert.Equal("In a block, only '@allow' can come before a def", diagnostic.Message)

[<Fact>]
let ``A local def after an allow type-checks as it would without it`` () =
    let source =
        """export def total: () -> int = { ->
  @allow(default/unusedBindings)
  def inner = { ->
    def taxRate = 2
    100
  }
  inner() + 1
}

def main = { -> total() }
"""
    let result = Compiler.compile (source.ReplaceLineEndings "\n")
    Assert.Empty(result.Diagnostics)
