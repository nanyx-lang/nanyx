/// A linter package's declaration in its manifest, and a project's `linters` entries that name linter packages (see
/// `LinterPackages`, and the Wasm tests' `LinterPackageTests.fs` for running them).
module Nanyx.Compiler.Tests.Features.Packages.LinterManifests

open System.IO
open Xunit
open NyxCompiler

let private check (text: string) = Manifest.check "demo.nyxp" (text.ReplaceLineEndings "\n")

/// Each problem with the manifest `text`, as its code and message.
let private errorsOf (text: string) =
    match check text with
    | Result.Error errors -> errors |> List.map (fun error -> error.Code, error.Message)
    | Result.Ok _ -> failwith "Expected errors"

let private okOf (text: string) =
    match check text with
    | Result.Ok manifest -> manifest
    | Result.Error errors -> failwith (errors |> List.map Manifest.describe |> String.concat "\n")

[<Fact>]
let ``A linter package declares its root, its name and its rules`` () =
    let manifest =
        okOf
            """
(
  package = (
    name = "acme.lint"
    version = "1.0.0"
    linter = (
      root = "acme.lint"
      name = "acme"
      rules = [
        (id = "noTodo", title = "TODO comment", severity = #info, description = "A TODO comment.")
        (id = "deadCode", title = "Dead code", severity = #warning, unnecessary = true)
      ]
    )
  )
)
"""
    let declared = manifest.DeclaresLinter.Value
    Assert.Equal("acme.lint", declared.Root)
    Assert.Equal("acme", declared.Name)
    Assert.Equal<(string * Severity * bool) list>(
        [ "noTodo", Severity.Info, false; "deadCode", Severity.Warning, true ],
        declared.Rules |> List.map (fun rule -> rule.Id, rule.DefaultSeverity, rule.Unnecessary)
    )

[<Fact>]
let ``A linter's declaration missing what it needs, or with a rule of the wrong severity, is a type error`` () =
    let noName = errorsOf """(package = (name = "acme.lint", version = "1.0.0", linter = (root = "acme.lint", rules = [])))"""
    Assert.Equal<string list>([ DiagnosticCodes.TypeMismatch.Code ], noName |> List.map fst)
    Assert.EndsWith("where only the second has 'name'", snd noName.Head)
    let off = errorsOf """(package = (name = "acme.lint", version = "1.0.0", linter = (root = "acme.lint", name = "acme", rules = [(id = "noTodo", title = "TODO", severity = #off)])))"""
    Assert.Equal<string list>([ DiagnosticCodes.TypeMismatch.Code ], off |> List.map fst)

[<Fact>]
let ``A linter's declaration with a rule id that is reserved or repeated is an error`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.InvalidManifestValue.Code, "Every linter has the rule 'linterFailed', which the compiler reports when the linter fails: give the rule another id"
          DiagnosticCodes.InvalidManifestValue.Code, "The rule 'noTodo' is declared twice, but each of a linter's rules has an id of its own: remove one" ],
        errorsOf
            """
(
  package = (
    name = "acme.lint"
    version = "1.0.0"
    linter = (
      root = "acme.lint"
      name = "acme"
      rules = [
        (id = "noTodo", title = "TODO comment", severity = #warning)
        (id = "linterFailed", title = "Failed", severity = #warning)
        (id = "noTodo", title = "TODO comment", severity = #info)
      ]
    )
  )
)
"""
    )

[<Fact>]
let ``A linter can't be named lint, whose codes are the linter host's own checks'`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.InvalidManifestValue.Code, "The linter host's own checks have the codes that start `lint/`, as `lint/unusedAllows`: give the linter another name" ],
        errorsOf """(package = (name = "acme.lint", version = "1.0.0", linter = (root = "acme.lint", name = "lint", rules = [])))"""
    )

[<Fact>]
let ``A linters entry names a linter package by its path or version`` () =
    let manifest =
        okOf
            """
(
  package = (name = "demo", version = "0.1.0")
  linters = [
    (package = "acme.lint", from = #path("../lint"), settings = (rules = (noTodo = #error)))
    (package = "other.lint", from = #version("1.2"))
  ]
)
"""
    Assert.Empty(manifest.Linters.Linters)
    Assert.Equal<(string * string option * string option) list>(
        [ "acme.lint", Some(Path.GetFullPath "../lint"), None; "other.lint", None, Some "1.2" ],
        manifest.LinterPackages |> List.map (fun entry -> entry.Package, entry.Path, entry.Version |> Option.map string)
    )

[<Fact>]
let ``A linter package's entry with no from is an error, unless the compiler ships it`` () =
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.InvalidManifestValue.Code,
          "The compiler doesn't ship 'acme.lint', so its entry needs a `from`: give the directory its package is in, `from = #path(\"../lint\")`, or the version to download, `from = #version(\"1.0\")`" ],
        errorsOf
            """
(
  package = (name = "demo", version = "0.1.0")
  linters = [(package = "acme.lint"), (package = "other.lint", from = #path("../other"))]
)
"""
    )

[<Fact>]
let ``The official linter is at the compiler's version, which its entry may leave out, or found by its path`` () =
    let manifest = okOf """(package = (name = "demo", version = "0.1.0"), linters = [(package = "nanyx.lint")])"""
    Assert.Equal<string option list>([ Some Toolchain.version ], manifest.LinterPackages |> List.map (fun entry -> entry.Version |> Option.map string))
    let byPath = okOf """(package = (name = "demo", version = "0.1.0"), linters = [(package = "nanyx.lint", from = #path("../lint"))])"""
    Assert.Equal<string option list>([ Some(Path.GetFullPath "../lint") ], byPath.LinterPackages |> List.map _.Path)
    Assert.Equal<(string * string) list>(
        [ DiagnosticCodes.VersionNotShipped.Code, $"The compiler ships 'nanyx.lint' {Toolchain.version}, not 0.1.0: name a package the compiler ships at its version exactly" ],
        errorsOf """(package = (name = "demo", version = "0.1.0"), linters = [(package = "nanyx.lint", from = #version("0.1.0"))])"""
    )
