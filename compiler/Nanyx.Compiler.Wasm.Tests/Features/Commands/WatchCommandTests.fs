module TranspilerWasmTests.Features.Commands.WatchCommand

open System
open System.IO
open System.Threading
open Xunit
open TranspilerWasmTestHelpers

/// When a change is made to a watched program: once the run before it has started, or once it has ended.
type private After =
    | Started
    | Ended

/// Runs `nanyx <arguments>` with `--watch` in `directory`, and for each run in turn, but the last, makes the change
/// `changes` gives for it, once the run has started or ended as it says; once the run after the last change has ended,
/// stops the watch. What it wrote.
let rec private watching (directory: string) (arguments: string list) (changes: (After * (unit -> unit)) list) =
    let inputFile = Path.Combine(directory, "input.txt")
    if not (File.Exists inputFile) then File.WriteAllText(inputFile, "")
    watchingReading directory inputFile arguments changes

/// `watching`, each run reading the file `inputFile` as its standard input, as it is when the run reads it.
and private watchingReading (directory: string) (inputFile: string) (arguments: string list) (changes: (After * (unit -> unit)) list) =
    use stop = new CancellationTokenSource()
    use started = new SemaphoreSlim(0)
    use ended = new SemaphoreSlim(0)
    let watch =
        Tasks.Task.Run(fun () -> nanyxWatchingReading stop.Token directory inputFile arguments (fun _ hasEnded -> (if hasEnded then ended else started).Release() |> ignore))
    // Each run is waited for, not timed: the limit is there only so that a watch that never runs again fails the test.
    let wait (signal: SemaphoreSlim) = Assert.True(signal.Wait(TimeSpan.FromMinutes 2.0), "The watch didn't run again")
    for after, change in changes do
        wait started
        if after = Ended then wait ended
        change ()
        if after = Started then wait ended
    wait started
    wait ended
    stop.Cancel()
    let outcome = watch.Result
    { outcome with StandardOutput = outcome.StandardOutput.ReplaceLineEndings "\n"; StandardError = outcome.StandardError.ReplaceLineEndings "\n" }

[<Fact>]
let ``nanyx run --watch builds and runs again in the same process on each change`` () =
    use directory = new TempDirectory()
    let script = Path.Combine(directory.Path, "watched.nyx")
    File.WriteAllText(script, "println(1)\n")
    let outcome =
        watching directory.Path [ "run"; "watched.nyx" ] [ Ended, (fun () -> File.WriteAllText(script, "println(2)\n")); Ended, (fun () -> File.WriteAllText(script, "println(3)\n")) ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.Equal("1\n2\n3\n", outcome.StandardOutput)
    let marks = outcome.StandardError.Split('\n') |> Array.filter (fun line -> line.StartsWith "[watch] Run ") |> Array.map (fun line -> line.Substring(0, line.IndexOf(" in ") |> max (line.IndexOf(" (Ctrl"))))
    Assert.Equal<string array>(
        [| "[watch] Run 1: started"
           "[watch] Run 1 ended"
           "[watch] Run 2: watched.nyx changed"
           "[watch] Run 2 ended"
           "[watch] Run 3: watched.nyx changed"
           "[watch] Run 3 ended" |],
        marks
    )

[<Fact>]
let ``nanyx run --watch stops a run still going when a file changes, and a build with errors waits for the next`` () =
    use directory = new TempDirectory()
    let script = Path.Combine(directory.Path, "watched.nyx")
    File.WriteAllText(script, "def spin: int -> int = { n -> spin(n + 1) }\n\nprintln(spin(dbg(0)))\n")
    let channel = Path.Combine(directory.Path, "dbg.jsonl")
    // The program is changed once it is running, as its dbg says, and not before its build has read it.
    let running () =
        let deadline = DateTime.UtcNow.AddMinutes 2.0
        while not (File.Exists channel && FileInfo(channel).Length > 0L) do
            Assert.True(DateTime.UtcNow < deadline, "The program never reached its dbg")
            Thread.Sleep 50
    let outcome =
        watching
            directory.Path
            [ "run"; "--dbg-to"; "dbg.jsonl"; "watched.nyx" ]
            [ Started, (fun () -> running (); File.WriteAllText(script, "println(1 + )\n")); Ended, (fun () -> File.WriteAllText(script, "println(2)\n")) ]
    Assert.Equal("2\n", outcome.StandardOutput)
    Assert.Contains("[watch] Run 1 stopped after", outcome.StandardError)
    Assert.Contains("error NYX", outcome.StandardError)
    Assert.Contains("[watch] Run 2 ended in", outcome.StandardError)
    Assert.Contains("with exit code 1: waiting for a change", outcome.StandardError)
    Assert.Contains("[watch] Run 3 ended in", outcome.StandardError)

[<Fact>]
let ``nanyx test --watch runs the tests again on each change`` () =
    use directory = new TempDirectory()
    let script = Path.Combine(directory.Path, "tested.nyx")
    let testing (expected: int) = $"def double: int -> int = {{ n -> n * 2 }}\n\n@test\ndef doubles = {{\n  assert(double(2) == {expected})\n}}\n"
    File.WriteAllText(script, testing 4)
    let outcome = watching directory.Path [ "test"; "tested.nyx" ] [ Ended, (fun () -> File.WriteAllText(script, testing 5)) ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.Contains("1 passed\n", outcome.StandardOutput)
    Assert.Contains("0 passed, 1 failed\n", outcome.StandardOutput)
    Assert.Contains("[watch] Run 2: tested.nyx changed", outcome.StandardError)

[<Fact>]
let ``nanyx test --watch of a package sees a file added, and a module renamed, while it watches`` () =
    // A run after the first finds its package by the files that changed (see `Package.findIn`): one that is new, or
    // declares another module than it did, is a package found afresh.
    use directory = new TempDirectory()
    directory.Write
        "app.nyxp"
        $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"], tests = ["tests/**/*.nyx"]), {consoleHostEntry})"""
    directory.Write "src/main.nyx" "module main\n\n@entry\ndef main = {\n  println(\"hello\")\n}\n"
    directory.Write "tests/checks.nyx" "module checks\n\n@test\ndef `adds up` = {\n  assert(1 + 1 == 2)\n}\n"
    let outcome =
        watching
            directory.Path
            [ "test" ]
            [ Ended, (fun () -> directory.Write "tests/more.nyx" "module more\n\n@test\ndef `takes away` = {\n  assert(2 - 1 == 1)\n}\n")
              Ended, (fun () -> directory.Write "tests/more.nyx" "module extra\n\n@test\ndef `takes away again` = {\n  assert(3 - 1 == 2)\n}\n") ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.Contains("PASS checks.`adds up`", outcome.StandardOutput)
    Assert.Contains("PASS more.`takes away`", outcome.StandardOutput)
    Assert.Contains("PASS extra.`takes away again`", outcome.StandardOutput)
/// A program that reads a line of its standard input, then a file: as it is, and changed to write the line otherwise and
/// read another file.
let private reading (greeting: string) (file: string) =
    $"::install nanyx.fs\n\nimport (\n  nanyx.fs/file as file\n  nanyx.fs/path as path\n)\n\nprintln(\"{greeting} {{readLine()}}\")\nprintln(file.read(path.of(\"{file}\")))\n"

[<Fact>]
let ``nanyx run --watch gives a changed program what the last run read, and goes on live where it reads something else`` () =
    use directory = new TempDirectory()
    let script = Path.Combine(directory.Path, "watched.nyx")
    let input = Path.Combine(directory.Path, "input.txt")
    File.WriteAllText(script, reading "got" "a.txt")
    File.WriteAllText(input, "first\n")
    directory.Write "a.txt" "from a"
    directory.Write "b.txt" "from b"
    let changed () =
        // The input the run reads now is another, which the replay doesn't read.
        File.WriteAllText(input, "second\n")
        File.WriteAllText(script, reading "GOT" "b.txt")
    let outcome = watchingReading directory.Path input [ "run"; "watched.nyx" ] [ Ended, changed ]
    Assert.Equal(0, outcome.ExitCode)
    // The new build is given the line the last run read, and reads the file the last run didn't, as it is now.
    Assert.Equal("got #some(first)\n#some(from a)\nGOT #some(first)\n#some(from b)\n", outcome.StandardOutput)
    Assert.Matches(@"\[watch\] Replayed \d+ recorded calls of the last run, then went live at 'path_open': the program called 'path_open'", outcome.StandardError)
    Assert.Contains("<top level> (watched.nyx:9)", outcome.StandardError)

[<Fact>]
let ``nanyx run --watch --no-replay starts each run afresh, reading what is there now`` () =
    use directory = new TempDirectory()
    let script = Path.Combine(directory.Path, "watched.nyx")
    let input = Path.Combine(directory.Path, "input.txt")
    File.WriteAllText(script, reading "got" "a.txt")
    File.WriteAllText(input, "first\n")
    directory.Write "a.txt" "from a"
    let changed () =
        File.WriteAllText(input, "second\n")
        File.WriteAllText(script, reading "GOT" "a.txt")
    let outcome = watchingReading directory.Path input [ "run"; "--no-replay"; "watched.nyx" ] [ Ended, changed ]
    Assert.Equal("got #some(first)\n#some(from a)\nGOT #some(second)\n#some(from a)\n", outcome.StandardOutput)
    Assert.DoesNotContain("[watch] Replayed", outcome.StandardError)