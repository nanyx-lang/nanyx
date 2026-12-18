/// A host's runner: the directory of files that run a program built for it, which its manifest names with `runner`, is
/// packed with it, and `nanyx build` writes beside the module (#3680).
module TranspilerWasmTests.Features.Hosts.HostRunner

open System.IO
open System.IO.Compression
open Xunit
open NyxCompiler
open TranspilerWasmTestHelpers

/// A host, acme.page.host, in `page.host` in `directory`, whose manifest's `host` ends with `declaration`, and whose
/// runner directory holds a page, a script in a folder of its own, and an icon that isn't text.
let private writeHost (directory: TempDirectory) (declaration: string) =
    directory.Write
        "page.host/page.host.nyxp"
        $"""(package = (name = "acme.page.host", version = "0.1.0", host = (root = "page.host"{declaration})))
"""
    directory.Write
        "page.host/page.host.nyx"
        """export module page.host

import nanyx/host

export def run: [HostRuntime] (() -> a) -> () = { entry -> ignore(entry()) }
"""
    directory.Write "page.host/runner/js/page.js" "console.log(\"page\");\n"
    // With a CRLF line ending, which `Write` would make LF.
    File.WriteAllText(Path.Combine(directory.Path, "page.host", "runner", "index.html"), "<script type=\"module\" src=\"js/page.js\"></script>\r\n")
    File.WriteAllBytes(Path.Combine(directory.Path, "page.host", "runner", "icon.ico"), [| 0uy; 0xFFuy; 0xFEuy; 1uy |])

/// An app in `app` in `directory` whose manifest's `host` is `host`.
let private writeApp (directory: TempDirectory) (host: string) =
    directory.Write "app/app.nyxp" $"(package = (name = \"app\", version = \"0.1.0\"), host = {host})\n"
    directory.Write "app/main.nyx" "module main\n\n@entry\ndef main = { -> 42 }\n"

/// The files in `directory`, each at its path in it with `/` between its parts, in order.
let private filesIn (directory: string) =
    Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
    |> Array.map (fun file -> Path.GetRelativePath(directory, file).Replace('\\', '/'))
    |> Array.sort
    |> List.ofArray

[<Fact>]
let ``nanyx build writes the host's runner beside the module`` () =
    use directory = new TempDirectory()
    writeHost directory ", runner = \"runner\""
    writeApp directory """(package = "acme.page.host", from = #path("../page.host"))"""
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build" ]
    Assert.Equal("", built.StandardError)
    Assert.Equal(0, built.ExitCode)
    let out = Path.Combine(directory.Path, "app", "out")
    Assert.Equal<string list>([ "app.wasm"; "icon.ico"; "index.html"; "js/page.js"; "program.json" ], filesIn out)
    Assert.Equal("console.log(\"page\");\n", File.ReadAllText(Path.Combine(out, "js", "page.js")))
    Assert.Equal<byte array>([| 0uy; 0xFFuy; 0xFEuy; 1uy |], File.ReadAllBytes(Path.Combine(out, "icon.ico")))
    // The runner is the same whatever the program is called, so the build names the module for it.
    Assert.Equal("""{"module":"app.wasm","settings":{}}""" + "\n", File.ReadAllText(Path.Combine(out, "program.json")))

[<Fact>]
let ``With --out, the runner is written beside the module where it goes`` () =
    use directory = new TempDirectory()
    writeHost directory ", runner = \"runner\""
    writeApp directory """(package = "acme.page.host", from = #path("../page.host"))"""
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build"; "--out"; "site/web.wasm" ]
    Assert.Equal(0, built.ExitCode)
    let site = Path.Combine(directory.Path, "app", "site")
    Assert.Equal<string list>([ "icon.ico"; "index.html"; "js/page.js"; "program.json"; "web.wasm" ], filesIn site)
    Assert.Equal("""{"module":"web.wasm","settings":{}}""" + "\n", File.ReadAllText(Path.Combine(site, "program.json")))

[<Fact>]
let ``A host without a runner has only the module written`` () =
    use directory = new TempDirectory()
    writeHost directory ""
    writeApp directory """(package = "acme.page.host", from = #path("../page.host"))"""
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build" ]
    Assert.Equal(0, built.ExitCode)
    Assert.Equal<string list>([ "app.wasm" ], filesIn (Path.Combine(directory.Path, "app", "out")))

[<Fact>]
let ``program.json gives the runner the host's settings, as the app gives them or by default (#3775)`` () =
    use directory = new TempDirectory()
    writeHost directory """, runner = "runner", settings = (title = "", sizes = [1, 2], dark = false)"""
    writeApp directory """(package = "acme.page.host", from = #path("../page.host"), settings = (title = "Shop", dark = true))"""
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build" ]
    Assert.Equal("", built.StandardError)
    let out = Path.Combine(directory.Path, "app", "out")
    Assert.Equal(
        """{"module":"app.wasm","settings":{"title":"Shop","sizes":[1,2],"dark":true}}""" + "\n",
        File.ReadAllText(Path.Combine(out, "program.json")))

[<Fact>]
let ``nanyx build writes the package's static files beside the page, over the runner's (#3775)`` () =
    use directory = new TempDirectory()
    writeHost directory ", runner = \"runner\""
    writeApp directory """(package = "acme.page.host", from = #path("../page.host"))"""
    directory.Write "app/static/style.css" "body { margin: 0; }\n"
    directory.Write "app/static/fonts/face.txt" "a font\n"
    directory.Write "app/static/index.html" "<p>The app's own page</p>\n"
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build" ]
    Assert.Equal("", built.StandardError)
    Assert.Equal(0, built.ExitCode)
    let out = Path.Combine(directory.Path, "app", "out")
    Assert.Equal<string list>(
        [ "app.wasm"; "fonts/face.txt"; "icon.ico"; "index.html"; "js/page.js"; "program.json"; "style.css" ],
        filesIn out)
    Assert.Equal("body { margin: 0; }\n", File.ReadAllText(Path.Combine(out, "style.css")))
    Assert.Equal("<p>The app's own page</p>\n", File.ReadAllText(Path.Combine(out, "index.html")))

[<Fact>]
let ``Static files are copied while another process writes one (#3795)`` () =
    use directory = new TempDirectory()
    directory.Write "app/static/style.css" "body { margin: 0; }\n"
    let out = Path.Combine(directory.Path, "out")
    // An editor saving the file holds it open to write, letting others read it, as File.Copy's read wouldn't.
    use writer = new FileStream(Path.Combine(directory.Path, "app", "static", "style.css"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite)
    let written = HostPackages.writeStatic (Path.Combine(directory.Path, "app")) out
    Assert.Equal<string list>([ Path.Combine(out, "style.css") ], written)
    Assert.Equal("body { margin: 0; }\n", File.ReadAllText(Path.Combine(out, "style.css")))
[<Fact>]
let ``A host without a runner has no static files written (#3775)`` () =
    use directory = new TempDirectory()
    writeHost directory ""
    writeApp directory """(package = "acme.page.host", from = #path("../page.host"))"""
    directory.Write "app/static/style.css" "body { margin: 0; }\n"
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build" ]
    Assert.Equal(0, built.ExitCode)
    Assert.Equal<string list>([ "app.wasm" ], filesIn (Path.Combine(directory.Path, "app", "out")))
[<Fact>]
let ``A host's runner is packed with it, and written from the copy the app's build resolves`` () =
    use directory = new TempDirectory()
    let store = storeIn directory
    writeHost directory ", runner = \"runner\""
    publishToIndex store (Path.Combine(directory.Path, "page.host")) [] "" |> ignore
    use zip = ZipFile.OpenRead(Path.Combine(store.Index, "artifacts", "acme.page.host-0.1.0.nyxpkg"))
    Assert.Equal<string list>(
        [ "api.json"; "page.host.nyx"; "page.host.nyxp"; "runner/icon.ico"; "runner/index.html"; "runner/js/page.js" ],
        zip.Entries |> Seq.map _.FullName |> List.ofSeq)
    // The runner is packed as the sources are, with LF line endings, but for a file that isn't text, which is kept as it is.
    use page = new StreamReader(zip.GetEntry("runner/index.html").Open())
    Assert.Equal("<script type=\"module\" src=\"js/page.js\"></script>\n", page.ReadToEnd())
    writeApp directory """(package = "acme.page.host", from = #version("0.1.0"))"""
    let app = Path.Combine(directory.Path, "app")
    Assert.Equal(0, (nanyxInStore store app [ "pull" ]).ExitCode)
    // The host's own directory is gone, so the runner can only come from the copy in the cache.
    Directory.Delete(Path.Combine(directory.Path, "page.host"), true)
    let built = nanyxInStore store app [ "build" ]
    Assert.Equal("", built.StandardError)
    Assert.Equal(0, built.ExitCode)
    let out = Path.Combine(app, "out")
    Assert.Equal<string list>([ "app.wasm"; "icon.ico"; "index.html"; "js/page.js"; "program.json" ], filesIn out)
    Assert.Equal<byte array>([| 0uy; 0xFFuy; 0xFEuy; 1uy |], File.ReadAllBytes(Path.Combine(out, "icon.ico")))

[<Fact>]
let ``A runner that isn't a directory in the package is an error at it`` () =
    use directory = new TempDirectory()
    writeHost directory ", runner = \"web\""
    writeApp directory """(package = "acme.page.host", from = #path("../page.host"))"""
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build" ]
    Assert.Contains(
        "page.host.nyxp:1:94: error NYX0023: The host's runner, \"web\", isn't a directory in its package: make it, or leave out `runner`",
        built.StandardError.ReplaceLineEndings "\n")
    Assert.Equal(1, built.ExitCode)

[<Theory>]
[<InlineData("..")>]
[<InlineData("../app")>]
[<InlineData(".")>]
let ``A runner outside the package, or the package's whole directory, is an error at it`` (runner: string) =
    use directory = new TempDirectory()
    writeHost directory $", runner = \"{runner}\""
    writeApp directory """(package = "acme.page.host", from = #path("../page.host"))"""
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build" ]
    Assert.Contains(
        $"error NYX0023: A host's `runner` must be a directory in its package, relative to its manifest, as `\"runner\"`, since it is packed with the package, not \"{runner}\"",
        built.StandardError)
    Assert.Equal(1, built.ExitCode)
