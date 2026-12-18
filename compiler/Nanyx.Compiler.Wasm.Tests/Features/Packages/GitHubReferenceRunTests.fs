/// A package with a GitHub reference in its manifest is built from the package cache (#1472, #1742): `nanyx run`, as
/// `nanyx pull` does, fetches what isn't there yet first, and a build reads only the cache.
module TranspilerWasmTests.Features.Packages.GitHubReferenceRun

open System.IO
open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Running a package with a file on GitHub reads it from the package cache`` () =
    use directory = new TempDirectory()
    let commit = "1f8ae8b3c9d04e5f6a7b8c9d0e1f2a3b4c5d6e7f"
    directory.Write
        "app/app.nyxp"
        $"""(
  package = (name = "app", version = "0.1.0")
  modules = [(name = "retry", from = #github(repo = "acme/snippets/retry.nyx", commit = "{commit}"))]
  {consoleHostEntry}
)
"""
    directory.Write "app/main.nyx" "module main\n\nimport retry\n\n@entry\ndef main = {\n  println(twice(2))\n}\n"
    let store = storeIn directory
    let store = { store with GitHub = NyxCompiler.GitHub.cached store.Cache }
    // As a pull left it: found in the cache, `nanyx run` downloads nothing.
    let cached = NyxCompiler.GitHub.fileIn store.Cache { Owner = "acme"; Name = "snippets" } commit "retry.nyx"
    Directory.CreateDirectory(Path.GetDirectoryName cached) |> ignore
    File.WriteAllText(cached, "export def twice = { n: int -> n * 2 }\n")
    let outcome = nanyxInStore store (Path.Combine(directory.Path, "app")) [ "run" ]
    Assert.True(outcome.ExitCode = 0, outcome.StandardError)
    Assert.Equal(0, outcome.ExitCode)
    Assert.Equal("4", outcome.StandardOutput.Trim())
