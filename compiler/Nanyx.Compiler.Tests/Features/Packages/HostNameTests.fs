/// A host's name ends in `.host`, and only a host's does (`NYX0053`), and a package the compiler ships named by the name
/// it had before that rule is told its new one (`NYX0054`).
module Nanyx.Compiler.Tests.Features.Packages.HostNames

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// Each problem with the manifest `text`, as its code and message; none if it reads.
let private problemsOf (text: string) =
    match Manifest.check "demo.nyxp" (normalized text) with
    | Result.Error errors -> errors |> List.map (fun error -> error.Code, error.Message)
    | Result.Ok _ -> []

let private hostConvention = DiagnosticCodes.HostNameConvention.Code
let private renamed = DiagnosticCodes.RenamedPackage.Code

[<Fact>]
let ``A host whose name doesn't end in .host is an error at its name`` () =
    Assert.Equal<(string * string) list>(
        [ hostConvention,
          "The package 'acme.server' declares a `host`, so its name must end in `.host`, as 'acme.server.host' does: a host is named for the library it runs programs against, with `.host` after it" ],
        problemsOf """(package = (name = "acme.server", version = "0.1.0", host = (root = "server.host")))""")

[<Fact>]
let ``A library whose name ends in .host is an error at its name`` () =
    Assert.Equal<(string * string) list>(
        [ hostConvention,
          "The package 'acme.server.host' declares no `host`, so its name must not end in `.host`, which only a host's does: rename it, or declare the host it is" ],
        problemsOf """(package = (name = "acme.server.host", version = "0.1.0"))""")

[<Fact>]
let ``A host named .host and a library named otherwise read`` () =
    Assert.Empty(problemsOf """(package = (name = "acme.server.host", version = "0.1.0", host = (root = "server.host")))""")
    Assert.Empty(problemsOf """(package = (name = "acme.server", version = "0.1.0"))""")

[<Fact>]
let ``A dependency on a shipped package by its old name gives its new one`` () =
    let dependingOn (name: string) =
        problemsOf $"""(package = (name = "demo", version = "0.1.0"), dependencies = [(package = "{name}", from = #version("{Toolchain.version}"))])"""
    Assert.Equal<(string * string) list>([ renamed, "'nanyx.console.core' is now 'nanyx.cli'" ], dependingOn "nanyx.console.core")
    Assert.Equal<(string * string) list>([ renamed, "'nanyx.http.core' is now 'nanyx.http'" ], dependingOn "nanyx.http.core")
    Assert.Equal<(string * string) list>(
        [ renamed, "'nanyx.console' is now 'nanyx.cli.host', a host: a program names its host in its manifest's `host`, not as a dependency" ],
        dependingOn "nanyx.console")
    // `nanyx.http` is the library's name now.
    Assert.Empty(dependingOn "nanyx.http")

[<Fact>]
let ``A host named by its old name gives its new one`` () =
    let hostedBy (name: string) =
        problemsOf $"""(package = (name = "demo", version = "0.1.0"), host = (package = "{name}", from = #version("{Toolchain.version}")))"""
    Assert.Equal<(string * string) list>([ renamed, "The host 'nanyx.console' is now 'nanyx.cli.host'" ], hostedBy "nanyx.console")
    Assert.Equal<(string * string) list>([ renamed, "The host 'nanyx.playground' is now 'nanyx.playground.host'" ], hostedBy "nanyx.playground")
    Assert.Equal<(string * string) list>(
        [ renamed, "The HTTP host is now 'nanyx.http.host': 'nanyx.http' is the library it runs programs against" ],
        hostedBy "nanyx.http")
    Assert.Empty(hostedBy "nanyx.http.host")

[<Fact>]
let ``A script's directives and --host name a shipped package by its new name`` () =
    let diagnosticsOf (source: string) =
        (Script.readFrom (SeededPackages.user ()) "" (withFinalNewline source)).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, diagnostic.Message)
    Assert.Equal<(string * string) list>(
        [ renamed, "The host 'nanyx.console' is now 'nanyx.cli.host'" ],
        diagnosticsOf "::host nanyx.console\n\nprintln(1)")
    Assert.Equal<(string * string) list>(
        [ renamed, "'nanyx.http.core' is now 'nanyx.http'" ],
        diagnosticsOf "::install nanyx.http.core\n\nprintln(1)")
    // `--host` names a host by its name, as a manifest does.
    use package = new TempPackage([ "app/app.nyxp", "(package = (name = \"app\", version = \"0.1.0\"))\n"; "app/main.nyx", "export module main\n" ])
    let store = SeededPackages.user ()
    let app = okOf (Package.findIn store (package.Path "app"))
    Assert.Equal(Result.Error "The host 'nanyx.console' is now 'nanyx.cli.host'", Package.withHost store (package.Path "app") "nanyx.console" app |> Result.map ignore)

[<Fact>]
let ``An import of a renamed package's module by its old name gives the import by its new one`` () =
    let importNotFound (result: CompileResult) =
        result.Diagnostics
        |> List.filter (fun diagnostic -> diagnostic.Code = DiagnosticCodes.ImportNotFound.Code)
        |> List.map _.Message
    let expected = [ "'nanyx.console.core' is now 'nanyx.cli': import `nanyx.cli/env`" ]
    let source = "import nanyx.console.core/env as env\n\nprintln(1)\n"
    // In a package that depends on `nanyx.cli`, in a script, and in source that has no file.
    Assert.Equal<string list>(expected, importNotFound (compileWithConsoleCore ("module main\n\n" + source)))
    withTempDir (fun directory ->
        let script = System.IO.Path.Combine(directory, "script.nyx")
        System.IO.File.WriteAllText(script, source)
        Assert.Equal<string list>(expected, importNotFound (Compiler.compileFile script)))
    Assert.Equal<string list>(expected, importNotFound (Compiler.compile source))
    Assert.Equal<string list>(
        [ "'nanyx.http.core' is now 'nanyx.http': import `nanyx.http/request`" ],
        importNotFound (Compiler.compile "import nanyx.http.core/request as request\n"))
