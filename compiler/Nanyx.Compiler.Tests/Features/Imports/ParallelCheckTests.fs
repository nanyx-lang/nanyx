module Nanyx.Compiler.Tests.Features.ParallelChecks

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private manifest =
    $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""

/// A module `name` that imports each of `imports` and exports `value`, the sum of theirs and one.
let private summing (name: string) (imports: string list) =
    let importLines = imports |> List.map (fun import -> $"import {import} as {import}") |> String.concat "\n"
    let sum = imports |> List.map (fun import -> $"{import}.value + ") |> String.concat ""
    $"module {name}\n\n{importLines}\n\nexport def value: int = {sum}1\n"

/// The package in `directory` of `package`, found as `nanyx build` finds it.
let private found (package: TempPackage) (directory: string) =
    match Package.findIn (SeededPackages.user ()) (package.Path directory) with
    | Result.Ok found -> found
    | Result.Error errors -> failwith (String.concat "\n" errors)

/// A listener that keeps the name of each of the package's own files whose check it is told has started.
let private checksOf (checks: System.Collections.Concurrent.ConcurrentQueue<string>) =
    { new CompileListener with
        member _.FileStarted _ = ()
        member _.ModuleStarted key = if key.EndsWith ".nyx" && key.Contains "src" then checks.Enqueue(System.IO.Path.GetFileName key)
        member _.ModuleFinished(_, _) = ()
        member _.ModuleReused _ = () }

[<Fact>]
let ``A build checks each file once, though a file waits for the files it imports and they are checked several at once`` () =
    // A diamond over a chain: `top` needs `left` and `right`, which need `base`, and `deep` needs `top`; the leaves
    // need nothing, and are checked while the others wait.
    let files =
        [ "app.nyxp", manifest
          "src/base.nyx", summing "base" []
          "src/left.nyx", summing "left" [ "base" ]
          "src/right.nyx", summing "right" [ "base" ]
          "src/top.nyx", summing "top" [ "left"; "right" ]
          "src/deep.nyx", summing "deep" [ "top"; "base" ] ]
        @ [ for leaf in 1 .. 6 -> $"src/leaf{leaf}.nyx", summing $"leaf{leaf}" [] ]
    use package = new TempPackage(files)
    let checks = System.Collections.Concurrent.ConcurrentQueue<string>()
    let build = Package.buildReporting (checksOf checks) (found package ".")
    Assert.Empty build.Diagnostics
    let expected = files |> List.tail |> List.map (fst >> System.IO.Path.GetFileName) |> List.sort
    Assert.Equal<string list>(expected, checks |> Seq.sort |> List.ofSeq)
    // Each importer has the one check of `base`: a second would number its symbols afresh.
    let baseValues (result: CompileResult) =
        result.Typed.Value.Symbols
        |> Map.values
        |> Seq.filter (fun symbol -> symbol.Name = "value" && symbol.Declaration.File.EndsWith "base.nyx")
        |> Seq.map _.Id
        |> Set.ofSeq
    Assert.Equal(1, (build.Results |> List.map (snd >> baseValues) |> Set.unionMany).Count)

[<Fact>]
let ``A build reports an import cycle among files it would have checked ahead`` () =
    let files =
        [ "app.nyxp", manifest
          "src/a.nyx", summing "a" [ "b" ]
          "src/b.nyx", summing "b" [ "a" ]
          "src/c.nyx", summing "c" []
          "src/d.nyx", summing "d" [ "c" ] ]
    use package = new TempPackage(files)
    let build = Package.build (found package ".")
    Assert.Contains(build.Diagnostics, fun diagnostic -> diagnostic.Code = DiagnosticCodes.ImportCycle.Code)
    Assert.All(build.Diagnostics, fun diagnostic -> Assert.Equal(DiagnosticCodes.ImportCycle.Code, diagnostic.Code))

[<Fact>]
let ``A build reports a file's type error once, at the file, though other files are checked beside it`` () =
    let files =
        [ "app.nyxp", manifest
          "src/a.nyx", summing "a" []
          "src/b.nyx", "module b\n\nexport def value: int = \"one\"\n"
          "src/c.nyx", summing "c" [ "a" ]
          "src/d.nyx", summing "d" [ "c" ] ]
    use package = new TempPackage(files)
    let build = Package.build (found package ".")
    let mismatch = Assert.Single(build.Diagnostics |> List.filter (fun diagnostic -> diagnostic.Code = DiagnosticCodes.TypeMismatch.Code))
    Assert.EndsWith("b.nyx", mismatch.Span.Value.File)

[<Fact>]
let ``A build checks a dependency's module once, where some of its files import it and the rest are checked ahead`` () =
    // A file that imports another package's module is left to the build, since two files may need that module at
    // once; the rest are checked ahead.
    let utilManifest = """(package = (name = "acme.util", version = "0.1.0"))"""
    let appManifest =
        $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry}, dependencies = [(package = "acme.util", from = #path("../util"))])"""
    let importer (name: string) =
        $"module {name}\n\nimport acme.util/numbers\n\nexport def run: int -> int = {{ n -> twice(n) }}\n"
    let files =
        [ "util/util.nyxp", utilManifest
          "util/numbers.nyx", "export module numbers\n\nexport def twice: int -> int = { n -> n * 2 }\n"
          "app/app.nyxp", appManifest
          "app/src/a.nyx", importer "a"
          "app/src/b.nyx", importer "b"
          "app/src/c.nyx", summing "c" []
          "app/src/d.nyx", summing "d" [ "c" ]
          "app/src/e.nyx", "module e\n\nimport a\nimport d as d\n\nexport def both: int = run(d.value)\n" ]
    use package = new TempPackage(files)
    let build = Package.build (found package "app")
    Assert.Empty build.Diagnostics
    let twiceSymbols (result: CompileResult) =
        result.Typed.Value.Symbols
        |> Map.values
        |> Seq.filter (fun symbol -> symbol.Name = "twice" && symbol.Declaration.File.EndsWith "numbers.nyx")
        |> Seq.map _.Id
        |> Set.ofSeq
    Assert.Equal(1, (build.Results |> List.map (snd >> twiceSymbols) |> Set.unionMany).Count)
