module Nanyx.Compiler.Tests.Features.Packages.ManifestRereading

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The manifest at `path`, read.
let private readOk (path: string) =
    match Manifest.read path with
    | Result.Ok manifest -> manifest
    | Result.Error errors -> failwith (errors |> List.map Manifest.describe |> String.concat "\n")

[<Fact>]
let ``A manifest read again with the same text isn't parsed again`` () =
    // The type check of a manifest is kept as ManifestTypes keeps it (see PlaygroundHostTests).
    use package = new TempPackage([ "demo.nyxp", """(package = (name = "demo", version = "0.1.0"))""" ])
    let path = Path.Combine(package.Root, "demo.nyxp")
    let first = readOk path
    let second = readOk path
    Assert.Same(first.Value, second.Value)
    Assert.Equal("demo", second.Name)

[<Fact>]
let ``A manifest read again after its text changed is read as it is now`` () =
    use package = new TempPackage([ "demo.nyxp", """(package = (name = "demo", version = "0.1.0"))""" ])
    let path = Path.Combine(package.Root, "demo.nyxp")
    let first = readOk path
    File.WriteAllText(path, """(package = (name = "demo", version = "0.2.0"))""")
    let second = readOk path
    Assert.NotSame(first.Value, second.Value)
    Assert.Equal("0.2.0", second.Version)
    File.WriteAllText(path, """(package = (name = "demo", version = "zero"))""")
    match Manifest.read path with
    | Result.Error [ error ] -> Assert.Equal(DiagnosticCodes.InvalidManifestValue.Code, error.Code)
    | other -> failwith $"Expected the one error about its version, but got {other}"
