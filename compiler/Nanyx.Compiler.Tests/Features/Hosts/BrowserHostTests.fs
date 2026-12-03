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
    match diagnosticsOf (source.ReplaceLineEndings "\n") |> List.filter Diagnostics.isError with
    | [ diagnostic ] ->
        Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, diagnostic.Code)
        // The context a function of the record requires is why it doesn't fit, as it is for an entry that is a function.
        Assert.Equal(
            """It doesn't fit the host 'nanyx.browser.host/browser.host'
  expected: (init: a, update: ([Async, Clock, Http, Random, Later(b)] (a, b) -> a), view: ([Clock, Random] a -> Html(b)))
  found:    (init: int, update: ((int, c) -> int), view: ([Console] int -> Html(#tick)))
  it doesn't provide 'Console'""".ReplaceLineEndings "\n",
            diagnostic.Message)
    | diagnostics -> Assert.Fail $"Expected one error, got %A{diagnostics}"
