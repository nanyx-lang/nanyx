/// The playground host, `nanyx.playground.host`, a stand-in for the console host in a web page, which provides `Console`,
/// `Random` and `Clock` and nothing else (#2150, see docs/src/content/deep-dives/hosts.md).
module Nanyx.Compiler.Tests.Features.Hosts.PlaygroundHost

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The diagnostics of the script `source`, saved as `main.nyx` in a directory of its own.
let private diagnosticsOf (source: string) =
    use directory = new TempPackage([ "main.nyx", source ])
    let path = directory.Path "main.nyx"
    (Script.compileSourceIn (SeededPackages.user ()) path source).Diagnostics

[<Fact>]
let ``A console program that prints, draws random numbers and reads the clock compiles unchanged under the playground host, with the host's linters clean`` () =
    let source =
        withFinalNewline """::host nanyx.playground.host

import nanyx/random as random

@entry
def main = {
  println("Hello, world!")
  eprintln(random.between(1, 6))
  println("{now()} {ticks()}")
}"""
    Assert.Empty(diagnosticsOf source)

[<Fact>]
let ``An entry that requires Env doesn't fit the playground host, which says what it provides`` () =
    let source =
        withFinalNewline """::host nanyx.playground.host
::install nanyx.cli

import nanyx.cli/env as (Env)

@entry
def main: [Console, Env] () -> () = { println("hi") }"""
    match diagnosticsOf source |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, diagnostic.Code)
        // The entry's contexts were left out of what it was found to be, so the reason it doesn't fit wasn't shown (#2163).
        Assert.Equal(
            """It doesn't fit the host 'nanyx.playground.host/playground.host'
  expected: [Async, Clock, Console, Random] () -> a
  found:    [Console, Env] () -> ()
  it doesn't provide 'Env'""".ReplaceLineEndings "\n",
            diagnostic.Message)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"

[<Fact>]
let ``A program that uses FileSystem under the playground host is an error naming the host`` () =
    let source =
        withFinalNewline """::host nanyx.playground.host
::install nanyx.fs

import nanyx.fs/file as file
import nanyx.fs/path as path

ignore(file.read(path.of("notes.txt")))"""
    match diagnosticsOf source with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, diagnostic.Code)
        Assert.Equal(
            "'file.read' requires the context 'FileSystem', which the host 'nanyx.playground.host/playground.host' does not provide",
            diagnostic.Message)
        Assert.Equal(6, diagnostic.Span.Value.StartLine)
    | diagnostics -> Assert.Fail $"Expected one diagnostic, got %A{diagnostics}"

// Printing the result, whose type names `FsError`, which the playground host's prelude doesn't export, also reported
// NYX0109 "Unknown type 'FsError'", with no span, as if the `ToString` of the union were looked up by a name the program
// can't see (#2165).
[<Fact>]
let ``Printing a result whose error type the host's prelude doesn't export reports only the missing context`` () =
    let source =
        withFinalNewline """::host nanyx.playground.host
::install nanyx.fs

import nanyx.fs/file as file
import nanyx.fs/path as path

println(file.read(path.of("notes.txt")))"""
    match diagnosticsOf source with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, diagnostic.Code)
        Assert.Equal(
            "'file.read' requires the context 'FileSystem', which the host 'nanyx.playground.host/playground.host' does not provide",
            diagnostic.Message)
        Assert.Equal(6, diagnostic.Span.Value.StartLine)
    | diagnostics -> Assert.Fail $"Expected one diagnostic, got %A{diagnostics}"

/// The diagnostics of `source` compiled as the compiler built for the browser compiles a page's program: a script that
/// runs under the playground host unless its `::host` names another (`Script.compileUnder`).
let private underPlayground (source: string) =
    use directory = new TempPackage([ "main.nyx", source ])
    let store = storeOf directory
    (Script.compileUnder Hosts.playgroundPackage (makeLinter store) store (directory.Path "main.nyx") source).Diagnostics

[<Fact>]
let ``A script with no directives runs under the playground host where it is the default`` () =
    Assert.Empty(underPlayground "println(bits())\nprintln(\"{now()} {ticks()}\")\n")
    match underPlayground "println(args())\n" with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.UnknownFunction.Code, diagnostic.Code)
        Assert.Equal("'args' is not in scope", diagnostic.Message)
    | diagnostics -> Assert.Fail $"Expected one diagnostic, got %A{diagnostics}"

[<Fact>]
let ``A script that names its host runs under it, whatever the default`` () =
    Assert.Empty(underPlayground "::host nanyx.cli.host\n\nprintln(args())\n")

[<Fact>]
let ``A script with dependencies and no host runs under the default host`` () =
    let source =
        withFinalNewline """::install nanyx.fs

import nanyx.fs/file as file
import nanyx.fs/path as path

ignore(file.read(path.of("notes.txt")))"""
    match underPlayground source with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, diagnostic.Code)
        Assert.EndsWith("which the host 'nanyx.playground.host/playground.host' does not provide", diagnostic.Message)
    | diagnostics -> Assert.Fail $"Expected one diagnostic, got %A{diagnostics}"

[<Fact>]
let ``A program that starts tasks and sleeps compiles under the playground host, which provides Async`` () =
    let source =
        withFinalNewline """::host nanyx.playground.host

def later: [Async, Clock, Console] string -> () = { text ->
  sleep(100ms)
  println(text)
}

def both = { _ ->
  def first = start! later("the sleeper wakes")
  def second = start! println("another task runs meanwhile")
  await(first)
  await(second)
}

both()"""
    Assert.Empty(diagnosticsOf source)

[<Fact>]
let ``A page's program uses the packages the compiler ships with nothing packed or unpacked, as the browser compiles it`` () =
    use directory = new TempPackage([])
    let store = SeededPackages.inMemory (directory.Path "cache") (directory.Path "index") GitHub.unsupported
    let source = withFinalNewline "::install nanyx.cli\n\nimport nanyx.cli/console as console\n\n@entry\ndef main = {\n  console.println(\"hi\")\n}"
    Assert.Empty((Script.compileUnder Hosts.playgroundPackage (makeLinter store) store (directory.Path "main.nyx") source).Diagnostics)
    // A page locks and downloads nothing, so the cache isn't even made.
    Assert.False(System.IO.Directory.Exists(directory.Path "cache"))

[<Fact>]
let ``A page's program compiled again compiles no manifest again, since the playground compiles each change of its code`` () =
    // Each compile reads the manifests of the host and the packages it reaches many times over; compiling each with the
    // type checker every time made a compile in the browser take minutes (#3547).
    use directory = new TempPackage([])
    let store = SeededPackages.inMemory (directory.Path "cache") (directory.Path "index") GitHub.unsupported
    let compile source = Script.compileUnder Hosts.playgroundPackage (makeLinter store) store (directory.Path "main.nyx") source
    // With a cache of its own, as a page has its process's, which other tests' manifests can't empty between the two
    // compiles (#3808).
    ManifestTypes.withOwnCache (fun () ->
        let first, firstChecked = ManifestTypes.typeCheckedIn (fun () -> compile "println(\"hi\")\n")
        Assert.Empty(first.Diagnostics)
        Assert.NotEmpty(firstChecked)
        // Other tests, meanwhile, check enough manifests of their own to empty the process's cache: on a thread that
        // doesn't carry this one's cache, as a task waited for may run inline on the waiting thread.
        let others =
            System.Threading.Thread(fun () ->
                for index in 1..300 do
                    let text = $"""(package = (name = "other{index}", version = "0.1.0"))"""
                    let path = directory.Path $"other{index}.nyxp"
                    match Parser.Program.DataValues.DataValue.read path text with
                    | Ok value -> ManifestTypes.check path text value |> ignore
                    | Error _ -> failwith "An other test's manifest doesn't read")
        others.UnsafeStart()
        others.Join()
        let second, checkedAgain = ManifestTypes.typeCheckedIn (fun () -> compile "println(\"hello\")\n")
        Assert.Empty(second.Diagnostics)
        Assert.True(checkedAgain.IsEmpty, $"Checked again: %A{checkedAgain}\nChecked first: %A{firstChecked}"))

[<Fact>]
let ``A page's program that turns on nanyx.lint is linted with the lint build the compiler ships`` () =
    use directory = new TempPackage([])
    let store = SeededPackages.inMemory (directory.Path "cache") (directory.Path "index") GitHub.unsupported
    let source = withFinalNewline "::linter nanyx.lint\n\ndef unused = 1\n\nprintln(\"hi\")"
    let result = Script.compileUnder Hosts.playgroundPackage (makeLinter store) store (directory.Path "main.nyx") source
    Assert.Equal<string list>([ "default/unusedPrivateDefinitions" ], result.Diagnostics |> List.map _.Code)
    // It loads the lint build beside the compiler, so it builds none, and the cache isn't made.
    Assert.False(System.IO.Directory.Exists(directory.Path "cache"))
