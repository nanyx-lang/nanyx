/// A build reads each file once (`SharedFiles.readingOnce`): a kept check asks whether every file it read is as it read
/// it, so a build of a hundred files that keeps most of its checks asked for the same files two thousand times, and
/// each asking opened the file. Within a build a file is the text its first read gave, whatever an editor saves
/// meanwhile, and a build that keeps what it read is still told of every read.
module Nanyx.Compiler.Tests.Features.ReadOnce

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// A file of its own with `text` in it, deleted when what this gives is disposed.
let private fileOf (text: string) =
    let path = Path.Combine(Path.GetTempPath(), $"nanyx-read-once-{System.Guid.NewGuid():N}.txt")
    File.WriteAllText(path, text)
    path, { new System.IDisposable with member _.Dispose() = File.Delete path }

[<Fact>]
let ``Read once - a file read again in a build is the text it first read, and its text as it is after the build`` () =
    let path, file = fileOf "first"
    use _ = file
    (use _ = SharedFiles.readingOnce ()
     Assert.Equal("first", SharedFiles.readText path)
     File.WriteAllText(path, "second")
     Assert.Equal("first", SharedFiles.readText path))
    Assert.Equal("second", SharedFiles.readText path)

[<Fact>]
let ``Read once - outside a build each read is of the file as it is`` () =
    let path, file = fileOf "first"
    use _ = file
    Assert.Equal("first", SharedFiles.readText path)
    File.WriteAllText(path, "second")
    Assert.Equal("second", SharedFiles.readText path)

[<Fact>]
let ``Read once - a build inside another reads what the outer one read, and ends without ending it`` () =
    let path, file = fileOf "first"
    use _ = file
    use _ = SharedFiles.readingOnce ()
    Assert.Equal("first", SharedFiles.readText path)
    File.WriteAllText(path, "second")
    (use _ = SharedFiles.readingOnce ()
     Assert.Equal("first", SharedFiles.readText path))
    Assert.Equal("first", SharedFiles.readText path)

[<Fact>]
let ``Read once - a build that keeps what it read is told of a read given from the first`` () =
    let path, file = fileOf "first"
    use _ = file
    use _ = SharedFiles.readingOnce ()
    SharedFiles.readText path |> ignore
    let told = ResizeArray<string * string option>()
    (use _ = SharedFiles.recording (fun read text -> told.Add((read, text)))
     SharedFiles.readText path |> ignore)
    Assert.Equal<(string * string option) list>([ path, Some "first" ], List.ofSeq told)

[<Fact>]
let ``Read once - a file that couldn't be read is tried again`` () =
    let path = Path.Combine(Path.GetTempPath(), $"nanyx-read-once-{System.Guid.NewGuid():N}.txt")
    use _ = SharedFiles.readingOnce ()
    Assert.ThrowsAny<IOException>(fun () -> SharedFiles.readText path |> ignore) |> ignore
    File.WriteAllText(path, "there now")
    try Assert.Equal("there now", SharedFiles.readText path)
    finally File.Delete path

/// A package whose main.nyx imports util.nyx, which imports deep.nyx: a check of main read all three.
let private chain () =
    new TempPackage(
        [ "demo.nyxp", $"""(package = (name = "demo", version = "0.1.0"), {consoleHostEntry})"""
          "src/main.nyx", "module main\n\nimport util\n\n@entry\ndef main = { -> println(\"{held}\") }\n"
          "src/util.nyx", "module util\n\nimport deep\n\nexport def held = [zero]\n"
          "src/deep.nyx", "module deep\n\nexport def zero = 0\n" ])

[<Fact>]
let ``Read once - a build that keeps its checks opens each source file once`` () =
    use package = chain ()
    let build () =
        match Package.findIn (SeededPackages.user ()) package.Root with
        | Result.Ok found -> Assert.Empty (Package.build found).Diagnostics
        | Result.Error errors -> failwith (String.concat "\n" errors)
    build ()
    // The build after it keeps each file's check, which asks whether every file the check read is as it read it:
    // main's of all three, util's of two.
    let opens = System.Collections.Concurrent.ConcurrentDictionary<string, int>()
    (use _ = SharedFiles.countingOpens (fun path -> if path.EndsWith ".nyx" && path.StartsWith package.Root then opens.AddOrUpdate(path, 1, (fun _ count -> count + 1)) |> ignore)
     build ())
    Assert.Equal<(string * int) list>(
        [ "deep.nyx", 1; "main.nyx", 1; "util.nyx", 1 ],
        opens |> Seq.map (fun pair -> Path.GetFileName pair.Key, pair.Value) |> Seq.sort |> List.ofSeq)
