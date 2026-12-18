module TranspilerWasmTests.Features.Commands.Help

open System.Text.RegularExpressions
open Xunit
open TranspilerWasmTestHelpers

/// The commands `nanyx --help` lists, in its order. Consolo lists them in the order the compiler reads their methods,
/// which the CLI's project sets, so that moving a command's method to another file doesn't reorder the help.
let private commandsInHelpOrder =
    [ "compile-times"
      "migrate"
      "pull"
      "pack"
      "bump"
      "api-check"
      "install"
      "parse"
      "check"
      "manifest"
      "new"
      "wasm"
      "run"
      "build"
      "--version"
      "hello"
      "format"
      "stdlib-docs"
      "search"
      "lsp"
      "server"
      "publish"
      "unlist"
      "test"
      "traces" ]

[<Fact>]
let ``Help - lists the commands in the order the CLI's project sets`` () =
    let outcome = nanyxProcess [ "--help" ]
    Assert.Equal(0, outcome.ExitCode)
    // A command's line is its name and usage, then, after two spaces or more, what it does; a line that goes on with
    // what a command does has no such gap.
    let listed =
        normalizeOutput outcome.StandardOutput
        |> _.Split('\n')
        |> Array.choose (fun line ->
            let command = Regex.Match(line, @"^    (\S+)(?: \S+)* {2,}\S")
            if command.Success then Some command.Groups[1].Value else None)
        |> List.ofArray
    Assert.Equal<string list>(commandsInHelpOrder, listed)
