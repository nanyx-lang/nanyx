/// Defaults and `?` in the editor (#3515): hover writes a def or a type as it is written, with its parameters' or
/// fields' defaults and `?`, but for a def used as a value, which has its full type; and a field written wrong is
/// reported as the field it most likely means, a defaulted one among them.
module Nanyx.Compiler.Tests.Features.Tooling.DefaultHover

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private join = "def join: (list(string), sep: string = \", \", title?: string) -> string = { items, sep, title -> string.join(items, sep) }\n"

[<Fact>]
let ``Hover on a def's name and on a call of it writes its defaults and ?`` () =
    let source = join + "def a = join([\"x\"])\n"
    Assert.Equal(Some "def join: (list(string), sep: string = \", \", title?: string) -> string", hoverType source "join:")
    Assert.Equal(Some "def join: (list(string), sep: string = \", \", title?: string) -> string", hoverType source "join([")

[<Fact>]
let ``Hover on a def used as a value writes its full type, without defaults`` () =
    let source = join + "def j = join\n"
    Assert.Equal(Some "def join: (list(string), sep: string, title: #some(string) | #none) -> string", hoverType source "join\n")

[<Fact>]
let ``Hover cuts a long default`` () =
    let source = "def f: (int, label: string = \"a default much longer than hover writes\") -> int = { n, label -> n }\n"
    Assert.Equal(Some "def f: (int, label: string = …) -> int", hoverType source "f:")

[<Fact>]
let ``Hover on a type's name writes its fields' defaults and ?`` () =
    let source = "type Options = (url: string, timeout: int = 30, repository?: string)\ndef o: Options = (url = \"x\")\n"
    let result = Compiler.compile source
    let offset = source.IndexOf "Options = (url"
    let hover = Definition.typeDefinitionAt Unicode "" result (source.IndexOf "Options\n" |> max (source.LastIndexOf "Options"))
    Assert.Equal(Some "type Options = (url: string, timeout: int = 30, repository?: string)", hover |> Option.map _.Type)
    ignore offset

[<Fact>]
let ``A field written wrong is reported as a defaulted field it most likely means`` () =
    let _, message, _ = onlyDiagnostic "type Options = (url: string, timeout: int = 30)\ndef a = Options(url = \"x\", timout = 5)\n"
    Assert.Contains("did you mean 'timeout'?", message)

[<Fact>]
let ``A parameter written wrong is reported as a defaulted parameter it most likely means`` () =
    let _, message, _ = onlyDiagnostic (join + "def s = join([\"a\"], sepp = \"-\")\n")
    Assert.Contains("did you mean 'sep'?", message)

[<Fact>]
let ``A missing field's error names only the fields without defaults`` () =
    let _, message, _ = onlyDiagnostic "type Options = (url: string, timeout: int = 30)\ndef a = Options(timeout = 5)\n"
    Assert.Equal("Options(...) leaves out 'url', which has no default", message)