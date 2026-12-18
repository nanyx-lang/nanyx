/// Projects (#1386): a `.nyxproj` lists packages developed together, and `nanyx check`, `build`, `test` and `pull` in its
/// directory work on each of them, each after those it depends on, while `nanyx run` runs the one its `run` names.
module TranspilerWasmTests.Features.Packages.ProjectCommands

open System.IO
open Xunit
open TranspilerWasmTestHelpers

/// A project of two packages: `app`, listed first, under the console host, which depends on `util`, a library, by path;
/// each has one test. `run` is written into the project as given.
let private project (directory: TempDirectory) (run: string) =
    directory.Write "util/util.nyxp" "(package = (name = \"acme.util\", version = \"0.1.0\"))\n"
    directory.Write
        "util/strings.nyx"
        "export module strings\n\nexport def shout = { s: string -> s ++ \"!\" }\n\n@test\ndef `shouts` = {\n  assert(shout(\"a\") == \"a!\")\n}\n"
    directory.Write
        "app/app.nyxp"
        $"(\n  package = (name = \"app\", version = \"0.1.0\")\n  {consoleHostEntry}\n  dependencies = [(package = \"acme.util\", from = #path(\"../util\"))]\n)\n"
    directory.Write
        "app/main.nyx"
        "module main\n\nimport acme.util/strings\n\n@entry\ndef main = { println(shout(\"hello\")) }\n\n@test\ndef `greets` = {\n  assert(shout(\"hi\") == \"hi!\")\n}\n"
    directory.Write "acme.nyxproj" $"project = (name = \"acme\")\npackages = [\"app\", \"util\"]\n{run}"

/// Where `text` first comes in `output`, which must have it.
let private indexOf (output: string) (text: string) =
    let at = output.IndexOf(text: string)
    Assert.True(at >= 0, $"'{text}' isn't in:\n{output}")
    at

[<Fact>]
let ``nanyx test in a project's directory tests each package, a dependency before the package that depends on it`` () =
    use directory = new TempDirectory()
    project directory ""
    let outcome = nanyxIn directory.Path [ "test" ]
    Assert.True((outcome.ExitCode = 0), outcome.StandardError)
    let output = outcome.StandardOutput.ReplaceLineEndings "\n"
    Assert.True(indexOf output "Running 1 test in acme.util" < indexOf output "Running 1 test in app")
    Assert.EndsWith("Tested the 2 packages of project acme.\n", output)

[<Fact>]
let ``nanyx check and build take a project's file, and pull pulls for each package`` () =
    use directory = new TempDirectory()
    project directory ""
    let checkedOutcome = nanyxIn directory.Path [ "check"; "acme.nyxproj" ]
    Assert.Equal(0, checkedOutcome.ExitCode)
    Assert.Contains("Checked the 2 packages of project acme.", checkedOutcome.StandardOutput)
    let built = nanyxIn directory.Path [ "build" ]
    Assert.True((built.ExitCode = 0), built.StandardError)
    Assert.True(File.Exists(Path.Combine(directory.Path, "app", "out", "app.wasm")), built.StandardOutput)
    let pulled = nanyxIn directory.Path [ "pull" ]
    Assert.Equal(0, pulled.ExitCode)
    Assert.Contains("acme.util 0.1.0 (../util)", pulled.StandardOutput)

[<Fact>]
let ``A package that fails doesn't stop the others, and is named at the end`` () =
    use directory = new TempDirectory()
    project directory ""
    directory.Write
        "util/strings.nyx"
        "export module strings\n\nexport def shout = { s: string -> s ++ \"!\" }\n\n@test\ndef `shouts` = {\n  assert(shout(\"a\") == \"a\")\n}\n"
    let outcome = nanyxIn directory.Path [ "test" ]
    Assert.NotEqual(0, outcome.ExitCode)
    Assert.Contains("Running 1 test in app", outcome.StandardOutput)
    Assert.Contains("error: 1 of the 2 packages of project acme failed: 'acme.util'", outcome.StandardError)

[<Fact>]
let ``nanyx run in a project's directory runs the package its run names, and says when it names none`` () =
    use directory = new TempDirectory()
    project directory "run = \"app\"\n"
    assertRan "hello!\n" (nanyxIn directory.Path [ "run" ])
    project directory ""
    let outcome = nanyxIn directory.Path [ "run" ]
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains("project acme names no package to run: give it `run = \"<directory>\"`, one of 'util', 'app'", outcome.StandardError)

[<Fact>]
let ``A command in a package's directory works on that package alone`` () =
    use directory = new TempDirectory()
    project directory ""
    let outcome = nanyxIn (Path.Combine(directory.Path, "util")) [ "test" ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.DoesNotContain("project", outcome.StandardOutput)
    Assert.DoesNotContain("app", outcome.StandardOutput)

[<Fact>]
let ``An entry with a star lists every package's directory it matches`` () =
    use directory = new TempDirectory()
    project directory ""
    directory.Write "acme.nyxproj" "project = (name = \"acme\")\npackages = [\"*\"]\n"
    let outcome = nanyxIn directory.Path [ "check" ]
    Assert.True((outcome.ExitCode = 0), outcome.StandardError)
    Assert.Contains("Checked the 2 packages of project acme.", outcome.StandardOutput)

[<Fact>]
let ``An option for one package's output is refused for a whole project`` () =
    use directory = new TempDirectory()
    project directory ""
    let outcome = nanyxIn directory.Path [ "build"; "--out"; "x.wasm" ]
    Assert.Equal(2, outcome.ExitCode)
    Assert.Contains("--out can't be given for a whole project, 'acme'", outcome.StandardError)

[<Theory>]
[<InlineData("project = (name = \"acme\")\npackages = [\"app\", \"util\"]\nversion = \"1.0.0\"\n", "NYX0021", "A project has no field 'version'")>]
[<InlineData("project = (name = \"Acme\")\npackages = [\"app\", \"util\"]\n", "NYX0023", "The project's name \"Acme\" must be lower case")>]
[<InlineData("project = (name = \"acme\")\npackages = [\"app\", \"util\", \"lib\"]\n", "NYX0023", "is not a directory: an entry of `packages` is a package's directory")>]
[<InlineData("project = (name = \"acme\")\npackages = [\"app\", \"util\", \"./app\"]\n", "NYX0023", "The package in \"app\" is listed twice")>]
[<InlineData("project = (name = \"acme\")\npackages = [\"app\", \"../elsewhere\"]\n", "NYX0023", "is in a directory inside the project's")>]
[<InlineData("project = (name = \"acme\")\npackages = [\"app\", \"util\"]\nrun = \"util\"\n", "NYX0023", "'acme.util' is a library, with no host, so it has nothing to run")>]
[<InlineData("project = (name = \"acme\")\npackages = [\"app\", \"util\"]\nrun = \"web\"\n", "NYX0023", "`run` names one of the project's packages by its directory")>]
[<InlineData("project = (name = \"acme\")\npackages = []\n", "NYX0023", "A project lists at least one package's directory")>]
let ``A project that can't be read is reported where it is wrong`` (text: string, code: string, message: string) =
    use directory = new TempDirectory()
    project directory ""
    directory.Write "acme.nyxproj" text
    let outcome = nanyxIn directory.Path [ "check" ]
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains(code, outcome.StandardError)
    Assert.Contains(message, outcome.StandardError)
    Assert.Contains("acme.nyxproj", outcome.StandardError)

[<Fact>]
let ``Two packages of one name, and packages that depend on each other, are refused`` () =
    use directory = new TempDirectory()
    project directory ""
    directory.Write "other/other.nyxp" "(package = (name = \"acme.util\", version = \"0.2.0\"))\n"
    directory.Write "acme.nyxproj" "project = (name = \"acme\")\npackages = [\"app\", \"util\", \"other\"]\n"
    let twice = nanyxIn directory.Path [ "check" ]
    Assert.Contains("Two of the project's packages are named 'acme.util', in 'util' and 'other'", twice.StandardError)
    directory.Write
        "util/util.nyxp"
        "(\n  package = (name = \"acme.util\", version = \"0.1.0\")\n  dependencies = [(package = \"app\", from = #path(\"../app\"))]\n)\n"
    directory.Write "acme.nyxproj" "project = (name = \"acme\")\npackages = [\"app\", \"util\"]\n"
    let cycle = nanyxIn directory.Path [ "check" ]
    Assert.Equal(1, cycle.ExitCode)
    Assert.Contains("NYX0027", cycle.StandardError)
    Assert.Contains("The project's packages 'app' and 'acme.util' depend on each other in a cycle", cycle.StandardError)

[<Fact>]
let ``A directory with a package's manifest is that package's, though it has a project too`` () =
    use directory = new TempDirectory()
    project directory ""
    directory.Write "app/app.nyxproj" "project = (name = \"inner\")\npackages = [\"nowhere\"]\n"
    let outcome = nanyxIn (Path.Combine(directory.Path, "app")) [ "check" ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.Contains("Checked app", outcome.StandardOutput)
