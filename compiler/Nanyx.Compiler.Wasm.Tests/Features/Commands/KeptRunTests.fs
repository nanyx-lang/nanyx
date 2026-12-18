module TranspilerWasmTests.Features.Commands.KeptRun

open System.IO
open System.Text
open Xunit
open TranspilerWasmTestHelpers

/// Does `command` in a shell in `directory` with the packages of `store`; what it wrote.
let private inShell (store: NyxCompiler.PackageStore) (directory: string) (command: Shell -> int) : RunOutcome =
    use input = new TempDirectory()
    input.Write "input.txt" ""
    use output = new MemoryStream()
    use error = new MemoryStream()
    use outputs = new StreamWriter(output, UTF8Encoding(false), AutoFlush = true)
    use errors = new StreamWriter(error, UTF8Encoding(false), AutoFlush = true)
    let shell = Shell(directory, outputs, errors, Nanyx.Runtime.ProgramIo.Redirected(Path.Combine(input.Path, "input.txt"), output, error, []), Packages = store)
    let exitCode = command shell
    { ExitCode = exitCode
      StandardOutput = Encoding.UTF8.GetString(output.ToArray()).ReplaceLineEndings "\n"
      StandardError = Encoding.UTF8.GetString(error.ToArray()).ReplaceLineEndings "\n" }

/// Does a plain `nanyx run <path>` in `directory` with the packages of `store`, keeping the program it builds as
/// the command does; what it wrote.
let private run (store: NyxCompiler.PackageStore) (directory: string) (path: string list) : RunOutcome =
    inShell store directory (fun shell ->
        CliCommands.RunKeepingIn(shell, Array.ofList path, null, true, false, (fun shell -> CliCommands.RunIn(shell, MemoryCheck.Off, Array.ofList path))))

/// What `nanyx <command> <path>` with `options` kept in `directory`, if what it was made from reads the same.
let private keptOf (store: NyxCompiler.PackageStore) (directory: string) (command: string) (path: string list) (options: string) : byte array option =
    let shell = Shell(directory, TextWriter.Null, TextWriter.Null, Nanyx.Runtime.ProgramIo.Inherited, Packages = store)
    let found = KeptRun.TryLoad(shell, command, Array.ofList path, options)
    if found.HasValue then (let struct (_, made) = found.Value in Some made) else None

/// What the last `nanyx <command> <path>` wrote to standard output, if it was kept and still stands.
let private keptOutput (store: NyxCompiler.PackageStore) (directory: string) (command: string) (path: string list) : string option =
    keptOf store directory command path "" |> Option.map (fun said -> (Encoding.UTF8.GetString said).ReplaceLineEndings "\n")

/// What the program kept for `nanyx run <path>` in `directory` prints, with the name its arguments start with; none
/// when no program is kept, or what its build read has changed.
let private kept (store: NyxCompiler.PackageStore) (directory: string) (path: string list) : (string * string) option =
    let shell = Shell(directory, TextWriter.Null, TextWriter.Null, Nanyx.Runtime.ProgramIo.Inherited, Packages = store)
    let found = KeptRun.TryLoad(shell, "run", Array.ofList path, CliCommands.RunOptions(null, true, false))
    if not found.HasValue then
        None
    else
        let struct (name, wasm) = found.Value
        use input = new TempDirectory()
        input.Write "input.txt" ""
        use printed = new MemoryStream()
        use errors = new MemoryStream()
        let io = Nanyx.Runtime.Redirected(Path.Combine(input.Path, "input.txt"), printed, errors, [])
        Assert.Equal(Ok (), Nanyx.Runtime.WasmRunner.runBinary io [ name ] [ directory ] wasm)
        Some(name, Encoding.UTF8.GetString(printed.ToArray()).ReplaceLineEndings "\n")

let private script (text: string) = $"import \"./util\" as util\n\n@entry\ndef main = {{\n  println(util.greeting)\n}}\n{text}"

/// The module `util` of a package, whose `greeting` is `greeting`.
let private util (greeting: string) = $"module util\n\nexport def greeting = \"{greeting}\"\n"

/// A script module, which `script` imports by its path, whose `greeting` is `greeting`.
let private scriptUtil (greeting: string) = $"export def greeting = \"{greeting}\"\n"

[<Fact>]
let ``A script's program is kept until a file its build read changes`` () =
    use directory = new TempDirectory()
    let store = storeIn directory
    let project = Path.Combine(directory.Path, "project")
    directory.Write "project/main.nyx" (script "")
    directory.Write "project/util.nyx" (scriptUtil "one")
    Assert.Equal(None, kept store project [ "main.nyx" ])
    let ran = run store project [ "main.nyx" ]
    Assert.Equal((0, "one\n", ""), (ran.ExitCode, ran.StandardOutput.ReplaceLineEndings "\n", ran.StandardError))
    Assert.Equal(Some("main.nyx", "one\n"), kept store project [ "main.nyx" ])
    // The same file, named another way from another directory, is the same program, named as it was given.
    Assert.Equal(Some(Path.Combine("project", "main.nyx"), "one\n"), kept store directory.Path [ Path.Combine("project", "main.nyx") ])
    // A file it imports changes: the kept program is not that program.
    directory.Write "project/util.nyx" (scriptUtil "two")
    Assert.Equal(None, kept store project [ "main.nyx" ])
    Assert.Equal("two\n", (run store project [ "main.nyx" ]).StandardOutput.ReplaceLineEndings "\n")
    Assert.Equal(Some("main.nyx", "two\n"), kept store project [ "main.nyx" ])
    // It changes back: the program kept is the newer one, which is not this one either.
    directory.Write "project/util.nyx" (scriptUtil "one")
    Assert.Equal(None, kept store project [ "main.nyx" ])
    // The file it imports is gone.
    directory.Write "project/util.nyx" (scriptUtil "two")
    Assert.True((kept store project [ "main.nyx" ]).IsSome)
    File.Delete(Path.Combine(project, "util.nyx"))
    Assert.Equal(None, kept store project [ "main.nyx" ])

[<Fact>]
let ``A program whose build says something is not kept`` () =
    use directory = new TempDirectory()
    let store = storeIn directory
    directory.Write "main.nyx" "::linter nanyx.lint\n\n@entry\ndef main = {\n  def unused = 1\n  println(\"hi\")\n}\n"
    let ran = run store directory.Path [ "main.nyx" ]
    Assert.Equal((0, "hi\n"), (ran.ExitCode, ran.StandardOutput.ReplaceLineEndings "\n"))
    Assert.Contains("Unused binding 'unused'", ran.StandardError)
    Assert.Equal(None, kept store directory.Path [ "main.nyx" ])
    // Nor is one that doesn't compile.
    directory.Write "bad.nyx" "def main() =\n  1\n"
    Assert.Equal(1, (run store directory.Path [ "bad.nyx" ]).ExitCode)
    Assert.Equal(None, kept store directory.Path [ "bad.nyx" ])

[<Fact>]
let ``A package's program is kept until one of its files, its manifest or its lockfile changes`` () =
    use directory = new TempDirectory()
    let store = storeIn directory
    let package = Path.Combine(directory.Path, "greeter")
    let manifest width = $"package = (name = \"greeter\", version = \"0.1.0\", sources = [\"src/**/*.nyx\"])\nhost = (package = \"nanyx.cli.host\")\nformatter = (lineWidth = {width})\n"
    directory.Write "greeter/greeter.nyxp" (manifest 100)
    directory.Write "greeter/src/main.nyx" "module main\n\nimport util as util\n\n@entry\ndef main = {\n  println(util.greeting)\n}\n"
    directory.Write "greeter/src/util.nyx" (util "one")
    let ran = run store package []
    Assert.Equal((0, "one\n", ""), (ran.ExitCode, ran.StandardOutput.ReplaceLineEndings "\n", ran.StandardError))
    // The package is named after itself, however the run found it.
    Assert.Equal(Some("greeter", "one\n"), kept store package [])
    Assert.Equal(0, (run store (Path.Combine(package, "src")) []).ExitCode)
    Assert.Equal(Some("greeter", "one\n"), kept store (Path.Combine(package, "src")) [])
    // A new source file, which nothing imports, is still built, and may not build.
    directory.Write "greeter/src/extra.nyx" "module extra\n\ndef broken: int = \"x\"\n"
    Assert.Equal(None, kept store package [])
    File.Delete(Path.Combine(package, "src", "extra.nyx"))
    Assert.Equal(Some("greeter", "one\n"), kept store package [])
    // Its manifest changes.
    directory.Write "greeter/greeter.nyxp" (manifest 90)
    Assert.Equal(None, kept store package [])
    directory.Write "greeter/greeter.nyxp" (manifest 100)
    Assert.Equal(Some("greeter", "one\n"), kept store package [])
    // Its lockfile changes.
    let lockfile = Path.Combine(package, NyxCompiler.Lockfile.fileName)
    Assert.True(File.Exists lockfile, "the run wrote no lockfile")
    File.AppendAllText(lockfile, "\n")
    Assert.Equal(None, kept store package [])

[<Fact>]
let ``A manifest that appears above a script ends its kept program`` () =
    use directory = new TempDirectory()
    let store = storeIn directory
    let project = Path.Combine(directory.Path, "project")
    directory.Write "project/scripts/main.nyx" "@entry\ndef main = {\n  println(\"hi\")\n}\n"
    Assert.Equal(0, (run store project [ Path.Combine("scripts", "main.nyx") ]).ExitCode)
    Assert.True((kept store project [ Path.Combine("scripts", "main.nyx") ]).IsSome)
    directory.Write "project/app.nyxp" "package = (name = \"app\", version = \"0.1.0\", sources = [\"scripts/*.nyx\"])\nhost = (package = \"nanyx.cli.host\")\n"
    Assert.Equal(None, kept store project [ Path.Combine("scripts", "main.nyx") ])

let private greeter (directory: TempDirectory) =
    directory.Write "greeter/greeter.nyxp" "package = (name = \"greeter\", version = \"0.1.0\", sources = [\"src/**/*.nyx\"])\nhost = (package = \"nanyx.cli.host\")\n"
    directory.Write "greeter/src/main.nyx" "module main\n\nimport util as util\n\n@entry\ndef main = {\n  println(util.greeting)\n}\n"
    directory.Write "greeter/src/util.nyx" (util "one")
    Path.Combine(directory.Path, "greeter")

[<Fact>]
let ``A check that found nothing is kept until a file it read changes`` () =
    use directory = new TempDirectory()
    let store = storeIn directory
    let package = greeter directory
    let check () = inShell store package (fun shell -> CliCommands.KeepingOutputIn(shell, "check", [||], "", null, (fun shell -> CliCommands.CheckIn(shell, [||]))))
    let checkedOnce = check ()
    Assert.Equal((0, "No diagnostics.\nChecked greeter (2 files).\n"), (checkedOnce.ExitCode, checkedOnce.StandardOutput))
    Assert.Equal(Some checkedOnce.StandardOutput, keptOutput store package "check" [])
    // What a run of it keeps is another thing, kept apart.
    Assert.Equal(None, kept store package [])
    directory.Write "greeter/src/util.nyx" (util "two")
    Assert.Equal(None, keptOutput store package "check" [])
    // A check that finds something is not kept: what it found is to be found again.
    directory.Write "greeter/src/util.nyx" "module util\n\nexport def greeting: int = \"one\"\n"
    Assert.Equal(1, (check ()).ExitCode)
    Assert.Equal(None, keptOutput store package "check" [])

[<Fact>]
let ``A build that said nothing is kept until a file it read or its output changes`` () =
    use directory = new TempDirectory()
    let store = storeIn directory
    let package = greeter directory
    let options = "\nFalse\nFalse\n\nFalse\nFalse\nTrue"
    let build () =
        inShell store package (fun shell ->
            CliCommands.KeepingOutputIn(shell, "build", [||], options, null, (fun shell -> CliCommands.BuildIn(shell, null, false, [||], core = true))))
    let built = build ()
    Assert.Equal(0, built.ExitCode)
    Assert.Contains("Built greeter (2 files)", built.StandardOutput)
    let said () = keptOf store package "build" [] options |> Option.map (fun said -> (Encoding.UTF8.GetString said).ReplaceLineEndings "\n")
    Assert.Equal(Some built.StandardOutput, said ())
    // Its output is gone, or is not what it wrote: there is a build to do.
    let output = Path.Combine(package, "out", "greeter.wasm")
    let wasm = File.ReadAllBytes output
    File.Delete output
    Assert.Equal(None, said ())
    File.WriteAllBytes(output, Array.append wasm [| 0uy |])
    Assert.Equal(None, said ())
    File.WriteAllBytes(output, wasm)
    Assert.Equal(Some built.StandardOutput, said ())
    // A source file changes.
    directory.Write "greeter/src/util.nyx" (util "two")
    Assert.Equal(None, said ())

[<Fact>]
let ``A test build that said nothing is kept, and its tests run from it`` () =
    use directory = new TempDirectory()
    let store = storeIn directory
    let package = greeter directory
    let tests (answer: int) = $"module checks\n\n@test\ndef adds = {{\n  assert(1 + 1 == {answer})\n}}\n"
    directory.Write "greeter/src/checks.nyx" (tests 2)
    let options = "False\nFalse\nTrue"
    let test () =
        inShell store package (fun shell ->
            CliCommands.KeepingIn(shell, "test", [||], options, null, (fun shell -> CliCommands.TestIn(shell, [||], noTraces = true))))
    let ran = test ()
    Assert.Equal(0, ran.ExitCode)
    Assert.EndsWith("\n1 passed\n", ran.StandardOutput)
    // The kept build's tests run as the build's own did, and write the same.
    let program = keptOf store package "test" [] options |> Option.bind (CliCommands.TestProgram.Read >> Option.ofObj)
    Assert.True(program.IsSome, "no test build was kept")
    let again = inShell store package (fun shell -> CliCommands.TestIn(shell, [||], noTraces = true, kept = program.Value))
    Assert.Equal((ran.ExitCode, ran.StandardOutput), (again.ExitCode, again.StandardOutput))
    // A test changes: the kept build is not its build.
    directory.Write "greeter/src/checks.nyx" (tests 3)
    Assert.Equal(None, keptOf store package "test" [] options)
    Assert.Equal(1, (test ()).ExitCode)
    // A failing test is the tests' result, not the build's: the build said nothing, and is kept.
    Assert.True((keptOf store package "test" [] options).IsSome)
