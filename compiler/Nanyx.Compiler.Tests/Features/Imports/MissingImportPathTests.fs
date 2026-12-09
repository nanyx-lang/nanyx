/// The error for an import of a file that isn't there names the file it looked for, its whole path (#4023).
module Nanyx.Compiler.Tests.Features.MissingImportPath

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private missingImport (dir: string) (mainDir: string) (import: string) =
    Directory.CreateDirectory mainDir |> ignore
    let mainPath = Path.Combine(mainDir, "main.nyx")
    File.WriteAllText(mainPath, $"import \"{import}\" as m\n\ndef main = m.x\n")
    let result = Compiler.compileFile mainPath
    let diagnostic =
        Assert.Single(result.Diagnostics |> List.filter (fun diagnostic -> diagnostic.Code = DiagnosticCodes.ImportNotFound.Code))
    diagnostic.Subject

[<Fact>]
let ``A missing file import names the file looked for, with its extension and without ./`` () =
    withTempDir (fun dir ->
        let subject = missingImport dir dir "./nothere"
        Assert.Equal(Some (Path.Combine(Path.GetFullPath dir, "nothere.nyx")), subject))

[<Fact>]
let ``A missing file import written with ../ names the directory it resolved to`` () =
    withTempDir (fun dir ->
        let subject = missingImport dir (Path.Combine(dir, "app")) "../lib/nothere"
        Assert.Equal(Some (Path.Combine(Path.GetFullPath dir, "lib", "nothere.nyx")), subject))
