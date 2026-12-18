/// A package's `description` and `license` in its manifest, and its readme and licence packed with it (#2264).
module Nanyx.Compiler.Tests.Features.Packages.PackageDescription

open System.IO
open System.IO.Compression
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private check (text: string) = Manifest.check "demo.nyxp" (text.ReplaceLineEndings "\n")

[<Fact>]
let ``A package's description and license are read, and are none when the manifest doesn't give them`` () =
    let manifest =
        okOf (check """(package = (name = "acme.demo", version = "0.1.0", license = "MIT OR Apache-2.0", description = "A demo"))""")
    Assert.Equal(Some "A demo", manifest.Description)
    Assert.Equal(Some "MIT OR Apache-2.0", manifest.License)
    let bare = okOf (check """(package = (name = "acme.demo", version = "0.1.0"))""")
    Assert.Equal(None, bare.Description)
    Assert.Equal(None, bare.License)

[<Fact>]
let ``A license that isn't an SPDX expression is an error at the field`` () =
    let text = """(package = (name = "acme.demo", version = "0.1.0", license = "MIT or whatever"))"""
    match check text with
    | Result.Error [ error ] ->
        Assert.Equal(DiagnosticCodes.InvalidManifestValue.Code, error.Code)
        Assert.Equal("""Package's license "MIT or whatever" must be an SPDX license expression, as `MIT` or `MIT OR Apache-2.0`""", error.Message)
        Assert.Equal("\"MIT or whatever\"", text.Substring(error.Span.Value.Start, error.Span.Value.End - error.Span.Value.Start))
    | other -> failwith $"%A{other}"

[<Fact>]
let ``A description that is blank, or not a string, is an error`` () =
    for description, code in [ "\"  \"", DiagnosticCodes.InvalidManifestValue.Code; "1", DiagnosticCodes.TypeMismatch.Code ] do
        match check $"""(package = (name = "acme.demo", version = "0.1.0", description = {description}))""" with
        | Result.Error [ error ] -> Assert.Equal(code, error.Code)
        | other -> failwith $"%A{other}"

[<Theory>]
[<InlineData("MIT", true)>]
[<InlineData("Apache-2.0", true)>]
[<InlineData("GPL-2.0+", true)>]
[<InlineData("MIT OR Apache-2.0", true)>]
[<InlineData("(MIT OR Apache-2.0) AND BSD-3-Clause", true)>]
[<InlineData("GPL-2.0-only WITH Classpath-exception-2.0", true)>]
[<InlineData("LicenseRef-acme", true)>]
[<InlineData("DocumentRef-spdx-tool-1.2:LicenseRef-MIT-Style-2", true)>]
[<InlineData("", false)>]
[<InlineData("MIT or Apache-2.0", false)>]
[<InlineData("MIT OR", false)>]
[<InlineData("AND", false)>]
[<InlineData("(MIT", false)>]
[<InlineData("MIT)", false)>]
[<InlineData("MIT WITH", false)>]
[<InlineData("The MIT License", false)>]
[<InlineData("MIT/Apache-2.0", false)>]
let ``An SPDX license expression is read by its grammar`` (text: string, valid: bool) =
    Assert.Equal(valid, SpdxExpression.isValid text)

/// A library, `acme.util`, with `documents` beside its manifest.
let private util (documents: (string * string) list) =
    [ "util/acme.util.nyxp", """(package = (name = "acme.util", version = "1.0.0", license = "MIT", description = "Strings"))"""
      "util/strings.nyx", "export module strings\n\nexport def shout = { s: string -> s ++ \"!\" }\n" ]
    @ (documents |> List.map (fun (name, text) -> $"util/{name}", text))

let private packed (files: (string * string) list) =
    use package = new TempPackage(files)
    let found = okOf (Package.ofManifestFrom (storeOf package) (package.Path "util/acme.util.nyxp"))
    okOf (PackageArchive.pack found), okOf (PackageArchive.pack found)

[<Fact>]
let ``nanyx pack puts a package's readme and licence in its archive, the same bytes each time`` () =
    let first, second = packed (util [ "README.md", "# acme.util\r\n"; "LICENSE", "MIT License\r\n"; "notes.md", "not packed" ])
    Assert.Equal<byte array>(first, second)
    use zip = new ZipArchive(new MemoryStream(first))
    Assert.Equal<string list>([ "LICENSE"; "README.md"; "acme.util.nyxp"; "strings.nyx" ], zip.Entries |> Seq.map _.FullName |> List.ofSeq)
    use reader = new StreamReader(zip.GetEntry("README.md").Open())
    Assert.Equal("# acme.util\n", reader.ReadToEnd())

[<Fact>]
let ``A licence may be LICENSE.md or LICENSE.txt, and a package with neither packs without one`` () =
    let entries (files: (string * string) list) =
        use zip = new ZipArchive(new MemoryStream(fst (packed files)))
        zip.Entries |> Seq.map _.FullName |> List.ofSeq
    Assert.Equal<string list>([ "LICENSE.md"; "acme.util.nyxp"; "strings.nyx" ], entries (util [ "LICENSE.md", "MIT" ]))
    Assert.Equal<string list>([ "LICENSE.txt"; "acme.util.nyxp"; "strings.nyx" ], entries (util [ "LICENSE.txt", "MIT" ]))
    Assert.Equal<string list>([ "acme.util.nyxp"; "strings.nyx" ], entries (util []))
