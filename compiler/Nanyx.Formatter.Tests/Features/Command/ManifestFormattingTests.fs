/// A `.nyxp` manifest is formatted as its record's fields, one to a line, without the record's brackets.
module Nanyx.Formatter.Tests.ManifestFormattingTests

open System.IO
open Xunit
open Nanyx.Formatter
open Nanyx.Formatter.FormatCommand
open Nanyx.Formatter.Tests.TestHelpers

/// The manifest `text`, formatted.
let private formatManifest (text: string) =
    match formatText Formatter.Options.defaults "demo.nyxp" (text.ReplaceLineEndings "\n") with
    | Formatted formatted -> formatted
    | other -> failwith $"Expected it to format, but got %A{other}"

[<Fact>]
let ``A manifest in brackets is written without them, its fields one to a line`` () =
    let text =
        """
(
  package = (name = "demo", version = "0.1.0")
  host = (package = "nanyx.cli.host")
)
"""
    let expected =
        """package = (name = "demo", version = "0.1.0")
host = (package = "nanyx.cli.host")
"""
    Assert.Equal(expected.ReplaceLineEndings "\n", formatManifest text)

[<Fact>]
let ``A formatted manifest keeps its comments and blank lines, and is not changed`` () =
    let text =
        """-- The demo package.
package = (name = "demo", version = "0.1.0", sources = ["src/**/*.nyx"])

-- What runs it.
host = (package = "nanyx.cli.host") -- the console
"""
    Assert.Equal(text.ReplaceLineEndings "\n", formatManifest text)

[<Fact>]
let ``Fields written on one line are laid out one to a line`` () =
    let expected =
        """package = (name = "demo", version = "0.1.0")
formatter = (lineWidth = 80)
"""
    Assert.Equal(expected.ReplaceLineEndings "\n", formatManifest """package = (name = "demo", version = "0.1.0"), formatter = (lineWidth = 80)""")

[<Fact>]
let ``A field that spans lines is set apart by blank lines, as a module's def is`` () =
    let text =
        """
(
  package = (name = "demo", version = "0.1.0")
  dependencies = [
    (package = "acme.web", from = #version("1.2.0"))
    (package = "acme.core", from = #version("2.0.0"))
  ]
  host = (package = "nanyx.cli.host")
)
"""
    let expected =
        """package = (name = "demo", version = "0.1.0")

dependencies = [
  (package = "acme.web", from = #version("1.2.0"))
  (package = "acme.core", from = #version("2.0.0"))
]

host = (package = "nanyx.cli.host")
"""
    Assert.Equal(expected.ReplaceLineEndings "\n", formatManifest text)

[<Fact>]
let ``A manifest with a syntax error is not formatted`` () =
    match formatText Formatter.Options.defaults "demo.nyxp" "package = (name = \"demo\"\n" with
    | NotParsed _ -> ()
    | other -> failwith $"Expected a parse error, but got %A{other}"

[<Fact>]
let ``Formatting part of a manifest formats its record`` () =
    let text = "package = (name = \"demo\",version = \"0.1.0\")\nhost = (package=\"nanyx.cli.host\")\n"
    match RangeFormatting.formatRange Formatter.Options.defaults "demo.nyxp" text 0 5 with
    | Result.Ok [ edit ] ->
        Assert.Equal("package = (name = \"demo\", version = \"0.1.0\")\nhost = (package = \"nanyx.cli.host\")", edit.Text)
    | other -> failwith $"Expected one edit, but got %A{other}"

[<Fact>]
let ``A directory's manifests are formatted with its .nyx files`` () =
    let directory =
        directoryWith [ "demo.nyxp", "(\n  package = (name = \"demo\", version = \"0.1.0\")\n)\n"; "src/main.nyx", "def a = 1\n" ]
    let files = match findFiles directory [] with Result.Ok files -> files | Result.Error message -> failwith message
    Assert.Equal<string list>([ "demo.nyxp"; "src/main.nyx" ], files |> List.map (fun file -> Path.GetRelativePath(directory, file).Replace('\\', '/')))
    let results = FormatCommand.run (Settings.cached ()) Write files
    Assert.Equal<FileResult list>([ Changed; Unchanged ], List.map snd results)
    Assert.Equal("package = (name = \"demo\", version = \"0.1.0\")\n", File.ReadAllText(Path.Combine(directory, "demo.nyxp")))
