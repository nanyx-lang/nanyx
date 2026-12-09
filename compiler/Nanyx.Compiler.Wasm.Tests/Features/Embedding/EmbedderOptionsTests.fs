/// What a module compiled for an embedder other than the CLI's runtime, such as a page, asks for (#2150): its start
/// exported rather than run when it is instantiated (`WasmOptions.ExportStart`), and what `dbg` prints given to the
/// embedder's `nanyx:debug` `dbg` with no probes (`WasmOptions.DbgToEmbedder`).
module TranspilerWasmTests.Features.Embedding.EmbedderOptions

open System
open System.IO
open Xunit
open NyxCompiler
open Transpiler.Wasm.CodeGen
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

[<Fact>]
let ``A module whose start is exported doesn't run when instantiated, and runs when the embedder calls it`` () =
    let wat = transpileWatWith { WasmOptions.Default with ExportStart = true } (normalized "println(\"hi\")\n")
    Assert.Contains($"""(export "{CheckedExports.start}" (func """, wat)
    Assert.DoesNotContain("(start ", wat)
    let input = Path.GetTempFileName()
    try
        use output = new MemoryStream()
        use error = new MemoryStream()
        let ran = Nanyx.Runtime.WasmRunner.runReading (Nanyx.Runtime.Redirected(input, output, error, [])) [ "main" ] [] CheckedExports.start [||] wat
        Assert.True(Result.isOk ran, $"%A{ran}")
        Assert.Equal("hi\n", Text.Encoding.UTF8.GetString(output.ToArray()))
    finally
        File.Delete input

[<Fact>]
let ``A module that gives dbg to the embedder imports nanyx:debug's dbg alone, with no probes`` () =
    let wat = transpileWatWith { WasmOptions.Default with DbgToEmbedder = true } (normalized "dbg(1)\nprintln(2)\n")
    Assert.Contains("""(import "nanyx:debug" "dbg" """, wat)
    for probeImport in [ "enabled"; "probe"; "local" ] do
        Assert.DoesNotContain($"""(import "nanyx:debug" "{probeImport}" """, wat)
    // What the embedder leaves to the program it writes itself.
    Assert.Contains("call $dbg_str", wat)

[<Fact>]
let ``A module that gives dbg to the embedder imports nothing for it when it has no dbg`` () =
    let wat = transpileWatWith { WasmOptions.Default with DbgToEmbedder = true } (normalized "println(2)\n")
    Assert.DoesNotContain("nanyx:debug", wat)

/// The text of the core module `nanyx build --core --wat` writes of a program under a host, `acme.page.host`, whose
/// manifest's declaration ends with `declared` (#3679).
let private builtUnderHostDeclaring (declared: string) =
    use host = new TempDirectory()
    let hostManifest =
        $"""(package = (name = "acme.page.host", version = "0.1.0", host = (root = "page.host"{declared})))"""
    File.WriteAllText(Path.Combine(host.Path, "acme.page.host.nyxp"), hostManifest + "\n")
    let root =
        """export module page.host

import nanyx/host

@extern("acme:page", "show")
def show: [HostRuntime] Int32 -> ()

export def run: [HostRuntime] (() -> int) -> () = { entry ->
  match int.toInt32(entry())
    | #some(n) -> show(n)
    | _ -> ()
}
"""
    File.WriteAllText(Path.Combine(host.Path, "page.host.nyx"), root.ReplaceLineEndings "\n")
    use app = new TempDirectory()
    Directory.CreateDirectory(Path.Combine(app.Path, "src")) |> ignore
    let hostPath = host.Path.Replace("\\", "/")
    let manifest =
        $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), host = (package = "acme.page.host", from = #path("{hostPath}")))"""
    File.WriteAllText(Path.Combine(app.Path, "app.nyxp"), manifest + "\n")
    File.WriteAllText(Path.Combine(app.Path, "src", "main.nyx"), "module main\n\n@entry\ndef main = { -> 1 }\n")
    let built = nanyxIn app.Path [ "build"; "--core"; "--wat" ]
    Assert.True(0 = built.ExitCode, built.StandardOutput + built.StandardError)
    File.ReadAllText(Path.Combine(app.Path, "out", "app.wat"))

[<Fact>]
let ``A host whose manifest says start = #exported has its programs built with their start exported`` () =
    let wat = builtUnderHostDeclaring ", start = #exported"
    Assert.Contains($"""(export "{CheckedExports.start}" (func """, wat)
    Assert.DoesNotContain("(start ", wat)

[<Fact>]
let ``A host whose manifest doesn't say when the start runs has its programs run it when instantiated`` () =
    for declared in [ ""; ", start = #onInstantiate" ] do
        let wat = builtUnderHostDeclaring declared
        Assert.Contains("(start ", wat)
        Assert.DoesNotContain($"""(export "{CheckedExports.start}" """, wat)
