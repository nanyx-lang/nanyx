/// A build that puts its linters' runs off (`Linters.puttingOff`), as `nanyx test --watch` does to show its tests'
/// results before the linters have run.
module Nanyx.Compiler.Tests.Features.Linters.LintsPutOff

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private manifest =
    $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), {consoleHostEntry})"""

let private files =
    [ "app.nyxp", manifest
      "src/shared.nyx", "\nmodule shared\n\nexport def twice: int -> int = { n -> n * 2 }\n"
      "src/a.nyx", "\nmodule a\n\nimport shared\n\nexport def run: int -> int = { n -> twice(n) }\n"
      "src/lone.nyx", "\nmodule lone\n\nexport def one: int = 1\n" ]

/// A linter that reports every def, at `severity`, and the files it has run over.
let private everyDef (severity: Severity) =
    let linted = System.Collections.Concurrent.ConcurrentQueue<string>()
    let rule = { Id = "everyDef"; Title = "Every def"; DefaultSeverity = severity; Unnecessary = false; Description = "" }
    let linter =
        { Name = "test"
          Package = "test.lint"
          Rules = [ rule ]
          Lint =
            fun model ->
                linted.Enqueue(System.IO.Path.GetFileName model.File)
                model.Syntax
                |> List.choose (fun item ->
                    match item.Kind with
                    | Parser.Program.Def _ -> Some { Rule = "everyDef"; Span = item.Span; Message = "a def"; Related = []; Fixes = []; Subject = None }
                    | _ -> None) }
    { Linters = [ linter ]; Severities = Map.empty }, linted

let private found (package: TempPackage) (options: LinterOptions) =
    match Package.findIn (SeededPackages.user ()) package.Root with
    | Result.Ok found -> { found with Linters = options }
    | Result.Error errors -> failwith (String.concat "\n" errors)

let private codes (diagnostics: Diagnostic list) = diagnostics |> List.map _.Code

[<Fact>]
let ``A build that puts its linters off runs none of them, and their runs give later what the build would have reported`` () =
    use package = new TempPackage(files |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    let options, linted = everyDef Severity.Warning
    let build, later = Linters.puttingOff (fun () -> Package.build (found package options))
    Assert.Empty build.Diagnostics
    Assert.Empty linted
    Assert.Equal<string list>([ "test/everyDef"; "test/everyDef"; "test/everyDef" ], codes (later ()))
    Assert.Equal<string list>([ "a.nyx"; "lone.nyx"; "shared.nyx" ], linted |> Seq.sort |> List.ofSeq)

[<Fact>]
let ``A rule set as an error doesn't stop a build that puts its linters off, and is an error later`` () =
    use package = new TempPackage(files |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    let options, _ = everyDef Severity.Error
    let build, later = Linters.puttingOff (fun () -> Package.build (found package options))
    Assert.Empty build.Diagnostics
    Assert.All(build.Results, fun (_, result) -> Assert.True result.Typed.IsSome)
    let reports = later ()
    Assert.Equal(3, reports.Length)
    Assert.All(reports, fun report -> Assert.True(Diagnostics.isError report))

[<Fact>]
let ``A later build that puts its linters off is given the runs of the files it didn't compile again, which run no linter twice`` () =
    use package = new TempPackage(files |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n"))
    let options, linted = everyDef Severity.Warning
    let lintedBy () =
        linted.Clear()
        let build, later = Linters.puttingOff (fun () -> Package.build (found package options))
        Assert.Empty build.Diagnostics
        Assert.Equal<string list>([ "test/everyDef"; "test/everyDef"; "test/everyDef" ], codes (later ()))
        linted |> Seq.sort |> List.ofSeq
    Assert.Equal<string list>([ "a.nyx"; "lone.nyx"; "shared.nyx" ], lintedBy ())
    Assert.Equal<string list>([], lintedBy ())
    System.IO.File.AppendAllText(package.Path "src/shared.nyx", "\n-- edited\n")
    Assert.Equal<string list>([ "a.nyx"; "shared.nyx" ], lintedBy ())
    // A build that runs its linters as it compiles reports them itself, though the one before it put them off.
    let now = Package.build (found package options)
    Assert.Equal<string list>([ "test/everyDef"; "test/everyDef"; "test/everyDef" ], codes now.Diagnostics)
