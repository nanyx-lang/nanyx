/// Runs the tests of the example packages in examples/ that nothing else builds, and builds those that run in a page: a
/// package under the HTTP or the browser host serves rather than prints, so CI's run of the example packages under
/// Wasmtime leaves it out. Each is copied out of the
/// repository first, so that what a run writes beside it stays out of examples/, and built with the tests' package
/// store, which holds the packages from the index they depend on, so no test needs the network.
module TranspilerWasmTests.Features.Examples.RunPackages

open System.IO
open Xunit
open TranspilerWasmTestHelpers

let private examplesDirectory = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", "..", "..", "examples"))

/// Copies the example package `name`, its manifest, its lockfile and its sources, into `directory`.
let private copyExample (name: string) (directory: string) =
    let source = Path.Combine(examplesDirectory, name)
    for file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories) do
        let relative = Path.GetRelativePath(source, file)
        if not (relative.StartsWith ".nanyx") then
            let target = Path.Combine(directory, relative)
            Directory.CreateDirectory(Path.GetDirectoryName target) |> ignore
            File.Copy(file, target)

[<Fact>]
let ``examples/todo.api, which depends on nanyx.json and nanyx.redis from the index, passes its tests`` () =
    use directory = new TempDirectory()
    copyExample "todo.api" directory.Path
    let outcome = nanyxIn directory.Path [ "test" ]
    Assert.True((outcome.ExitCode = 0), $"nanyx test failed:\n{outcome.StandardOutput}\n{outcome.StandardError}")
    Assert.Contains("11 passed", outcome.StandardOutput)

[<Fact>]
let ``examples/counter, a browser app, builds to a module with the page that runs it beside it`` () =
    use directory = new TempDirectory()
    copyExample "counter" directory.Path
    let outcome = nanyxIn directory.Path [ "build" ]
    Assert.True((outcome.ExitCode = 0), $"nanyx build failed:\n{outcome.StandardOutput}\n{outcome.StandardError}")
    let out = Path.Combine(directory.Path, "out")
    for file in [ "counter.wasm"; "index.html"; "nanyx-page.js"; "nanyx-worker.js"; "program.json" ] do
        Assert.True(File.Exists(Path.Combine(out, file)), $"out/{file} wasn't written")

[<Fact>]
let ``examples/lostping, a browser game, builds, and the tests of its rules pass`` () =
    use directory = new TempDirectory()
    copyExample "lostping" directory.Path
    let built = nanyxIn directory.Path [ "build" ]
    Assert.True((built.ExitCode = 0), $"nanyx build failed:\n{built.StandardOutput}\n{built.StandardError}")
    for file in [ "lostping.wasm"; "index.html"; "program.json"; "lostping.css" ] do
        Assert.True(File.Exists(Path.Combine(directory.Path, "out", file)), $"out/{file} wasn't written")
    let tested = nanyxIn directory.Path [ "test" ]
    Assert.True((tested.ExitCode = 0), $"nanyx test failed:\n{tested.StandardOutput}\n{tested.StandardError}")
    Assert.Contains("10 passed", tested.StandardOutput)

[<Fact>]
let ``examples/stowage, a browser game, builds, and the tests of its rules pass`` () =
    use directory = new TempDirectory()
    copyExample "stowage" directory.Path
    let built = nanyxIn directory.Path [ "build" ]
    Assert.True((built.ExitCode = 0), $"nanyx build failed:\n{built.StandardOutput}\n{built.StandardError}")
    for file in [ "stowage.wasm"; "index.html"; "program.json"; "stowage.css" ] do
        Assert.True(File.Exists(Path.Combine(directory.Path, "out", file)), $"out/{file} wasn't written")
    let tested = nanyxIn directory.Path [ "test" ]
    Assert.True((tested.ExitCode = 0), $"nanyx test failed:\n{tested.StandardOutput}\n{tested.StandardError}")
    Assert.Contains("22 passed", tested.StandardOutput)

[<Fact>]
let ``examples/glowworm, a browser game, builds, and the tests of its rules pass`` () =
    use directory = new TempDirectory()
    copyExample "glowworm" directory.Path
    let built = nanyxIn directory.Path [ "build" ]
    Assert.True((built.ExitCode = 0), $"nanyx build failed:\n{built.StandardOutput}\n{built.StandardError}")
    for file in [ "glowworm.wasm"; "index.html"; "program.json"; "glowworm.css" ] do
        Assert.True(File.Exists(Path.Combine(directory.Path, "out", file)), $"out/{file} wasn't written")
    let tested = nanyxIn directory.Path [ "test" ]
    Assert.True((tested.ExitCode = 0), $"nanyx test failed:\n{tested.StandardOutput}\n{tested.StandardError}")
    Assert.Contains("12 passed", tested.StandardOutput)

[<Fact>]
let ``examples/overdue, a first-person game drawn with CSS 3D, builds, and the tests of its rules pass`` () =
    use directory = new TempDirectory()
    copyExample "overdue" directory.Path
    let built = nanyxIn directory.Path [ "build" ]
    Assert.True((built.ExitCode = 0), $"nanyx build failed:\n{built.StandardOutput}\n{built.StandardError}")
    for file in [ "overdue.wasm"; "index.html"; "program.json"; "overdue.css" ] do
        Assert.True(File.Exists(Path.Combine(directory.Path, "out", file)), $"out/{file} wasn't written")
    let tested = nanyxIn directory.Path [ "test" ]
    Assert.True((tested.ExitCode = 0), $"nanyx test failed:\n{tested.StandardOutput}\n{tested.StandardError}")
    Assert.Contains("18 passed", tested.StandardOutput)

[<Fact>]
let ``examples/todo.app, a server and its client sharing a library, builds both, and its project tests all three`` () =
    use directory = new TempDirectory()
    copyExample "todo.app" directory.Path
    // Its server keeps the todos in the host's `KeyValue`, which only `nanyx run`'s core module provides.
    let built = nanyxIn (Path.Combine(directory.Path, "server")) [ "build"; "--core" ]
    Assert.True((built.ExitCode = 0), $"nanyx build failed:\n{built.StandardOutput}\n{built.StandardError}")
    for file in [ "todo.client.wasm"; "index.html"; "program.json" ] do
        Assert.True(File.Exists(Path.Combine(directory.Path, "server", "out", "client", file)), $"out/client/{file} wasn't written")
    // Its project tests the three packages, the library first.
    let tested = nanyxIn directory.Path [ "test" ]
    Assert.True((tested.ExitCode = 0), $"nanyx test failed:\n{tested.StandardOutput}\n{tested.StandardError}")
    Assert.Contains("Tested the 3 packages of project todo.app.", tested.StandardOutput)
