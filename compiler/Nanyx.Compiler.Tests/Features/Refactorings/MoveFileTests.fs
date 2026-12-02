module Nanyx.Compiler.Tests.Features.Refactorings.MoveFile

open System.IO
open Xunit
open Nanyx.Formatter
open NyxCompiler
open NyxCompiler.Refactorings
open Nanyx.Compiler.Tests.TestSupport

// Moving a file (#1831): the imports of it by path, and its own, written again from where the files are after the move.

/// A script that the others import by path, and that imports `lib/util.nyx` itself.
let private shapes =
    """import "./lib/util" as util

export def sides: int = util.four
"""

let private util =
    """export def four: int = 4
"""

/// Scripts that import `shapes.nyx`: from a folder below, with `.nyx` written, from a sibling folder, and without `./`.
let private scripts =
    [ "shapes.nyx", shapes
      "lib/util.nyx", util
      "app/main.nyx", "import \"../shapes\" as shapes\n\nprintln(\"{shapes.sides}\")\n"
      "app/report.nyx", "import \"../shapes.nyx\" as s\n\nprintln(\"{s.sides}\")\n"
      "tools/draw.nyx", "import \"../shapes\" as shapes\n\nprintln(\"{shapes.sides + 1}\")\n"
      "side.nyx", "import \"shapes\" as shapes\n\nprintln(\"{shapes.sides}\")\n" ]

/// Where `path` is once `moves` are made.
let private movedPath (moves: (string * string) list) (path: string) =
    moves |> List.tryPick (fun (old, renamed) -> if old = path then Some renamed else None) |> Option.defaultValue path

/// Each file of `files` (a path under a new folder and its text), compiled and checked to have no errors.
let private compilesCleanly (folder: TempPackage) (paths: string list) =
    for path in paths |> List.filter (fun path -> path.EndsWith ".nyx") do
        let result = Compiler.compileFile (folder.Path path)
        Assert.True(result.Diagnostics |> List.forall (Diagnostics.isError >> not), sprintf "%s: %A" path result.Diagnostics)

/// `files` in a new folder, with `moves` made (each a path under the folder and its new one): the edits made where the
/// files are, then the files moved, as an editor does, each file checked to compile, before and after, and each edited
/// one to be formatted; gives the text of each edited file by its path after the move, or why the move is refused.
let private moved (files: (string * string) list) (moves: (string * string) list) =
    use folder = new TempPackage(files)
    compilesCleanly folder (files |> List.map fst)
    let full (path: string) = Path.GetFullPath(folder.Path path)
    let relative (path: string) = Path.GetRelativePath(folder.Root, path).Replace('\\', '/')
    let texts = files |> List.map (fun (path, _) -> full path, File.ReadAllText(full path))
    MoveFile.edits texts (moves |> List.map (fun (old, renamed) -> full old, full renamed))
    |> Result.map (fun edits ->
        for path, fileEdits in edits do
            File.WriteAllText(path, applyEdits (normalized (File.ReadAllText path)) fileEdits)
        for old, renamed in moves do
            Directory.CreateDirectory(Path.GetDirectoryName(full renamed)) |> ignore
            File.Move(full old, full renamed)
        compilesCleanly folder (files |> List.map (fst >> movedPath moves))
        edits
        |> List.map (fun (path, _) ->
            let now = movedPath moves (relative path)
            let text = File.ReadAllText(full now)
            match FormatCommand.formatText Formatter.Options.defaults now text with
            | FormatCommand.Formatting.Formatted formatted -> Assert.Equal(formatted, text)
            | other -> failwithf "%A" other
            now, text)
        |> Map.ofList)

let private expectEdits = function Ok texts -> texts | Error reason -> failwith reason

[<Fact>]
let ``Moving an imported script rewrites each import of it by path, keeping ./ and .nyx where they were`` () =
    let texts = moved scripts [ "shapes.nyx", "geometry/shapes.nyx" ] |> expectEdits
    Assert.Equal<string list>([ "app/main.nyx"; "app/report.nyx"; "geometry/shapes.nyx"; "side.nyx"; "tools/draw.nyx" ], texts.Keys |> List.ofSeq)
    Assert.StartsWith("import \"../geometry/shapes\" as shapes\n", texts["app/main.nyx"])
    Assert.StartsWith("import \"../geometry/shapes.nyx\" as s\n", texts["app/report.nyx"])
    // An importer in a sibling folder.
    Assert.StartsWith("import \"../geometry/shapes\" as shapes\n", texts["tools/draw.nyx"])
    Assert.StartsWith("import \"geometry/shapes\" as shapes\n", texts["side.nyx"])
    // The moved script's own import, from its new folder.
    Assert.StartsWith("import \"../lib/util\" as util\n", texts["geometry/shapes.nyx"])

[<Fact>]
let ``Moving an importer rewrites its own imports by path from its new folder`` () =
    let texts = moved scripts [ "app/main.nyx", "app/screens/main.nyx" ] |> expectEdits
    Assert.Equal<string list>([ "app/screens/main.nyx" ], texts.Keys |> List.ofSeq)
    Assert.StartsWith("import \"../../shapes\" as shapes\n", texts["app/screens/main.nyx"])

[<Fact>]
let ``Moving a folder's files together writes each import from where both files are after the move`` () =
    let texts = moved scripts [ "shapes.nyx", "all/shapes.nyx"; "lib/util.nyx", "all/lib/util.nyx" ] |> expectEdits
    Assert.False(texts.ContainsKey "all/shapes.nyx", "shapes.nyx's import of lib/util.nyx is written the same from the new folder")
    Assert.StartsWith("import \"../all/shapes\" as shapes\n", texts["app/main.nyx"])

[<Fact>]
let ``Moving a file nothing imports by path changes nothing`` () =
    let texts = moved scripts [ "tools/draw.nyx", "tools/old/draw2.nyx" ] |> expectEdits
    Assert.Equal<string list>([ "tools/old/draw2.nyx" ], texts.Keys |> List.ofSeq)
    Assert.StartsWith("import \"../../shapes\" as shapes\n", texts["tools/old/draw2.nyx"])

[<Fact>]
let ``Moving a module within its package needs no edit, since its package imports it by name`` () =
    let package =
        [ "app.nyxp", """package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"])
"""
          "src/geometry.nyx", "export module geometry\n\nexport def sides: int = 4\n"
          "src/report.nyx", "export module report\n\nimport geometry\n\nexport def total: int = geometry.sides\n" ]
    use folder = new TempPackage(package)
    let full (path: string) = Path.GetFullPath(folder.Path path)
    let texts = package |> List.map (fun (path, text) -> full path, text)
    let edits = MoveFile.edits texts [ full "src/geometry.nyx", full "src/shapes/geometry.nyx" ] |> expectEdits
    Assert.Empty(edits)

[<Fact>]
let ``A package module that imports a script outside its sources is rewritten like any importer`` () =
    let files =
        [ "shapes.nyx", util
          "app/app.nyxp", """package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"])
"""
          "app/src/report.nyx", "export module report\n\nimport \"../../shapes\" as shapes\n\nexport def total: int = shapes.four\n" ]
    use folder = new TempPackage(files)
    let full (path: string) = Path.GetFullPath(folder.Path path)
    let texts = files |> List.filter (fst >> fun path -> path.EndsWith ".nyx") |> List.map (fun (path, text) -> full path, text)
    let edits = MoveFile.edits texts [ full "shapes.nyx", full "shared/shapes.nyx" ] |> expectEdits
    let path, fileEdits = Assert.Single edits
    Assert.Equal(full "app/src/report.nyx", path)
    Assert.Contains("import \"../../shared/shapes\" as shapes", applyEdits (normalized (snd texts[1])) fileEdits)

[<Fact>]
let ``A move onto a file that is there already is refused`` () =
    match moved scripts [ "shapes.nyx", "lib/util.nyx" ] with
    | Error reason -> Assert.EndsWith(" already", reason)
    | Ok texts -> failwithf "expected a refusal, got %A" texts

[<Fact>]
let ``Two files moved to one place are refused`` () =
    match moved scripts [ "app/main.nyx", "main.nyx"; "tools/draw.nyx", "main.nyx" ] with
    | Error reason -> Assert.Contains("would both move to", reason)
    | Ok texts -> failwithf "expected a refusal, got %A" texts

[<Fact>]
let ``A move onto the place of a file moved away is made`` () =
    let texts = moved scripts [ "lib/util.nyx", "lib/old/util.nyx"; "shapes.nyx", "lib/util.nyx" ] |> expectEdits
    Assert.StartsWith("import \"./old/util\" as util\n", texts["lib/util.nyx"])
    Assert.StartsWith("import \"../lib/util\" as shapes\n", texts["app/main.nyx"])
