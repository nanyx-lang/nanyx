module Nanyx.Compiler.Tests.Features.ImportFixes

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// `source` with the edits of `fix` applied.
let private applied (source: string) (fix: Fix) =
    fix.Edits
    |> List.sortByDescending (fun edit -> edit.Span.Start)
    |> List.fold (fun (text: string) edit -> text.Substring(0, edit.Span.Start) + edit.NewText + text.Substring edit.Span.End) source

/// The title of each fix offered for the one diagnostic `source` compiles to, with the source that fix gives.
let private fixesFor (source: string) =
    (single (Compiler.compile source)).Fixes |> List.map (fun fix -> fix.Title, applied source fix)

[<Fact>]
let ``A function a standard-library module exports offers its import at the top`` () =
    let source = withFinalNewline """def s = max(1, 2)"""
    Assert.Equal<(string * string) list>(
        [ "Add `import nanyx/math`", "import nanyx/math\n\ndef s = max(1, 2)\n" ],
        fixesFor source)

[<Fact>]
let ``The fix is for the unknown function's diagnostic`` () =
    let diagnostic = single (Compiler.compile "def n = abs(1)\n")
    Assert.Equal(DiagnosticCodes.UnknownFunction.Code, diagnostic.Code)
    Assert.Equal<string list>([ "Add `import nanyx/math`" ], diagnostic.Fixes |> List.map _.Title)

[<Fact>]
let ``The import goes after the last import`` () =
    let source = "import nanyx/string\n\ndef n = abs(1)\n"
    Assert.Equal<(string * string) list>(
        [ "Add `import nanyx/math`", "import nanyx/string\nimport nanyx/math\n\ndef n = abs(1)\n" ],
        fixesFor source)

[<Fact>]
let ``The import goes after the module line when there are no imports`` () =
    let source = "module main\n\ndef n = abs(1)\n"
    Assert.Equal<(string * string) list>(
        [ "Add `import nanyx/math`", "module main\n\nimport nanyx/math\n\ndef n = abs(1)\n" ],
        fixesFor source)

[<Fact>]
let ``The import goes after the directives when there are no imports, since directives come before any code`` () =
    let source = "#!/usr/bin/env nanyx\n::linter nanyx.lint\n\ndef a = sqrt(4.0)\n"
    Assert.Equal<(string * string) list>(
        [ "Add `import nanyx/math`", "#!/usr/bin/env nanyx\n::linter nanyx.lint\n\nimport nanyx/math\n\ndef a = sqrt(4.0)\n" ],
        fixesFor source)

[<Fact>]
let ``The edit is an insertion where the import goes`` () =
    let source = "import nanyx/host\n\ndef n = abs(1)\n"
    let edit = (single (Compiler.compile source)).Fixes |> List.exactlyOne |> _.Edits |> List.exactlyOne
    Assert.Equal((18, 18, 1, 0, "import nanyx/math\n"), (edit.Span.Start, edit.Span.End, edit.Span.StartLine, edit.Span.StartColumn, edit.NewText))

[<Fact>]
let ``A type named before a square-bracket literal offers its import`` () =
    let diagnostic = single (Compiler.compile "def items = MArray[0]\n")
    Assert.Equal(DiagnosticCodes.UnknownType.Code, diagnostic.Code)
    Assert.Equal<string list>([ "Add `import nanyx/collections.mutable`" ], diagnostic.Fixes |> List.map _.Title)

[<Fact>]
let ``A type written with arguments offers its import, and is reported at its name`` () =
    let source = "def b: MArray(int) = MArray.defaults(5)\n"
    let diagnostic = single (Compiler.compile source)
    Assert.Equal(DiagnosticCodes.UnknownType.Code, diagnostic.Code)
    Assert.Equal((source.IndexOf "MArray(", source.IndexOf "MArray(" + 6), (diagnostic.Span.Value.Start, diagnostic.Span.Value.End))
    Assert.Equal<string list>([ "Add `import nanyx/collections.mutable`" ], diagnostic.Fixes |> List.map _.Title)

[<Fact>]
let ``A name qualified by a module's name offers that module imported under its name`` () =
    let source = "def n = math.abs(1)\n"
    Assert.Equal<(string * string) list>(
        [ "Add `import nanyx/math as math`", "import nanyx/math as math\n\ndef n = math.abs(1)\n" ],
        fixesFor source)

[<Fact>]
let ``A name no standard-library module exports offers no fix`` () =
    let diagnostic = single (Compiler.compile "def n = frobnicate(1)\n")
    Assert.Equal(DiagnosticCodes.UnknownFunction.Code, diagnostic.Code)
    Assert.Empty diagnostic.Fixes

[<Fact>]
let ``An unknown identifier offers its import too`` () =
    let diagnostic = single (Compiler.compile "def f = abs\n")
    Assert.Equal(DiagnosticCodes.UnknownIdentifier.Code, diagnostic.Code)
    Assert.Equal<string list>([ "Add `import nanyx/math`" ], diagnostic.Fixes |> List.map _.Title)

[<Fact>]
let ``A name several modules export offers one fix for each`` () =
    let source = "import nanyx/host\n\ndef n = frobnicate(1)\n"
    let result = Compiler.compile source
    let exports = Map.ofList [ "frobnicate", [ "nanyx/alpha"; "nanyx/beta" ] ]
    let diagnostic = ImportFixes.addFrom (lazy []) exports source result.Syntax.Value result.Diagnostics |> List.exactlyOne
    Assert.Equal<(string * string) list>(
        [ "Add `import nanyx/alpha`", "import nanyx/host\nimport nanyx/alpha\n\ndef n = frobnicate(1)\n"
          "Add `import nanyx/beta`", "import nanyx/host\nimport nanyx/beta\n\ndef n = frobnicate(1)\n" ],
        diagnostic.Fixes |> List.map (fun fix -> fix.Title, applied source fix))

[<Fact>]
let ``The standard library's exports leave out the prelude's`` () =
    let exports = ImportFixes.standardLibraryExports.Value
    Assert.Equal<string list>([ "string" ], exports.["string.trim"])
    Assert.False(exports.ContainsKey "list.map")
