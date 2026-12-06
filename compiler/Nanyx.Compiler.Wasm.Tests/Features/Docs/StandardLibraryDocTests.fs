/// The examples in the standard library's doc comments and in the shipped packages', fenced ```nanyx test, run as tests
/// (see `DocTests`), so a broken example fails the build: the library's by `nanyx test --stdlib`, each package's by
/// `nanyx test` of a copy of it.
module TranspilerWasmTests.Features.Docs.StandardLibraryDocTests

open System.IO
open Xunit
open NyxCompiler
open TranspilerWasmTestHelpers

let private repository = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", "..", ".."))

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

[<Fact>]
let ``nanyx test --stdlib reads the examples from a checkout, and shows a broken one's failure there`` () =
    use checkout = new TempDirectory()
    let lists = File.ReadAllText(Path.Combine(repository, "stdlib", "nanyx", "prelude-lists.nyx")).ReplaceLineEndings "\n"
    let broken = lists.Replace("  assert([1, 2, 3] \\list.sum == 6)", "  assert([1, 2, 3] \\list.sum == 7)")
    Assert.NotEqual<string>(lists, broken)
    checkout.Write "nanyx/prelude-lists.nyx" broken
    let line = (broken.Substring(0, broken.IndexOf "\\list.sum == 7").Split '\n').Length
    let outcome = nanyxIn repository [ "test"; "--stdlib"; checkout.Path ]
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains($"  nanyx/prelude-lists.nyx:{line}:3: assert([1, 2, 3] \\list.sum == 7)\n", outcome.StandardOutput.ReplaceLineEndings "\n")

[<Fact>]
let ``nanyx test --stdlib with a path that is no directory is a usage error`` () =
    let outcome = nanyxIn repository [ "test"; "--stdlib"; Path.Combine(repository, "no such checkout") ]
    Assert.Equal(2, outcome.ExitCode)
    Assert.Contains("with --stdlib, the path is a checkout of the standard library's source", outcome.StandardError)

[<Fact>]
let ``Every example in the doc comments of the standard library and the shipped packages is a test or a fragment`` () =
    let places =
        StandardLibraryDocs.unmarkedExamples ()
        |> List.map (fun span -> $"{span.File}:{span.StartLine + 1}: fence it ```nanyx test or ```nanyx fragment")
    Assert.Equal<string list>([], places)
