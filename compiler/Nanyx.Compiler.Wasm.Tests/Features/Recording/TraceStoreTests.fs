/// Traces (#3199): a call of a function kept in a project's `.nanyx/traces`, its file a header and a recording of the
/// call, the newest 20 of each function kept beside those pinned, and `nanyx traces` to list, pin and unpin them.
module TranspilerWasmTests.Features.Recording.TraceStore

open System
open System.IO
open Xunit
open Nanyx.Runtime.Recording
open TranspilerWasmTestHelpers

let private measure = { Module = "shapes"; Name = "measure" }

let private headerAt (traced: TracedFunction) (start: TraceStart) (minute: int) =
    { Function = traced
      Start = start
      MadeAt = DateTimeOffset(2026, 11, 28, 12, minute, 0, TimeSpan.Zero)
      CompilerVersion = "test" }

let private call =
    CallMade
        { Strand = 0
          Import = 0
          Step = 3L
          Arguments = [ 1L; 1024L ]
          Inputs = [ "hello"B ]
          Results = [ 0L ]
          Outputs = [ 2048, [| 7uy; 8uy |] ] }

[<Fact>]
let ``A trace's file reads back as the header and the calls it was written with`` () =
    for start in [ Test "geometry.`adds points`"; Request("GET", "/shapes?side=2") ] do
        let header = headerAt { Module = "app.shapes"; Name = "adds points" } start 5
        let entries = [ ImportName(0, "wasi_snapshot_preview1", "random_get"); call; Ended 0 ]
        use stream = new MemoryStream()
        TraceFile.write stream header entries
        match TraceFile.read (stream.ToArray()) with
        | Ok trace ->
            Assert.Equal(header, trace.Header)
            Assert.Equal<Entry list>(entries, trace.Entries)
        | Error error -> failwith $"%A{error}"
    Assert.Equal(Error NotATrace, TraceFile.read "NYXREC"B |> Result.map _.Header)

[<Fact>]
let ``The store keeps the newest 20 traces of a function, and every pinned one, out of git`` () =
    use directory = new TempDirectory()
    let first = TraceStore.save directory.Path (headerAt measure (Test "first") 0) [ call ]
    let pinned = TraceStore.pin first
    let paths = [ for minute in 1..25 -> TraceStore.save directory.Path (headerAt measure (Test $"run {minute}") minute) [ call ] ]
    let kept = TraceStore.list directory.Path (Some measure)
    // The pinned first one, and the newest 20 of the rest, oldest first.
    Assert.Equal<string list>(pinned :: (paths |> List.skip 5), kept |> List.map _.Path |> List.sortBy (fun path -> Path.GetFileName path))
    Assert.True((kept |> List.find (fun trace -> trace.Path = pinned)).Pinned)
    Assert.All(paths |> List.take 5, fun path -> Assert.False(File.Exists path))
    // Unpinned, it is the oldest, so it is pruned.
    Assert.Equal(None, TraceStore.unpin pinned)
    Assert.Equal(20, (TraceStore.list directory.Path (Some measure)).Length)
    Assert.Equal("*", File.ReadAllLines(Path.Combine(TraceStore.directoryIn directory.Path, ".gitignore")) |> Array.last)

[<Fact>]
let ``A function's directory is named from its module and def, whatever characters they have`` () =
    use directory = new TempDirectory()
    let odd = { Module = "app.shapes"; Name = "a/b: \"c\"" }
    let path = TraceStore.save directory.Path (headerAt odd (Test "odd") 0) [ call ]
    Assert.Equal(TraceStore.functionDirectory directory.Path odd, Path.GetDirectoryName path)
    Assert.Equal(odd, (TraceStore.list directory.Path None |> List.exactlyOne).Header.Function)

[<Fact>]
let ``nanyx traces lists a project's traces by function, and pins and unpins one`` () =
    use directory = new TempDirectory()
    directory.Write "app.nyxp" $"(package = (name = \"app\", version = \"0.1.0\", sources = [\"src/**/*.nyx\"]), dependencies = [], {consoleHostEntry})"
    let other = { Module = "geometry"; Name = "adds points" }
    let saved = TraceStore.save directory.Path (headerAt measure (Request("GET", "/area")) 1) [ call ]
    TraceStore.save directory.Path (headerAt other (Test "geometry.`adds points`") 2) [ call ] |> ignore
    let listed = nanyxIn directory.Path [ "traces"; "list" ]
    Assert.Equal(0, listed.ExitCode)
    Assert.Contains("geometry.`adds points`\n", listed.StandardOutput.ReplaceLineEndings "\n")
    Assert.Contains("shapes.measure\n", listed.StandardOutput.ReplaceLineEndings "\n")
    Assert.Contains("GET /area", listed.StandardOutput)
    let one = nanyxIn directory.Path [ "traces"; "list"; "shapes.measure" ]
    Assert.DoesNotContain("adds points", one.StandardOutput)
    let pinned = nanyxIn directory.Path [ "traces"; "pin"; saved ]
    Assert.Equal(0, pinned.ExitCode)
    Assert.Contains("(pinned)", (nanyxIn directory.Path [ "traces"; "list"; "shapes.measure" ]).StandardOutput)
    let pinnedPath = saved.Replace(TraceFile.extension, ".pinned" + TraceFile.extension)
    Assert.Equal(0, (nanyxIn directory.Path [ "traces"; "unpin"; pinnedPath ]).ExitCode)
    Assert.True(File.Exists saved)
    Assert.Equal(1, (nanyxIn directory.Path [ "traces"; "list"; "shapes.nothing" ]).ExitCode)
    Assert.Equal(1, (nanyxIn directory.Path [ "traces"; "pin"; Path.Combine(directory.Path, "app.nyxp") ]).ExitCode)
    Assert.Equal(2, (nanyxIn directory.Path [ "traces"; "prune" ]).ExitCode)

[<Fact>]
let ``nanyx traces list --format json writes a trace a line, for an editor`` () =
    use directory = new TempDirectory()
    let saved = TraceStore.save directory.Path (headerAt measure (Request("GET", "/area")) 1) [ call ]
    let pinned = TraceStore.pin (TraceStore.save directory.Path (headerAt { Module = "geometry"; Name = "adds points" } (Test "geometry.`adds points`") 2) [ call ])
    let lines = (nanyxIn directory.Path [ "traces"; "list"; "--format"; "json" ]).StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
    let parsed = lines |> Array.map (fun line -> Text.Json.JsonDocument.Parse(line).RootElement)
    let byPath (path: string) = parsed |> Array.find (fun trace -> trace.GetProperty("path").GetString() = path)
    let request = byPath saved
    Assert.Equal("shapes.measure", request.GetProperty("function").GetString())
    Assert.Equal("request", request.GetProperty("start").GetProperty("kind").GetString())
    Assert.Equal("/area", request.GetProperty("start").GetProperty("path").GetString())
    Assert.False(request.GetProperty("pinned").GetBoolean())
    let test = byPath pinned
    Assert.Equal("geometry.`adds points`", test.GetProperty("function").GetString())
    Assert.Equal("adds points", test.GetProperty("name").GetString())
    Assert.Equal("geometry.`adds points`", test.GetProperty("start").GetProperty("name").GetString())
    Assert.True(test.GetProperty("pinned").GetBoolean())

[<Fact>]
let ``The nanyx command line takes traces' options as the editor gives them, after the action (#3402)`` () =
    use directory = new TempDirectory()
    let saved = TraceStore.save directory.Path (headerAt measure (Request("GET", "/area")) 1) [ call ]
    let listed = nanyxProcessIn directory.Path [ "traces"; "list"; "--format"; "json" ]
    Assert.True((listed.ExitCode = 0), listed.StandardError)
    Assert.Equal(saved, Text.Json.JsonDocument.Parse(listed.StandardOutput.Trim()).RootElement.GetProperty("path").GetString())
    // The directory has no program to answer the request: that the replay says so shows its options were read.
    for options in [ [ "--format"; "json" ]; [ "--dbg-to"; Path.Combine(directory.Path, "values.jsonl") ] ] do
        let replayed = nanyxProcessIn directory.Path ([ "traces"; "replay"; saved ] @ options)
        Assert.Equal(1, replayed.ExitCode)
        Assert.Contains("the program can't be built, so the request can't be replayed", replayed.StandardError)
    Assert.Equal(2, (nanyxProcessIn directory.Path [ "traces"; "list"; "--format"; "yaml" ]).ExitCode)
