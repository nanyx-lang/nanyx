/// A call that requires a context with type arguments, where the instance in scope is for an argument still open,
/// settles that argument once: the checker looked for it twice, and the second look, after the first had settled it,
/// could find nothing, which crashed the checker (#3702).
module TranspilerWasmTests.Features.Contexts.SettledInstance

open System.IO
open Xunit
open NyxCompiler
open TranspilerWasmTestHelpers

/// The fixture: a host, the browser host as it was being given `later` (#3698), and an app whose `update` calls
/// `later` and doesn't write its type. Whether the second look found nothing depended on what the checker had solved
/// before it, so the host is kept whole: a smaller one that leaves out code the app never reaches no longer crashed.
let private fixture = Path.Combine(__SOURCE_DIRECTORY__, "SettledInstanceFixture")

/// Copies the files of the fixture's `name` directory into `target`.
let private copyFixture (name: string) (target: string) =
    let source = Path.Combine(fixture, name)
    for file in Directory.GetFiles(source, "*", SearchOption.AllDirectories) do
        let copy = Path.Combine(target, name, Path.GetRelativePath(source, file))
        Directory.CreateDirectory(Path.GetDirectoryName copy) |> ignore
        File.Copy(file, copy)

[<Fact>]
let ``A call of a function requiring Later(a), whose instance in scope is open, is checked without crashing`` () =
    use directory = new TempDirectory()
    copyFixture "host" directory.Path
    copyFixture "app" directory.Path
    directory.Write
        "host/acme.page.host.nyxp"
        $"""(
  package = (
    name = "acme.page.host"
    version = "0.1.0"
    sources = ["src/**/*.nyx"]
    host = (root = "browser.host", prelude = "browser.prelude", start = #exported)
  )
  dependencies = [
    (package = "nanyx.html", from = #version("{Toolchain.version}"))
    (package = "nanyx.http", from = #version("{Toolchain.version}"))
  ]
)
"""
    directory.Write
        "app/app.nyxp"
        """(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), host = (package = "acme.page.host", from = #path("../host")))
"""
    let checkedApp = nanyxIn (Path.Combine(directory.Path, "app")) [ "check" ]
    // `update` writes no type, so the message `later` is given is its own tag, not the app's `Msg`: that is the error.
    Assert.Contains("error NYX0205: Missing context 'Later(#loaded(string))'", checkedApp.StandardOutput)
    Assert.Equal(1, checkedApp.ExitCode)
