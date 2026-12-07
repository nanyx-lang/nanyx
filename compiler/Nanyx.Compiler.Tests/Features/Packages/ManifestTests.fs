module Nanyx.Compiler.Tests.Features.Packages.Manifests

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The manifest `text`, read.
let private check (text: string) = Manifest.check "demo.nyxp" (text.ReplaceLineEndings "\n")

let private okOf (text: string) =
    match check text with
    | Result.Ok manifest -> manifest
    | Result.Error errors -> failwith (errors |> List.map Manifest.describe |> String.concat "\n")

/// Each problem with the manifest `text`, as its code and message.
let private errorsOf (text: string) =
    match check text with
    | Result.Error errors -> errors |> List.map (fun error -> error.Code, error.Message)
    | Result.Ok _ -> failwith "Expected errors"

/// The one problem with the manifest `text`.
let private errorOf (text: string) =
    match check text with
    | Result.Error [ error ] -> error
    | Result.Error errors -> failwith (errors |> List.map Manifest.describe |> String.concat "\n")
    | Result.Ok _ -> failwith "Expected an error"

[<Fact>]
let ``A manifest's package is read, with the default sources, no linters and no host: a library`` () =
    let manifest = okOf """(package = (name = "demo", version = "0.1.0"))"""
    Assert.Equal("demo", manifest.Name)
    Assert.Equal("0.1.0", manifest.Version)
    Assert.Equal<string list>([ "**/*.nyx" ], manifest.Sources)
    Assert.Empty(manifest.Linters.Linters)
    Assert.Equal(None, manifest.Host)

[<Fact>]
let ``A manifest is read with comments, its sources, public modules, formatter, empty dependencies and host`` () =
    let manifest =
        okOf
            $"""
-- The demo package.
(
  package = (
    name = "acme.demo"
    version = "1.2.0-beta.1"
    sources = ["src/**/*.nyx"]
  )
  dependencies = []
  formatter = (lineWidth = 100)
  host = (package = "nanyx.cli.host", from = #version("{Toolchain.version}"))
)
"""
    Assert.Equal("acme.demo", manifest.Name)
    Assert.Equal<string list>([ "src/**/*.nyx" ], manifest.Sources)
    Assert.Equal(Some Hosts.consolePackage, manifest.Host |> Option.map _.Package)

[<Fact>]
let ``Linters turn on the linters they name, with the severities their settings set`` () =
    use package =
        new TempPackage(
            [ "demo.nyxp",
              $"""(package = (name = "demo", version = "0.1.0"), linters = [(package = "nanyx.lint", from = #version("{Toolchain.version}"), settings = (rules = (unusedBindings = #error, linterFailed = #off)))])"""
              "main.nyx", "export module main\n\nexport def answer = 42\n" ]
        )
    match Package.findIn (SeededPackages.user ()) package.Root with
    | Result.Ok found ->
        let linter = Assert.Single(found.LinterPackages)
        Assert.Equal("default", linter.Declaration.Name)
        Assert.Equal(Some(Some Severity.Error), linter.Severities |> Map.tryFind "default/unusedBindings")
        Assert.Equal(Some None, linter.Severities |> Map.tryFind "default/linterFailed")
    | Result.Error errors -> failwith (String.concat "\n" errors)

[<Fact>]
let ``A package's repository is the GitHub repository its versions are released on`` () =
    let manifest = okOf """(package = (name = "acme.web", version = "1.0.0", repository = "acme/web"))"""
    Assert.Equal(Some { Owner = "acme"; Name = "web" }, manifest.Repository)
    Assert.Equal(None, (okOf """(package = (name = "demo", version = "0.1.0"))""").Repository)
    let error = errorOf """(package = (name = "acme.web", version = "1.0.0", repository = "https://github.com/acme/web"))"""
    Assert.Equal(DiagnosticCodes.InvalidManifestValue.Code, error.Code)
    Assert.Contains("must be a GitHub repository, `owner/name`, as `acme/web`", error.Message)

[<Fact>]
let ``A manifest that is not Nanyx is a syntax error`` () =
    let error = errorOf "package: demo"
    Assert.Equal(DiagnosticCodes.SyntaxError.Code, error.Code)

[<Theory>]
[<InlineData("[package]\nname = \"demo\"\nversion = \"0.1.0\"\n", "[package]")>]
[<InlineData("# The demo package.\n\n[package]\nname = \"demo\"\n", "[package]")>]
let ``A manifest in the old TOML form is reported as TOML at its first line`` (text: string, first: string) =
    let error = errorOf text
    Assert.Equal(DiagnosticCodes.TomlManifest.Code, error.Code)
    Assert.Equal("The manifest is a Nanyx record, its fields one to a line, `package = (...)`, not TOML", error.Message)
    Assert.Equal(first, text.Substring(error.Span.Value.Start, error.Span.Value.End - error.Span.Value.Start))

[<Fact>]
let ``A manifest's record is written without its brackets, its fields one to a line, and reads as it does in them`` () =
    let unbracketed =
        okOf
            $"""
-- The demo package.
package = (name = "acme.demo", version = "1.2.0", sources = ["src/**/*.nyx"])

-- Its linter.
linters = [
  (package = "nanyx.lint", from = #version("{Toolchain.version}"), settings = (rules = (unusedBindings = #error)))
]
host = (package = "nanyx.cli.host", from = #version("{Toolchain.version}"))
"""
    let bracketed =
        okOf
            $"""
(
  package = (name = "acme.demo", version = "1.2.0", sources = ["src/**/*.nyx"])
  linters = [(package = "nanyx.lint", from = #version("{Toolchain.version}"), settings = (rules = (unusedBindings = #error)))]
  host = (package = "nanyx.cli.host", from = #version("{Toolchain.version}"))
)
"""
    Assert.Equal("acme.demo", unbracketed.Name)
    Assert.Equal<string list>(bracketed.Sources, unbracketed.Sources)
    Assert.Equal(bracketed.Host |> Option.map _.Package, unbracketed.Host |> Option.map _.Package)
    Assert.Equal<Map<string, Severity option>>(bracketed.Linters.Severities, unbracketed.Linters.Severities)

[<Fact>]
let ``A manifest without its brackets may write its fields on one line, separated by commas`` () =
    let manifest = okOf """package = (name = "demo", version = "0.1.0"), formatter = (lineWidth = 80)"""
    Assert.Equal("demo", manifest.Name)

[<Fact>]
let ``A problem with a manifest without its brackets is reported at its field`` () =
    let error = errorOf "-- Demo.\npackage = (name = \"demo\")\n"
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, error.Code)
    Assert.Equal((1, 10), (error.Span.Value.StartLine, error.Span.Value.StartColumn))

[<Fact>]
let ``Code in a manifest without its brackets is an error where it is written`` () =
    let error = errorOf "package = (name = \"demo\", version = \"0.1.0\")\nlinters = [lint]\n"
    Assert.Equal(DiagnosticCodes.CodeInManifest.Code, error.Code)
    Assert.Equal("The name 'lint' is code, but this file holds only data", error.Message)
    Assert.Equal((1, 11), (error.Span.Value.StartLine, error.Span.Value.StartColumn))

[<Fact>]
let ``A syntax error in a manifest without its brackets is reported where it is`` () =
    let error = errorOf "package = (name = \"demo\", version = \"0.1.0\"\nhost = (package = \"nanyx.cli.host\")\n"
    Assert.Equal(DiagnosticCodes.SyntaxError.Code, error.Code)
    Assert.Equal(1, error.Span.Value.StartLine)

[<Fact>]
let ``A TOML manifest with Windows line endings is reported at its first line's own place`` () =
    match Manifest.check "demo.nyxp" "# demo\r\n[package]\r\nname = \"demo\"\r\n" with
    | Result.Error [ error ] ->
        Assert.Equal(DiagnosticCodes.TomlManifest.Code, error.Code)
        Assert.Equal((8, 17, 1), (error.Span.Value.Start, error.Span.Value.End, error.Span.Value.StartLine))
    | other -> failwith $"Expected one error, got {other}"

[<Fact>]
let ``Code in a manifest is an error at each place it is written`` () =
    let errors =
        errorsOf
            """
(
  package = (name = "demo", version = "0.1.0")
  linters = [lint]
  formatter = (lineWidth = 50 + 50, indentSize = width())
  host = { 1 }
)
"""
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.CodeInManifest.Code, "The name 'lint' is code, but this file holds only data"
          DiagnosticCodes.CodeInManifest.Code, "The operator `+` is code, but this file holds only data"
          DiagnosticCodes.CodeInManifest.Code, "A call of 'width' is code, but this file holds only data"
          DiagnosticCodes.CodeInManifest.Code, "A lambda is code, but this file holds only data" ],
        errors
    )

[<Fact>]
let ``An interpolated string in a manifest is code`` () =
    let error = errorOf "(package = (name = \"demo\", version = \"{major}.0.0\"))"
    Assert.Equal(DiagnosticCodes.CodeInManifest.Code, error.Code)
    Assert.Equal("An interpolated string is code, but this file holds only data", error.Message)

[<Fact>]
let ``A definition, an import or a directive in a manifest is an error`` () =
    let errors = errorsOf "::linter nanyx.lint\nimport util\n\ndef x = 1\n"
    Assert.Equal(3, errors.Length)
    Assert.All(errors, fun (code, _) -> Assert.Equal(DiagnosticCodes.CodeInManifest.Code, code))

[<Fact>]
let ``An empty manifest is an error`` () =
    let error = errorOf "-- nothing yet\n"
    Assert.Equal(DiagnosticCodes.CodeInManifest.Code, error.Code)
    Assert.Equal("this file is empty, but it should hold one value written as data", error.Message)

/// The one problem with the manifest `text`, as its code and the text its span covers.
let private placedErrorOf (text: string) =
    let error = errorOf text
    let span = error.Span.Value
    error.Code, text.Substring(span.Start, span.End - span.Start)

[<Fact>]
let ``The defaults of nanyx/manifest's types are data, so reading a manifest runs nothing`` () =
    let result = Compiler.compile "import nanyx/manifest as manifest\n"
    let defaults =
        result.Typed.Value.TypeDefs.Values
        |> Seq.collect (fun info -> info.DefaultTexts.Values)
        |> List.ofSeq
    Assert.NotEmpty(defaults)
    for text in defaults do
        Assert.True((Parser.Program.DataValues.DataValue.read "default.nyxp" text).IsOk, $"The default `{text}` is code, not data")
[<Theory>]
[<InlineData("", "Manifest")>]
[<InlineData("package", "Package")>]
[<InlineData("dependencies", "Dependency")>]
[<InlineData("modules", "GitHubModule")>]
[<InlineData("linters", "Linter")>]
[<InlineData("host", "HostEntry")>]
let ``The editor's manifest fields are those of nanyx/manifest's types, each with its doc comment, and settings`` (path: string, typeName: string) =
    let typeDefs = (Compiler.compile "import nanyx/manifest as manifest\n").Typed.Value.TypeDefs
    let info = typeDefs |> Map.toSeq |> Seq.find (fun (name, _) -> name = typeName || name.EndsWith $".{typeName}") |> snd
    let typed =
        match Unifier.unalias info.Underlying with
        | TyRecord(fields, _) -> fields.Keys |> Set.ofSeq
        | other -> failwith $"%A{other}"
    let rec recordsIn (shape: ManifestShape) =
        match shape with
        | FieldsOf fields -> fields
        | ListOf element -> recordsIn element
        | _ -> []
    let fields =
        if path = "" then ManifestFields.manifest.Value
        else ManifestFields.manifest.Value |> List.find (fun field -> field.Name = path) |> _.Shape |> recordsIn
    Assert.Equal<Set<string>>(typed, fields |> List.map _.Name |> Set.ofList |> Set.remove "settings")
    Assert.All(fields, fun field -> Assert.False(field.Description = "", $"{typeName}.{field.Name} has no doc comment"))
// A manifest is a literal of `nanyx/manifest`'s `Manifest`, so what is wrong with its shape is a type error.

[<Fact>]
let ``An unknown field is a type error at its name`` () =
    let text = "(\n  package = (name = \"demo\", version = \"0.1.0\")\n  extras = []\n)"
    let error = errorOf text
    let span = error.Span.Value
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, error.Code)
    Assert.Equal((2, 2), (span.StartLine, span.StartColumn))
    Assert.Equal("extras", text.Substring(span.Start, span.End - span.Start))
    Assert.Equal("'Manifest' has no 'extras: list(α)'", error.Message)
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "colour"), placedErrorOf """(package = (name = "demo", version = "0.1.0", colour = "red"))""")

[<Fact>]
let ``A field misspelt is a type error that names the field it is likely to be`` () =
    let error = errorOf """(package = (name = "demo", version = "0.1.0"), lint = (unusedAlows = #off))"""
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, error.Code)
    Assert.Equal("'unusedAlows' is not a field of LintChecks: did you mean 'unusedAllows'?", error.Message)

[<Fact>]
let ``A missing package, name or version is a type error`` () =
    let text = "(linters = [])"
    let code, written = placedErrorOf text
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, text), (code, written))
    Assert.EndsWith("has no 'package: Package'", (errorOf text).Message)
    Assert.Contains("has no 'name: string' and 'version: ", (errorOf "(package = (sources = []))").Message)

[<Fact>]
let ``A host without a package is a type error`` () =
    Assert.Equal(
        (DiagnosticCodes.TypeMismatch.Code, """(from = #version("1.0.0"))"""),
        placedErrorOf """(package = (name = "demo", version = "0.1.0"), host = (from = #version("1.0.0")))"""
    )

[<Fact>]
let ``A host or linter the compiler ships, without a from, is the compiler's own`` () =
    let manifest = okOf """(package = (name = "demo", version = "0.1.0"), linters = [(package = "nanyx.lint")], host = (package = "nanyx.cli.host"))"""
    let compilers = VersionRequirement.tryParse Toolchain.version
    Assert.Equal(Some compilers, manifest.Host |> Option.map _.Version)
    Assert.Equal<VersionRequirement option list>([ compilers ], manifest.LinterPackages |> List.map _.Version)

[<Fact>]
let ``A host the compiler doesn't ship needs a from`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.InvalidManifestValue.Code,
          "The compiler doesn't ship the host 'acme.host', so it needs a `from`: give the directory its package is in, `from = #path(\"../server\")`, or the version to download, `from = #version(\"1.0.0\")`" ],
        errorsOf """(package = (name = "demo", version = "0.1.0"), host = (package = "acme.host"))"""
    )

[<Fact>]
let ``A dependency on a package the compiler ships, without a from, is the compiler's own`` () =
    let manifest = okOf """(package = (name = "demo", version = "0.1.0"), dependencies = [(package = "nanyx.fs")])"""
    let dependency = Assert.Single manifest.Dependencies
    Assert.Equal(("nanyx.fs", FromIndex (VersionRequirement.tryParse Toolchain.version).Value), (dependency.Name, dependency.Source))
    // As `nanyx install` writes it back.
    Assert.Equal("""(package = "nanyx.fs")""", Manifest.entryText "" dependency.Name dependency.Source)

[<Fact>]
let ``A dependency the compiler doesn't ship needs a from`` () =
    let code, message = Assert.Single(errorsOf """(package = (name = "demo", version = "0.1.0"), dependencies = [(package = "acme.util")])""")
    Assert.Equal(DiagnosticCodes.InvalidManifestValue.Code, code)
    Assert.StartsWith("The compiler doesn't ship the dependency 'acme.util', so it needs a `from`", message)

[<Fact>]
let ``A table of dependencies leaves a shipped package's from blank`` () =
    let manifest =
        okOf
            """
package = (name = "demo", version = "0.1.0")
dependencies = [
  | package     | from            |
  | "acme.core" | #version("1.2") |
  | "nanyx.fs"  |                 |
]
"""
    Assert.Equal<(string * DependencySource) list>(
        [ "acme.core", FromIndex (VersionRequirement.tryParse "1.2").Value
          "nanyx.fs", FromIndex (VersionRequirement.tryParse Toolchain.version).Value ],
        manifest.Dependencies |> List.map (fun dependency -> dependency.Name, dependency.Source)
    )

// Where a package is found: one `from` tag per entry.

[<Fact>]
let ``A dependency's from says where it is found: a path, a version, or a commit on GitHub`` () =
    let commit = "1f8ae8b3c9d04e5f6a7b8c9d0e1f2a3b4c5d6e7f"
    let manifest =
        okOf
            $"""
package = (name = "demo", version = "0.1.0")
dependencies = [
  (package = "acme.core", from = #path("../core"))
  (package = "acme.web", from = #version("1.2"))
  (package = "acme.http", from = #github(repo = "acme/http", commit = "{commit}"))
]
"""
    let root = Path.GetDirectoryName(Path.GetFullPath "demo.nyxp")
    Assert.Equal<(string * DependencySource) list>(
        [ "acme.core", AtPath(Path.GetFullPath(Path.Combine(root, "../core")))
          "acme.web", FromIndex (VersionRequirement.tryParse "1.2").Value
          "acme.http", OnGitHub { Repository = { Owner = "acme"; Name = "http" }; File = None; Commit = commit } ],
        manifest.Dependencies |> List.map (fun dependency -> dependency.Name, dependency.Source)
    )

[<Fact>]
let ``A module from GitHub is listed in modules, by its name`` () =
    let commit = "1f8ae8b3c9d04e5f6a7b8c9d0e1f2a3b4c5d6e7f"
    let manifest =
        okOf $"""(package = (name = "demo", version = "0.1.0"), modules = [(name = "retry", from = #github(repo = "acme/snippets/retry.nyx", commit = "{commit}"))])"""
    let file = Assert.Single manifest.Files
    Assert.Equal(("retry", "acme/snippets/retry.nyx", commit), (file.Module, string file.Reference, file.Reference.Commit))
    // A module is a file on GitHub, which is the only place its type says it can be.
    Assert.Equal(
        (DiagnosticCodes.TypeMismatch.Code, "#path(\"../retry\")"),
        placedErrorOf """(package = (name = "demo", version = "0.1.0"), modules = [(name = "retry", from = #path("../retry"))])"""
    )

[<Fact>]
let ``A host and a linter are found by a path or a version, not on GitHub`` () =
    let manifest =
        okOf """(package = (name = "demo", version = "0.1.0"), linters = [(package = "acme.lint", from = #path("../lint"))], host = (package = "acme.server.host", from = #version("1.0.0")))"""
    Assert.Equal(Some(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath "demo.nyxp"), "../lint"))), (Assert.Single manifest.LinterPackages).Path)
    Assert.Equal(Some "1.0.0", manifest.Host |> Option.bind _.Version |> Option.map string)
    let error = errorOf """(package = (name = "demo", version = "0.1.0"), linters = [(package = "acme.lint", from = #github(repo = "acme/lint", commit = "1f8ae8b3c9d04e5f6a7b8c9d0e1f2a3b4c5d6e7f"))])"""
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "in the payload of '#some' of field 'from': '#github' is not one of the union's tags: '#path' or '#version'"), (error.Code, error.Message))

[<Fact>]
let ``A from that is not one of its tags is a type error`` () =
    let error = errorOf """(package = (name = "demo", version = "0.1.0"), dependencies = [(package = "acme.core", from = "../core")])"""
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "in the payload of '#some' of field 'from': 'string' vs 'Source'"), (error.Code, error.Message))

[<Fact>]
let ``A value of the wrong type is a type error`` () =
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "[]"), placedErrorOf "(package = [])")
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "[]"), placedErrorOf "[]")
    Assert.Equal("in field 'package.version': 'int' vs 'string'", (errorOf """(package = (name = "demo", version = 1))""").Message)

[<Fact>]
let ``A value of the right type that can't be used is an error saying what it must be`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.InvalidManifestValue.Code, """Package's name "Demo" must be lower case, with words separated by dots, as `acme.web`"""
          DiagnosticCodes.InvalidManifestValue.Code, """Package's version "1" must be a semantic version, `1.2.0`""" ],
        errorsOf """(package = (name = "Demo", version = "1"))"""
    )

[<Fact>]
let ``An unknown rule or severity of the official linter is an error`` () =
    // The linter's rules are those its package declares, so its settings are checked once the package is read.
    let text = """(package = (name = "demo", version = "0.1.0"), linters = [(package = "nanyx.lint", settings = (rules = (noSuchRule = #error, unusedBindings = "error")))])"""
    use package = new TempPackage([ "demo.nyxp", text ])
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.UnknownManifestField.Code,
          "The rules of 'nanyx.lint' has no field 'noSuchRule': its fields are 'unusedBindings', 'nonTailRecursion', 'unreachableArms', 'unusedImports', 'noTagInCommon', 'unusedPrivateDefinitions', 'unreachableCode', 'useInBraces', 'strayDocComments', 'unannotatedExports', 'resultOnlyTypeVariable', 'unusedResults', 'uselessExpressions', 'unawaitedTask', 'shadowedPreludeNames', 'semicolons', 'unconstructibleType', 'unusedContexts', 'repeatedPulls', 'redundantTypeName', 'undefinedPayloadArm', 'duplicateItems', 'unmarkedDocExamples', 'linterFailed'"
          DiagnosticCodes.InvalidManifestValue.Code, "The rule unusedBindings must be #error, #warning, #info, #hint, #off, not the string \"error\"" ],
        (Package.compileManifestFrom (SeededPackages.user ()) (Path.Combine(package.Root, "demo.nyxp")) text).Diagnostics
        |> List.map (fun diagnostic -> diagnostic.Code, diagnostic.Message)
    )

// Which settings a host takes is checked once the host is read (see `HostSettings`, and the HTTP host's tests).
[<Fact>]
let ``A host's settings must be a record`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.InvalidManifestValue.Code, "The host's `settings` must be a record, `(port = 3000)`, not 3000" ],
        errorsOf
            $"""
(
  package = (name = "demo", version = "0.1.0")
  dependencies = [(package = "acme.util", from = #path("../util"))]
  host = (package = "nanyx.http.host", from = #version("{Toolchain.version}"), settings = 3000)
)
"""
    )

[<Fact>]
let ``A linter must be named at the version the compiler ships, exactly, since the compiler runs it`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.VersionNotShipped.Code,
          $"The compiler ships 'nanyx.lint' {Toolchain.version}, not 0.1.0: name a package the compiler ships at its version exactly" ],
        errorsOf
            """
(
  package = (name = "demo", version = "0.1.0")
  linters = [(package = "nanyx.lint", from = #version("0.1.0"))]
)
"""
    )

[<Fact>]
let ``A host or a dependency the compiler ships is named at a version, as any package from the index is`` () =
    let manifest =
        okOf
            """
(
  package = (name = "demo", version = "0.1.0")
  dependencies = [(package = "nanyx.cli", from = #version("0.42.0"))]
  host = (package = "nanyx.cli.host", from = #version("99.0.0"))
)
"""
    Assert.Equal<(string * string) list>(
        [ "nanyx.cli", "0.42.0" ],
        manifest.Dependencies |> List.map (fun dependency -> dependency.Name, match dependency.Source with FromIndex requirement -> string requirement | other -> string other))
    Assert.Equal(Some("nanyx.cli.host", Some "99.0.0"), manifest.Host |> Option.map (fun host -> host.Package, host.Version |> Option.map string))


[<Fact>]
let ``A dependency listed twice is an error at the repeat`` () =
    let text =
        """
(
  package = (name = "demo", version = "0.1.0")
  dependencies = [(package = "acme.web", from = #path("../web")), (package = "acme.web", from = #path("../web"))]
)
"""
    let errors =
        match check text with
        | Result.Error errors -> errors
        | Result.Ok _ -> failwith "Expected errors"
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.InvalidManifestValue.Code, "The dependency 'acme.web' is listed twice, but a package lists each package it depends on once: remove one" ],
        errors |> List.map (fun error -> error.Code, error.Message)
    )
    Assert.Equal<(int * int) list>([ 3, 77 ], errors |> List.map (fun error -> error.Span.Value.StartLine, error.Span.Value.StartColumn))

[<Fact>]
let ``The compiler's version is its release, with no commit`` () =
    Assert.Matches(@"^\d+\.\d+\.\d+$", Toolchain.version)

[<Fact>]
let ``An entry is written with its strings escaped`` () =
    let reference = { Repository = { Owner = "acme"; Name = "web" }; File = None; Commit = "v\"1\\2" }
    Assert.Equal("""(package = "acme.web", from = #github(repo = "acme/web", commit = "v\"1\\2"))""", Manifest.entryText "" "acme.web" (OnGitHub reference))
[<Fact>]
let ``A package's nanyx is the oldest compiler it builds with, which the JSON of the manifest gives`` () =
    let manifest = okOf """(package = (name = "acme.demo", version = "0.1.0", sources = ["src/**/*.nyx"], nanyx = "0.32"))"""
    Assert.Equal(Some "0.32", manifest.Nanyx |> Option.map string)
    Assert.Equal(Some "0.32.0", (okOf """(package = (name = "demo", version = "0.1.0", nanyx = "0.32.0"))""").Nanyx |> Option.map string)
    Assert.Equal(None, (okOf """(package = (name = "demo", version = "0.1.0"))""").Nanyx)
    Assert.Contains("\"nanyx\": \"0.32\"", Manifest.toJson manifest.Value)

[<Fact>]
let ``A package whose nanyx is newer than the compiler is one error at the field, naming both versions`` () =
    let source = """(package = (name = "demo", version = "0.1.0", nanyx = "99.0"))"""
    let error = errorOf source
    Assert.Equal(DiagnosticCodes.NeedsOtherCompiler.Code, error.Code)
    Assert.Equal($"The package builds with nanyx 99.0 or later, and this is nanyx {Toolchain.version}: install a newer compiler to build it", error.Message)
    Assert.Equal("\"99.0\"", source.Substring(error.Span.Value.Start, error.Span.Value.End - error.Span.Value.Start))

[<Fact>]
let ``A package's nanyx can name one compiler only, which another compiler refuses at the field`` () =
    let manifest = okOf $"""(package = (name = "acme.engine", version = "0.1.0", nanyx = "={Toolchain.version}"))"""
    Assert.Equal(Some(true, SemanticVersion.tryParse Toolchain.version), manifest.Nanyx |> Option.map (fun nanyx -> nanyx.Exact, Some nanyx.Oldest))
    Assert.Contains($"\"nanyx\": \"={Toolchain.version}\"", Manifest.toJson manifest.Value)
    let source = """(package = (name = "demo", version = "0.1.0", nanyx = "=0.1.0"))"""
    let error = errorOf source
    Assert.Equal(DiagnosticCodes.NeedsOtherCompiler.Code, error.Code)
    Assert.Equal(
        $"The package builds with nanyx 0.1.0 only, and this is nanyx {Toolchain.version}: build it with that compiler, or use a version of the package made for this one",
        error.Message
    )
    Assert.Equal("\"=0.1.0\"", source.Substring(error.Span.Value.Start, error.Span.Value.End - error.Span.Value.Start))

[<Fact>]
let ``A package's nanyx must be a version, or its first numbers, or one compiler's version`` () =
    let error = errorOf """(package = (name = "demo", version = "0.1.0", nanyx = "latest"))"""
    Assert.Equal(DiagnosticCodes.InvalidManifestValue.Code, error.Code)
    Assert.Equal(
        "The package's `nanyx` \"latest\" must be a version, `0.43.0`, or its first numbers, `0.43`, for that compiler or a later one; or `=` and a whole version, `=0.43.0`, for that compiler only",
        error.Message
    )
    // One compiler is named by its whole version.
    Assert.Equal(DiagnosticCodes.InvalidManifestValue.Code, (errorOf """(package = (name = "demo", version = "0.1.0", nanyx = "=0.43"))""").Code)
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, (errorOf """(package = (name = "demo", version = "0.1.0", nanyx = 32))""").Code)

[<Fact>]
let ``The search for a file's manifest passes over a directory above it that can't be listed`` () =
    // Homebrew's test sandbox on Linux lets a program into `/` but not list it; `nanyx run` on a file there crashed.
    if not (System.OperatingSystem.IsWindows()) then
        use directory = new TempPackage([ "locked/inside/main.nyx", "println(1)\n" ])
        let locked = directory.Path "locked"
        File.SetUnixFileMode(locked, UnixFileMode.UserExecute)
        try
            Assert.Equal(Result.Ok None, Manifest.tryFind (directory.Path "locked/inside"))
        finally
            File.SetUnixFileMode(locked, UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute)