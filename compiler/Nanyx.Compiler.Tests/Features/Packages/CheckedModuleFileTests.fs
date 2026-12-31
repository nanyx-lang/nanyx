/// The checks of a package's own modules on disk (step N2, in The compiler's architecture): a build that has kept
/// nothing reads a module's check from its file while the check stands (`CheckedModuleFiles`).
module Nanyx.Compiler.Tests.Features.Packages.CheckedModuleFiles

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private manifest = $"""(package = (name = "demo", version = "0.1.0"), {consoleHostEntry})"""

let private mainSource =
    withFinalNewline """module main

import util

@entry
def main = {
  println("{one}")
}"""

let private utilSource (value: string) =
    withFinalNewline $"""module util

import deep

export def one = zero + {value}"""

let private deepSource (body: string) =
    withFinalNewline $"""module deep

export def zero = {body}"""

/// A package whose main.nyx imports util.nyx, which imports deep.nyx.
let private package () =
    new TempPackage(
        [ "demo.nyxp", manifest
          "src/main.nyx", mainSource
          "src/util.nyx", utilSource "1"
          "src/deep.nyx", deepSource "0" ])

/// Builds `package` as a new process does, with nothing kept of its modules but their files, reading and writing them:
/// what the build reports of the checks of util.nyx and deep.nyx (see `Recording`), and the build.
let private build (package: TempPackage) =
    Compiler.forgetCheckedPackages (Path.GetFullPath package.Root)
    let recording = Recording()
    let found = Package.ofManifestFrom (SeededPackages.user ()) (package.Path "demo.nyxp") |> Result.defaultWith (fun problems -> failwith $"%A{problems}")
    ModuleChecksOnDisk.start true
    let build = try Package.buildReporting recording found finally ModuleChecksOnDisk.finish ()
    let events =
        recording.Events
        |> List.filter (fun event -> event.Contains package.Root && not (event.Contains "main.nyx") && not (event.StartsWith "file "))
        |> List.map (fun event -> event.Replace(Path.GetFullPath(package.Root), "").Replace('\\', '/'))
        |> List.distinct
    events, build

/// The files the checks of the modules of `package` are kept in.
let private files (package: TempPackage) =
    let directory = package.Path ".nanyx/checked"
    if Directory.Exists directory then Directory.GetFiles(directory, "*.bin", SearchOption.AllDirectories) |> List.ofArray else []

[<Fact>]
let ``A build that has kept nothing reads the checks an earlier build wrote`` () =
    use package = package ()
    let first, built = build package
    Assert.Empty(built.Diagnostics)
    Assert.Contains("start /src/util.nyx", first)
    Assert.Contains("start /src/deep.nyx", first)
    Assert.Equal(2, (files package).Length)
    let second, again = build package
    Assert.Empty(again.Diagnostics)
    Assert.Equal<string list>([ "reused /src/deep.nyx"; "reused /src/util.nyx" ], List.sort second)

[<Fact>]
let ``After an edit to a body, a build that has kept nothing checks its module and reads those that import it`` () =
    use package = package ()
    build package |> ignore
    File.WriteAllText(package.Path "src/deep.nyx", deepSource "10")
    let events, built = build package
    Assert.Empty(built.Diagnostics)
    // deep is told as reused too, where the build needs it again once it is checked.
    Assert.Equal<string list>([ "end /src/deep.nyx"; "reused /src/util.nyx"; "start /src/deep.nyx" ], events |> List.filter ((<>) "reused /src/deep.nyx") |> List.sort)

[<Fact>]
let ``After an edit to an export's type, a build that has kept nothing checks the modules that import it too`` () =
    use package = package ()
    build package |> ignore
    File.WriteAllText(package.Path "src/deep.nyx", deepSource "0.5")
    File.WriteAllText(package.Path "src/util.nyx", utilSource "1.5")
    File.WriteAllText(package.Path "src/deep.nyx", deepSource "2.5")
    let events, built = build package
    Assert.Empty(built.Diagnostics)
    Assert.Contains("start /src/deep.nyx", events)
    Assert.Contains("start /src/util.nyx", events)
    // util's text reads as it did when its check was written, and deep shows another type: its check is made again.
    File.WriteAllText(package.Path "src/deep.nyx", deepSource "3")
    let events, built = build package
    Assert.NotEmpty(built.Diagnostics |> List.filter Diagnostics.isError)
    Assert.Contains("start /src/util.nyx", events)

[<Fact>]
let ``A file that isn't as it was written is not read`` () =
    use package = package ()
    build package |> ignore
    for file in files package do
        let bytes = File.ReadAllBytes file
        bytes[bytes.Length - 1] <- bytes[bytes.Length - 1] ^^^ 0xFFuy
        File.WriteAllBytes(file, bytes)
    let events, built = build package
    Assert.Empty(built.Diagnostics)
    Assert.Contains("start /src/util.nyx", events)
    Assert.Contains("start /src/deep.nyx", events)

[<Fact>]
let ``A module read from its file reports the warnings its check did`` () =
    use package = package ()
    File.WriteAllText(package.Path "src/deep.nyx", withFinalNewline "module deep\n\nexport def zero = {\n  def unused = 1\n  0\n}")
    let _, first = build package
    let events, second = build package
    Assert.Contains("reused /src/deep.nyx", events)
    Assert.NotEmpty(first.Diagnostics)
    Assert.Equal<string list>(first.Diagnostics |> List.map _.Message, second.Diagnostics |> List.map _.Message)

[<Fact>]
let ``A build that isn't a command's own keeps no file`` () =
    use package = package ()
    let found = Package.ofManifestFrom (SeededPackages.user ()) (package.Path "demo.nyxp") |> Result.defaultWith (fun problems -> failwith $"%A{problems}")
    Assert.Empty((Package.build found).Diagnostics)
    Assert.Empty(files package)
