module TranspilerWasmTests.Features.Commands.PhaseReport

open Xunit
open TranspilerWasmTestHelpers

// Each command runs in a process of its own: a command's phases are timed for the process.

/// The names of the phases the report in `errors` lists, in its order, and whether it has a report at all.
let private phasesIn (errors: string) =
    let lines = (normalizeOutput errors).Split('\n')
    match lines |> Array.tryFindIndex (fun line -> line.StartsWith "Time by phase, ") with
    | None -> None
    | Some heading ->
        lines
        |> Array.skip (heading + 1)
        |> Array.takeWhile (fun line -> line.StartsWith "  ")
        // A line is the phase's name, then its time after two spaces or more.
        |> Array.map (fun line -> line.Trim().Substring(0, line.Trim().LastIndexOf "  ").TrimEnd())
        |> List.ofArray
        |> Some

[<Fact>]
let ``Hello --timings - says how long each phase took, after the program's output`` () =
    let outcome = nanyxProcess [ "hello"; "--timings" ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.Equal("Hello, World!", normalizeOutput outcome.StandardOutput)
    let phases = phasesIn outcome.StandardError
    Assert.True(phases.IsSome, outcome.StandardError)
    for phase in [ "starting the compiler"; "loading the standard library"; "checking"; "generating WebAssembly"; "running" ] do
        Assert.Contains(phase, phases.Value)
    Assert.Matches(@"Time by phase, \d+\.\d\ds in all:", outcome.StandardError)
    // Under a phase, its steps, indented further: a check infers types, and the code generator lowers each definition.
    for step in [ "inferring types"; "lowering each definition" ] do
        Assert.Matches($@"\n    {step} +\d+\.\d\ds", normalizeOutput outcome.StandardError)

[<Fact>]
let ``Hello - without --timings says nothing of phases`` () =
    let outcome = nanyxProcess [ "hello" ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.Equal(None, phasesIn outcome.StandardError)

[<Fact>]
let ``Check --timings - lists the phases of a check, which generates and runs nothing`` () =
    use directory = new TempDirectory()
    directory.Write "one.nyx" "println(\"one\")\n"
    let outcome = nanyxProcessIn directory.Path [ "check"; "--no-server"; "--timings"; "one.nyx" ]
    Assert.Equal(0, outcome.ExitCode)
    let phases = phasesIn outcome.StandardError
    Assert.True(phases.IsSome, outcome.StandardError)
    Assert.Contains("checking", phases.Value)
    Assert.DoesNotContain("generating WebAssembly", phases.Value)
    Assert.DoesNotContain("running", phases.Value)
