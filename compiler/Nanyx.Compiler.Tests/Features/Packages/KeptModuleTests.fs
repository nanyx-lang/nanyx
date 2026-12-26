module Nanyx.Compiler.Tests.Features.Packages.KeptModules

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

let private deepSource = withFinalNewline """module deep

export def zero = 0"""

/// A package whose main.nyx imports util.nyx, which imports deep.nyx.
let private package () =
    new TempPackage(
        [ "demo.nyxp", manifest
          "src/main.nyx", mainSource
          "src/util.nyx", utilSource "1"
          "src/deep.nyx", deepSource ])

/// What the compile of main.nyx, as the language server compiles it with `readFile`, reports of the package's own
/// modules other than main's (see `Recording`), with the result.
let private compileMain (package: TempPackage) (readFile: string -> string) =
    let main = package.Path "src/main.nyx"
    let recording = Recording()
    let result = Package.compileSourceReading (SeededPackages.user ()) recording readFile Linters.none main (File.ReadAllText main)
    Assert.True(result.TypeChecked, sprintf "%A" result.Diagnostics)
    let others = recording.Events |> List.filter (fun event -> event.Contains package.Root && not (event.Contains "main.nyx"))
    others |> List.map (fun event -> event.Replace(Path.GetFullPath(package.Root), "").Replace('\\', '/')), result

[<Fact>]
let ``A package module a compile imports is not checked again in the next compile`` () =
    use package = package ()
    compileMain package File.ReadAllText |> ignore
    let events, _ = compileMain package File.ReadAllText
    // deep comes in with util, as what a standard-library module imports does.
    Assert.Equal<string list>([ "reused /src/util.nyx" ], events)

[<Fact>]
let ``A package module whose file changed is checked again`` () =
    use package = package ()
    compileMain package File.ReadAllText |> ignore
    File.WriteAllText(package.Path "src/util.nyx", utilSource "41")
    let events, _ = compileMain package File.ReadAllText
    Assert.Equal<string list>([ "start /src/util.nyx"; "reused /src/deep.nyx"; "end /src/util.nyx" ], events)

// A kept check stands on what the modules it imports show it, not on their text (see Step 2.5, in The compiler's
// architecture): what an edit checks again is what could tell it was made.

[<Fact>]
let ``An edit to a body checks its module again, and no module that imports it`` () =
    use package = package ()
    compileMain package File.ReadAllText |> ignore
    File.WriteAllText(package.Path "src/deep.nyx", deepSource.Replace("= 0", "= 10"))
    let events, _ = compileMain package File.ReadAllText
    Assert.Equal<string list>([ "start /src/deep.nyx"; "end /src/deep.nyx"; "reused /src/util.nyx" ], events)
    // And nothing after it: the check that stood has read what there is now.
    let events, _ = compileMain package File.ReadAllText
    Assert.Equal<string list>([ "reused /src/util.nyx" ], events)

[<Fact>]
let ``An edit that only moves a module's definitions checks no module that imports it`` () =
    use package = package ()
    compileMain package File.ReadAllText |> ignore
    File.WriteAllText(package.Path "src/deep.nyx", deepSource.Replace("export def zero", "-- Nothing.\n\nexport def zero"))
    let events, _ = compileMain package File.ReadAllText
    Assert.Equal<string list>([ "start /src/deep.nyx"; "end /src/deep.nyx"; "reused /src/util.nyx" ], events)

[<Fact>]
let ``An edit to what a module exports checks the modules that import it again`` () =
    use package = package ()
    compileMain package File.ReadAllText |> ignore
    File.WriteAllText(package.Path "src/deep.nyx", deepSource + "\nexport def other = 1\n")
    let events, _ = compileMain package File.ReadAllText
    Assert.Equal<string list>([ "start /src/deep.nyx"; "end /src/deep.nyx"; "start /src/util.nyx"; "reused /src/deep.nyx"; "end /src/util.nyx" ], events)

[<Fact>]
let ``An edit to the type of an export checks the modules that import it again`` () =
    use package = package ()
    compileMain package File.ReadAllText |> ignore
    File.WriteAllText(package.Path "src/deep.nyx", deepSource.Replace("= 0", "= 0.5"))
    let main = package.Path "src/main.nyx"
    let recording = Recording()
    let result = Package.compileSourceReading (SeededPackages.user ()) recording File.ReadAllText Linters.none main (File.ReadAllText main)
    // `zero + 1` no longer checks, and it is util that says so.
    Assert.False(result.TypeChecked)
    Assert.Contains(recording.Events, fun event -> event.StartsWith "start" && event.EndsWith "util.nyx")

[<Fact>]
let ``An error in a body is still reported through the modules that import its module`` () =
    use package = package ()
    compileMain package File.ReadAllText |> ignore
    File.WriteAllText(package.Path "src/deep.nyx", withFinalNewline "module deep\n\nexport def zero: int = missing")
    let main = package.Path "src/main.nyx"
    let result = Package.compileSourceReading (SeededPackages.user ()) (Recording()) File.ReadAllText Linters.none main (File.ReadAllText main)
    let diagnostic = Assert.Single(result.Diagnostics |> List.filter (fun diagnostic -> diagnostic.Severity = Severity.Error))
    Assert.Equal(DiagnosticCodes.UnknownIdentifier.Code, diagnostic.Code)
    Assert.EndsWith("deep.nyx", (spanOf diagnostic).File)
    // Mended, it is clean again.
    File.WriteAllText(package.Path "src/deep.nyx", deepSource)
    let _, result = compileMain package File.ReadAllText
    Assert.Empty(result.Diagnostics)

[<Fact>]
let ``A package module is checked again when the editor's text of its file differs from the last check's`` () =
    use package = package ()
    compileMain package File.ReadAllText |> ignore
    let util = Path.GetFullPath(package.Path "src/util.nyx")
    let edited (file: string) = if file = util then utilSource "2" else File.ReadAllText file
    let events, _ = compileMain package edited
    Assert.Equal<string list>([ "start /src/util.nyx"; "reused /src/deep.nyx"; "end /src/util.nyx" ], events)

[<Fact>]
let ``A module that re-exports another says where the other's definitions are now, though its own check stood`` () =
    use package =
        new TempPackage(
            [ "demo.nyxp", manifest
              "src/main.nyx", withFinalNewline "module main\n\nimport util\n\n@entry\ndef main = {\n  println(\"{zero}\")\n}"
              "src/util.nyx", withFinalNewline "module util\n\nexport deep (zero)"
              "src/deep.nyx", deepSource ])
    let declaredAt () =
        let events, result = compileMain package File.ReadAllText
        let symbol = result.Typed.Value.Symbols.Values |> Seq.find (fun symbol -> symbol.Name = "zero")
        events, symbol.Declaration.StartLine
    Assert.Equal(2, snd (declaredAt ()))
    File.WriteAllText(package.Path "src/deep.nyx", deepSource.Replace("export def zero", "-- Nothing.\n\nexport def zero"))
    let events, line = declaredAt ()
    Assert.Equal<string list>([ "start /src/deep.nyx"; "end /src/deep.nyx"; "reused /src/util.nyx" ], events)
    Assert.Equal(4, line)