/// The examples in the standard library's doc comments and in the shipped packages', fenced ```nanyx test, run as tests
/// (see `DocTests`), so a broken example fails the build: the library's by `nanyx test --stdlib`, each package's by
/// `nanyx test` of a copy of it.
module TranspilerWasmTests.Features.Docs.StandardLibraryDocTests

open System.IO
open Xunit
open TranspilerWasmTestHelpers

let private repository = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", ".."))

/// The output of a run that failed, for its assertion.
let private failure (outcome: RunOutcome) = $"{outcome.StandardOutput}\n{outcome.StandardError}"

[<Fact>]
let ``The standard library's doc tests pass`` () =
    let outcome = nanyxIn repository [ "test"; "--stdlib"; Path.Combine(repository, "stdlib") ]
    Assert.True((outcome.ExitCode = 0), failure outcome)
    Assert.Contains("PASS list.sum.`example 1`", outcome.StandardOutput)

[<Fact>]
let ``The shipped packages' doc tests pass`` () =
    let documented =
        Directory.EnumerateDirectories(Path.Combine(repository, "packages"))
        |> Seq.filter (fun package ->
            Directory.EnumerateFiles(package, "*.nyx", SearchOption.AllDirectories)
            |> Seq.exists (fun file -> (File.ReadAllText file).Contains "```nanyx test"))
        |> List.ofSeq
    for package in documented do
        // A copy, so that the run writes nothing beside the package: its lockfile, say.
        use directory = new TempDirectory()
        for file in Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories) do
            let relative = Path.GetRelativePath(package, file)
            if not (relative.StartsWith ".nanyx") then
                let target = Path.Combine(directory.Path, relative)
                Directory.CreateDirectory(Path.GetDirectoryName target) |> ignore
                File.Copy(file, target)
        let outcome = nanyxIn directory.Path [ "test"; "--no-traces" ]
        Assert.True((outcome.ExitCode = 0), $"{Path.GetFileName package}:\n{failure outcome}")
