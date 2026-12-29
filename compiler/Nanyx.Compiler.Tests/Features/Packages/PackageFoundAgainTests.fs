module Nanyx.Compiler.Tests.Features.Packages.PackageFoundAgain

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A command that watches a package's directories says which files changed since it last found the package
// (`PackageModules.changedOnly`), and `Package.findIn` then gives the package it found before where those files
// declare what they did, looking at nothing else: the same object. Anything else finds it afresh.

let private manifest = $"""(package = (name = "demo", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""

let private mainSource (greeting: string) = withFinalNewline $"module main\n\n@entry\ndef main = {{\n  println(\"{greeting}\")\n}}"

/// A package of two files, an entry and a module `util`.
let private demo () =
    new TempPackage([ "demo.nyxp", manifest; "src/main.nyx", mainSource "hi"; "src/util.nyx", "module util\n\nexport def one = 1\n" ])

/// The package found in `package`'s directory by a command that has seen `changed`, files of it, change since it last
/// found it, with whether the package was found by them.
let private foundHaving (store: PackageStore) (package: TempPackage) (changed: string list) =
    let files = PackageModules.ChangedFiles(changed |> List.map (package.Path >> Path.GetFullPath))
    use _ = PackageModules.changedOnly files
    okOf (Package.findIn store package.Root), files.Seen

[<Fact>]
let ``A package whose changed file declares what it did is the package found before`` () =
    use package = demo ()
    let store = SeededPackages.user ()
    let first = okOf (Package.findIn store package.Root)
    File.WriteAllText(package.Path "src/main.nyx", mainSource "hello there")
    let again, seen = foundHaving store package [ "src/main.nyx" ]
    Assert.Same(first, again)
    Assert.True seen
    // And with nothing changed at all.
    Assert.Same(first, fst (foundHaving store package []))

[<Fact>]
let ``A package found by a command that says nothing of what changed is found afresh`` () =
    use package = demo ()
    let store = SeededPackages.user ()
    let first = okOf (Package.findIn store package.Root)
    Assert.NotSame(first, okOf (Package.findIn store package.Root))

[<Fact>]
let ``A changed file that declares another module is a package found afresh`` () =
    use package = demo ()
    let store = SeededPackages.user ()
    let first = okOf (Package.findIn store package.Root)
    File.WriteAllText(package.Path "src/util.nyx", "module helpers\n\nexport def one = 1\n")
    let again, seen = foundHaving store package [ "src/util.nyx" ]
    Assert.NotSame(first, again)
    Assert.True seen
    Assert.True((Package.modules again).Modules.ContainsKey "helpers")
    // The package found then is the one found next, the file being as it was found.
    Assert.Same(again, fst (foundHaving store package [ "src/util.nyx" ]))

[<Fact>]
let ``A new file, a file that is gone and a changed manifest are each a package found afresh`` () =
    use package = demo ()
    let store = SeededPackages.user ()
    let first = okOf (Package.findIn store package.Root)
    File.WriteAllText(package.Path "src/more.nyx", "module more\n\nexport def two = 2\n")
    let withMore, _ = foundHaving store package [ "src/more.nyx" ]
    Assert.NotSame(first, withMore)
    Assert.Contains(Path.GetFullPath(package.Path "src/more.nyx"), withMore.Sources)
    File.Delete(package.Path "src/more.nyx")
    let without, _ = foundHaving store package [ "src/more.nyx" ]
    Assert.NotSame(withMore, without)
    Assert.DoesNotContain(Path.GetFullPath(package.Path "src/more.nyx"), without.Sources)
    File.WriteAllText(package.Path "demo.nyxp", manifest.Replace("0.1.0", "0.2.0"))
    let newer, _ = foundHaving store package [ "demo.nyxp" ]
    Assert.NotSame(without, newer)
    Assert.Equal("0.2.0", newer.Manifest.Version)

[<Fact>]
let ``A manifest that changed without the command hearing of it is a package found afresh`` () =
    use package = demo ()
    let store = SeededPackages.user ()
    let first = okOf (Package.findIn store package.Root)
    File.WriteAllText(package.Path "demo.nyxp", manifest.Replace("0.1.0", "0.10.0"))
    let again, _ = foundHaving store package []
    Assert.NotSame(first, again)
    Assert.Equal("0.10.0", again.Manifest.Version)