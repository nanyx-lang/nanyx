/// The browser host, `nanyx.browser.host`, which runs the defs marked `@model`, `@update` and `@view`, and which provides
/// `Clock` and `Random` and nothing else (#3682, see docs/src/content/standard-tools/hosts.md).
module Nanyx.Compiler.Tests.Features.Hosts.BrowserHost

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The diagnostics of the script `source`, saved as `main.nyx` in a directory of its own.
let private diagnosticsOf (source: string) =
    use directory = new TempPackage([ "main.nyx", source ])
    let path = directory.Path "main.nyx"
    (Script.compileSourceIn (SeededPackages.user ()) path source).Diagnostics

[<Fact>]
let ``An app of a model, an update and a view, drawn with the prelude's elements and attributes, fits the browser host`` () =
    let source =
        """::host nanyx.browser.host

type Msg = #increment | #typed(string)

@update
def update: (int, string), Msg -> (int, string) = { (count, name), msg ->
  match msg
    | #increment -> (count + 1, name)
    | #typed(text) -> (count, text)
}

@view
def view: (int, string) -> Html(Msg) = { (count, name) ->
  div([class("app")]) {
    input([value(name), onInput({ text -> #typed(text) })])
    button([onClick(#increment), disabled(count > 9)]) { text("{name}: {count}") }
  }
}

@model
def start = (0, "")
"""
    Assert.Empty(diagnosticsOf (source.ReplaceLineEndings "\n"))

[<Fact>]
let ``An update that draws random numbers and reads the clock fits the browser host, which provides both`` () =
    let source =
        """::host nanyx.browser.host

import nanyx/random as random

@update
def update: [Clock, Random] int, #roll -> int = { _, _ ->
  ignore(now())
  random.between(1, 6)
}

@view
def view: int -> Html(#roll) = { n -> button([onClick(#roll)]) { text("{n}") } }

@model
def start = 1
"""
    Assert.Empty(diagnosticsOf (source.ReplaceLineEndings "\n"))

[<Fact>]
let ``The browser host names its own attributes, so @entry isn't one`` () =
    let source = "::host nanyx.browser.host\n\n@entry\ndef main = { -> 1 }\n"
    match diagnosticsOf source |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.UnknownAttribute.Code, diagnostic.Code)
        Assert.StartsWith("A definition can have '@model', '@update', '@view'", diagnostic.Message)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"

[<Fact>]
let ``A view that prints doesn't fit the browser host, which provides no Console`` () =
    let source =
        """::host nanyx.browser.host
::install nanyx.cli

import nanyx.cli/console as (Console, println)

@view
def view: [Console] int -> Html(#tick) = { n ->
  println("drawing")
  text("{n}")
}

@model
def start = 0

@update
def update = { n, _ -> n + 1 }
"""
    let source = source.ReplaceLineEndings "\n"
    match diagnosticsOf source |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, diagnostic.Code)
        // The context the view requires is why it doesn't fit, and the error is at its attribute (#3726).
        Assert.Equal(
            """It doesn't fit the host 'nanyx.browser.host/browser.host'
  expected: [Clock, Random] int -> Html(#tick | z)
  found:    [Console] int -> Html(#tick)
  it doesn't provide 'Console'""".ReplaceLineEndings "\n",
            diagnostic.Message)
        Assert.Equal(source.IndexOf "@view", diagnostic.Span.Value.Start)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"

[<Fact>]
let ``A model that leaves out a field of the state update and view take is an error at @model`` () =
    let source =
        """::host nanyx.browser.host

type State = (count: int, message: string)
type Msg = #increment

@update
def update: State, Msg -> State = { s, _ -> s with (count = s.count + 1) }
@view
def view: State -> Html(Msg) = { s -> text("{s.count}") }

@model
def start = (count = 0)
"""
    let source = source.ReplaceLineEndings "\n"
    match diagnosticsOf source |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        // Two of the parts are of one state, so the third is the one that doesn't fit (#3726).
        Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, diagnostic.Code)
        Assert.Equal(
            """It doesn't fit the defs marked `@update` and `@view`, which the host 'nanyx.browser.host/browser.host' runs it with
  expected: State
  found:    (count: int)""".ReplaceLineEndings "\n",
            diagnostic.Message)
        Assert.Equal(source.IndexOf "@model", diagnostic.Span.Value.Start)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"

[<Fact>]
let ``A view of another state than update's is an error at @view that names the parts and both types`` () =
    let source =
        """::host nanyx.browser.host

type State = (count: int, message: string)
type Msg = #increment

@update
def update: State, Msg -> State = { s, _ -> s with (count = s.count + 1) }
@view
def view: int -> Html(Msg) = { n -> text("{n}") }

@model
def start: State = (count = 0, message = "")
"""
    let source = source.ReplaceLineEndings "\n"
    match diagnosticsOf source |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, diagnostic.Code)
        Assert.Equal("Host can't run the entry point 'view'", Diagnostics.headline diagnostic)
        Assert.Equal(
            """It doesn't fit the defs marked `@update` and `@model`, which the host 'nanyx.browser.host/browser.host' runs it with
  expected: [Clock, Random] State -> Html(Msg)
  found:    int -> Html(Msg)""".ReplaceLineEndings "\n",
            diagnostic.Message)
        Assert.Equal(source.IndexOf "@view", diagnostic.Span.Value.Start)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"

[<Fact>]
let ``An update that starts tasks fits the browser host from a module of its own, though the root can't name its types`` () =
    use package =
        new TempPackage(
            [ "app.nyxp", "(package = (name = \"app\", version = \"0.1.0\", sources = [\"src/*.nyx\"]), host = (package = \"nanyx.browser.host\"))\n"
              "src/messages.nyx", "module messages\n\nexport type Msg = #go | #gone\n"
              "src/main.nyx",
              "module main\n\nimport messages as (Msg)\nimport view as view\n\ntype Model = (n: int)\n\n@model\ndef start = Model(n = 0)\n\n@update\n"
              + "def update: [Async, Later(Msg)] Model, Msg -> Model = { model, _ ->\n  later { #gone }\n  Model(n = model.n + 1)\n}\n\n@view\ndef page: Model -> Html(Msg) = { model -> view.count(model.n) }\n"
              "src/view.nyx", "module view\n\nimport messages as (Msg)\n\nexport def count: int -> Html(Msg) = { n -> button([onClick(#go)]) { text(\"{n}\") } }\n" ])
    let build = Package.build (okOf (Package.findIn (SeededPackages.user ()) package.Root))
    Assert.Empty build.Diagnostics
