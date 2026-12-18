/// `nanyx build --native`: a program's component, compiled ahead of time and appended to the native runner
/// (compiler/Nanyx.NativeRunner). The runner is a Rust executable that these tests don't build, so they check what
/// the CLI refuses and says; CI's "Run the example packages as native executables" step runs real executables.
module TranspilerWasmTests.Features.Components.NativeBuild

open System.IO
open Xunit
open TranspilerWasmTestHelpers
open TranspilerWasmTests.Features.Components.ComponentBuild

[<Fact>]
let ``--native can't be given with --core`` () =
    use app = consoleApp hello
    let built = nanyxIn app.Path [ "build"; "--native"; "--core" ]
    Assert.Equal(2, built.ExitCode)
    Assert.Contains("can't be given with --core", built.StandardError)

[<Fact>]
let ``--native can't be given with --wat`` () =
    use app = consoleApp hello
    let built = nanyxIn app.Path [ "build"; "--native"; "--wat" ]
    Assert.Equal(2, built.ExitCode)
    Assert.Contains("can't be given with --wat", built.StandardError)

[<Fact>]
let ``--native refuses an --out that would name the executable as its component`` () =
    use app = consoleApp hello
    let built = nanyxIn app.Path [ "build"; "--native"; "--out"; "bin/app.wasm" ]
    Assert.Equal(2, built.ExitCode)
    Assert.Contains("give a name without .wasm", built.StandardError)

[<Fact>]
let ``Without a native runner beside nanyx, --native writes the component and says it has none`` () =
    use app = consoleApp hello
    let built = nanyxIn app.Path [ "build"; "--native"; "--release" ]
    Assert.Equal(1, built.ExitCode)
    Assert.Contains("has no native runner", built.StandardError)
    Assert.True(File.Exists(Path.Combine(app.Path, "out", "app.wasm")))
