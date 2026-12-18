/// A package read while an editor saves it (#3813): the compiler reads a package's sources and its manifest letting a
/// writer in, so a file an editor holds open to write is still read, and a file the compiler is reading can still be
/// written.
module Nanyx.Compiler.Tests.Features.PackageReadWhileSaved

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private files =
    [ "app.nyxp", $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""
      "src/main.nyx", "module main\n\n@entry\ndef main = { -> () }\n" ]

/// `path` held open as an editor holds a file it is saving: written, letting others read and write it.
let private heldForWriting (path: string) =
    new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)

[<Fact>]
let ``A package whose source and manifest an editor holds open to write is found and built`` () =
    use package = new TempPackage(files)
    use _source = heldForWriting (Path.Combine(package.Root, "src", "main.nyx"))
    use _manifest = heldForWriting (Path.Combine(package.Root, "app.nyxp"))
    let build =
        match Package.findIn (SeededPackages.user ()) package.Root with
        | Result.Ok found -> Package.build found
        | Result.Error errors -> failwith (String.concat "\n" errors)
    Assert.Empty build.Diagnostics

[<Fact>]
let ``A file being read can be saved meanwhile`` () =
    use package = new TempPackage(files)
    let path = Path.Combine(package.Root, "src", "main.nyx")
    use reading = SharedFiles.openRead path
    File.WriteAllText(path, "module main\n")
    Assert.Equal("module main\n", SharedFiles.readText path)
