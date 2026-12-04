/// The browser host, `nanyx.browser.host`, whose entry is a record of `init`, `update` and `view`, and which provides
/// `Clock` and `Random` and nothing else (#3682, see docs/src/content/advanced/hosts.md).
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
let ``An app of init, update and view, drawn with the prelude's elements and attributes, fits the browser host`` () =
    let source =
        """::host nanyx.browser.host

type Msg = #increment | #typed(string)

def update: (int, string), Msg -> (int, string) = { (count, name), msg ->
  match msg
    | #increment -> (count + 1, name)
    | #typed(text) -> (count, text)
}

def view: (int, string) -> Html(Msg) = { (count, name) ->
  div([class("app")], [
    input([value(name), onInput({ text -> #typed(text) })])
    button([onClick(#increment), disabled(count > 9)], [text("{name}: {count}")])
  ])
}

@entry
def main = (init = (0, ""), update = update, view = view)
"""
    Assert.Empty(diagnosticsOf (source.ReplaceLineEndings "\n"))

[<Fact>]
let ``An update that draws random numbers and reads the clock fits the browser host, which provides both`` () =
    let source =
        """::host nanyx.browser.host

import nanyx/random as random

def update: [Clock, Random] int, #roll -> int = { _, _ ->
  ignore(now())
  random.between(1, 6)
}

def view: int -> Html(#roll) = { n -> button([onClick(#roll)], [text("{n}")]) }

@entry
def main = (init = 1, update = update, view = view)
"""
    Assert.Empty(diagnosticsOf (source.ReplaceLineEndings "\n"))

[<Fact>]
let ``An entry that is a function, as the console host's is, doesn't fit the browser host`` () =
    let source = "::host nanyx.browser.host\n\n@entry\ndef main = { -> 1 }\n"
    match diagnosticsOf source |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, diagnostic.Code)
        Assert.StartsWith("It doesn't fit the host 'nanyx.browser.host/browser.host'", diagnostic.Message)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"

[<Fact>]
let ``A view that prints doesn't fit the browser host, which provides no Console`` () =
    let source =
        """::host nanyx.browser.host
::install nanyx.cli

import nanyx.cli/console as (Console, println)

def view: [Console] int -> Html(#tick) = { n ->
  println("drawing")
  text("{n}")
}

@entry
def main = (init = 0, update = { n, _ -> n + 1 }, view = view)
"""
    let source = source.ReplaceLineEndings "\n"
    match diagnosticsOf source |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, diagnostic.Code)
        // The context the field's function requires is why it doesn't fit, as it is for an entry that is a function,
        // and the error is at the field (#3726).
        Assert.Equal(
            """Its field 'view' doesn't fit the host 'nanyx.browser.host/browser.host'
  expected: [Clock, Random] int -> Html(#tick | z)
  found:    [Console] int -> Html(#tick)
  it doesn't provide 'Console'""".ReplaceLineEndings "\n",
            diagnostic.Message)
        Assert.Equal(source.LastIndexOf "view", diagnostic.Span.Value.Start)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"

[<Fact>]
let ``An init that leaves out a field of the state update and view take is the missing-field error at init`` () =
    let source =
        """::host nanyx.browser.host

type State = (count: int, message: string)
type Msg = #increment

def update: State, Msg -> State = { s, _ -> s with (count = s.count + 1) }
def view: State -> Html(Msg) = { s -> text("{s.count}") }

@entry
def main = (init = (count = 0), update = update, view = view)
"""
    let source = source.ReplaceLineEndings "\n"
    match diagnosticsOf source |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        // The host's state is `update`'s and `view`'s `State`, which `init` is checked against (#3726).
        Assert.Equal(DiagnosticCodes.TypeMismatch.Code, diagnostic.Code)
        Assert.Equal(
            """Record field mismatch: '(count: int)' vs '(count: int, message: string)', where only the second has 'message'
  in field 'init' of the entry point 'main'""".ReplaceLineEndings "\n",
            diagnostic.Message)
        Assert.Equal(source.IndexOf "(count = 0)", diagnostic.Span.Value.Start)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"

[<Fact>]
let ``A view of another state than update's is an error at view that names the field and both types`` () =
    let source =
        """::host nanyx.browser.host

type State = (count: int, message: string)
type Msg = #increment

def update: State, Msg -> State = { s, _ -> s with (count = s.count + 1) }
def view: int -> Html(Msg) = { n -> text("{n}") }

@entry
def main = (init = (count = 0, message = ""), update = update, view = view)
"""
    let source = source.ReplaceLineEndings "\n"
    match diagnosticsOf source |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, diagnostic.Code)
        Assert.Equal("Host can't run the entry point 'main'", Diagnostics.headline diagnostic)
        Assert.Equal(
            """Its field 'view' doesn't fit the host 'nanyx.browser.host/browser.host'
  expected: [Clock, Random] State -> Html(Msg)
  found:    int -> Html(Msg)""".ReplaceLineEndings "\n",
            diagnostic.Message)
        Assert.Equal(source.LastIndexOf "view", diagnostic.Span.Value.Start)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"
