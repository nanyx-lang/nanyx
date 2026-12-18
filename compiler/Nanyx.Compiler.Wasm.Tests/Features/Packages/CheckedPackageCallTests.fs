/// A package from the index is read from its checked file (see `CheckedPackages`), and its modules call each other's
/// functions as a package's found by its path do. A module of it was once checked again for each module that imported
/// it while the file was written, and the file kept the types of only one check, so a program that reached a function
/// one module inlined from another failed with NYX0301.
module TranspilerWasmTests.Features.Packages.CheckedPackageCall

open System.IO
open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``A program runs a function of a cached package that calls a function of another of its modules with a lambda in it`` () =
    use directory = new TempDirectory()
    let store = storeIn directory
    directory.Write "words/words.nyxp" """(package = (name = "acme.words", version = "1.0.0"))
"""
    directory.Write "words/joined.nyx" """export module joined

--| `parts` one after the other.
export def joined: list(string) -> string = { parts ->
  list.fold(parts, "", { written, part -> written ++ part })
}
"""
    directory.Write "words/loud.nyx" """export module loud

import joined as joined

--| `parts` joined, then a `!`.
export def loud: list(string) -> string = { parts ->
  joined.joined(parts) ++ "!"
}
"""
    publishToIndex store (Path.Combine(directory.Path, "words")) [] "" |> ignore
    directory.Write
        "app/app.nyxp"
        $"""(
  package = (name = "app", version = "0.1.0")
  {consoleHostEntry}
  dependencies = [(package = "acme.words", from = #version("1.0"))]
)
"""
    directory.Write
        "app/main.nyx"
        """module main

import acme.words/loud as loud

@entry
def main = { println(loud.loud(["a", "b"])) }
"""
    let app = Path.Combine(directory.Path, "app")
    Assert.Equal(0, (nanyxInStore store app [ "pull" ]).ExitCode)
    // The first run checks the package and writes its checked file; the second reads it.
    for _ in 1..2 do
        let outcome = nanyxInStore store app [ "run" ]
        Assert.Equal("", outcome.StandardError)
        Assert.Equal("ab!\n", outcome.StandardOutput.ReplaceLineEndings "\n")
