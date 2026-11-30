/// Each test's run kept as a trace (#3311, see `TraceStore`): `nanyx test` records a test's calls, as a recording holds
/// them, and keeps them under the test's def, unless `--no-traces` says not to or the run is CI's.
module TranspilerWasmTests.Features.Tests.TestTraces

open System.IO
open Xunit
open Nanyx.Runtime.Recording
open TranspilerWasmTestHelpers

/// A script with a test that reads the environment, through its real `Env`, and one that has no effects.
let private checks =
    "@test(#io)\ndef `reads the greeting` = {\n  assert(variable(\"GREETING\") == #some(\"hello\"))\n}\n\n@test\ndef `adds up` = {\n  assert(1 + 1 == 2)\n}\n"

/// The calls of `trace`, by their imports' names.
let private callsOf (trace: Trace) =
    let names = trace.Entries |> List.choose (function ImportName(id, _, name) -> Some(id, name) | _ -> None) |> Map.ofList
    trace.Entries |> List.choose (function CallMade call -> Some names.[call.Import] | _ -> None)

[<Fact>]
let ``nanyx test keeps a trace of each test's run, with the calls it made`` () =
    use directory = new TempDirectory()
    directory.Write "checks.nyx" checks
    let outcome = nanyxInWithVariables directory.Path [ "GREETING", "hello" ] [ "test"; "checks.nyx" ]
    Assert.Equal(0, outcome.ExitCode)
    let stored = TraceStore.list directory.Path None
    Assert.Equal<string list>([ "adds up"; "reads the greeting" ], stored |> List.map _.Header.Function.Name |> List.sort)
    let traceOf name = stored |> List.find (fun trace -> trace.Header.Function.Name = name)
    let reads = traceOf "reads the greeting"
    Assert.Equal({ Module = "checks"; Name = "reads the greeting" }, reads.Header.Function)
    Assert.Equal(Test "checks.`reads the greeting`", reads.Header.Start)
    match TraceFile.read (File.ReadAllBytes reads.Path) with
    | Ok trace ->
        Assert.Contains("environ_get", callsOf trace)
        Assert.Equal(Ended 0, List.last trace.Entries)
    | Error error -> failwith $"%A{error}"
    // A test with no effects made no calls: its trace says which test it is, and how it ended.
    match TraceFile.read (File.ReadAllBytes (traceOf "adds up").Path) with
    | Ok trace -> Assert.Equal<string list>([], callsOf trace)
    | Error error -> failwith $"%A{error}"
    // Each run keeps another.
    nanyxInWithVariables directory.Path [ "GREETING", "hello" ] [ "test"; "checks.nyx" ] |> ignore
    Assert.Equal(4, (TraceStore.list directory.Path None).Length)

[<Fact>]
let ``nanyx test of one file of a package keeps its traces under the package's root, not beside the file (#3397)`` () =
    use directory = new TempDirectory()
    directory.Write "checks.nyxp" $"""(
  package = (name = "checks", version = "0.1.0", sources = ["src/**/*.nyx"])
  {consoleHostEntry}
)
"""
    directory.Write "src/main.nyx" """module main

@entry
def main = {
  print("hi")
}
"""
    directory.Write "src/checks.nyx" ("module checks\n\n" + checks)
    let outcome = nanyxInWithVariables directory.Path [ "GREETING", "hello" ] [ "test"; Path.Combine("src", "checks.nyx") ]
    Assert.True((outcome.ExitCode = 0), outcome.StandardError + outcome.StandardOutput)
    Assert.Equal<string list>([ "adds up"; "reads the greeting" ], TraceStore.list directory.Path None |> List.map _.Header.Function.Name |> List.sort)
    Assert.False(Directory.Exists(TraceStore.directoryIn (Path.Combine(directory.Path, "src"))))

[<Fact>]
let ``nanyx test keeps no traces with --no-traces, or when the CI variable is true`` () =
    use directory = new TempDirectory()
    directory.Write "checks.nyx" checks
    Assert.Equal(0, (nanyxInWithVariables directory.Path [ "GREETING", "hello" ] [ "test"; "--no-traces"; "checks.nyx" ]).ExitCode)
    Assert.Equal(0, (nanyxInWithVariables directory.Path [ "GREETING", "hello"; "CI", "true" ] [ "test"; "checks.nyx" ]).ExitCode)
    Assert.False(Directory.Exists(TraceStore.directoryIn directory.Path))
