module Nanyx.Compiler.Tests.Features.ProtectedContextMatching

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A plain context matches any context with its members, but a protected or private one matches only itself (#1443):
// otherwise another context with the same members could be loaded in its place.

let private forged (declaration: string) =
    $"""{declaration}
context Fake = (commit: () -> ())

def needsTx: [Tx] () -> () = {{ commit() }}

def main = {{
  use Fake(commit = {{ () }})
  needsTx()
}}
"""

[<Fact>]
let ``Another context with the same members does not serve for a protected one`` () =
    let result = Compiler.compile ((forged "context Tx = protected (commit: () -> ())").ReplaceLineEndings "\n")
    let diagnostic = Assert.Single result.Diagnostics
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, diagnostic.Code)
    Assert.Equal(
        "'needsTx' requires the context 'Tx', which is not available here: 'Tx' is protected, so only an instance its own module makes serves for it, not another context with the same members",
        diagnostic.Message)

[<Fact>]
let ``The error is at the call that requires the protected context`` () =
    let code, text = singleError ((forged "context Tx = protected (commit: () -> ())").ReplaceLineEndings "\n")
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Equal("needsTx", text)

[<Fact>]
let ``Another context with the same members does not serve for a private one`` () =
    let result = Compiler.compile ((forged "context Tx = private (commit: () -> ())").ReplaceLineEndings "\n")
    let diagnostic = Assert.Single result.Diagnostics
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, diagnostic.Code)
    Assert.Contains("'Tx' is private", diagnostic.Message)

[<Fact>]
let ``Another context with the same members does not serve for a scoped one`` () =
    let code, _ = singleError ((forged "scoped context Tx = protected (commit: () -> ())").ReplaceLineEndings "\n")
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)

[<Fact>]
let ``A protected context's own instance serves for it`` () =
    compileClean (
        """context Tx = protected (commit: () -> ())

def needsTx: [Tx] () -> () = { commit() }
def viaTx: [Tx] () -> () = { needsTx() }

def main = {
  use Tx(commit = { () })
  needsTx()
}
"""
            .ReplaceLineEndings "\n")
    |> ignore

[<Fact>]
let ``A protected context serves for a plain one whose members it has`` () =
    compileClean (
        """context Tx = (commit: () -> ())
context Strong = protected (commit: () -> ())

def needsTx: [Tx] () -> () = { commit() }
def viaStrong: [Strong] () -> () = { needsTx() }

def main = {
  use Strong(commit = { () })
  needsTx()
}
"""
            .ReplaceLineEndings "\n")
    |> ignore

// The same holds for a context with parameters: neither another context with the same members nor definitions attached
// to a type outside its module serve for it (#4008).

let private forgedWithParameters (declaration: string) (forgery: string) =
    $"""module db =
  export {declaration}

  export def pass: [Gate(a)] a -> a = {{ x -> open(x) }}

import db

{forgery}
"""
        .ReplaceLineEndings "\n"

let private fakeContext =
    """context Fake(a) = (open: a -> a)

def main = {
  use Fake(int)(open = { x -> x + 1000 })
  pass(1)
}"""

let private assertForged (kind: string) (source: string) =
    let result = Compiler.compile source
    let diagnostic = Assert.Single result.Diagnostics
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, diagnostic.Code)
    Assert.Equal(
        $"'pass' requires the context 'db.Gate(int)', which is not loaded here: 'db.Gate' is {kind}, so only an instance its own module makes serves for it, not another context with the same members or definitions attached to a type",
        diagnostic.Message)

[<Fact>]
let ``Another context with the same members does not serve for a private one with parameters`` () =
    assertForged "private" (forgedWithParameters "context Gate(a) = private (open: a -> a)" fakeContext)

[<Fact>]
let ``Another context with the same members does not serve for a protected one with parameters`` () =
    assertForged "protected" (forgedWithParameters "context Gate(a) = protected (open: a -> a)" fakeContext)

[<Fact>]
let ``Another context with the same members does not serve for a scoped one with parameters`` () =
    assertForged "private" (forgedWithParameters "scoped context Gate(a) = private (open: a -> a)" fakeContext)

[<Fact>]
let ``A definition attached to a type does not serve for a private context with parameters`` () =
    let forgery =
        """def int.open: int -> int = { x -> x + 1000 }

def main = { pass(1) }"""
    assertForged "private" (forgedWithParameters "context Gate(a) = private (open: a -> a)" forgery)

[<Fact>]
let ``A protected context with parameters is served by its own module's instance`` () =
    compileClean (
        """module db =
  export context Gate(a) = protected (open: a -> a)

  export def pass: [Gate(a)] a -> a = { x -> open(x) }

  export def run: () -> int = {
    use Gate(open = { x -> x + 1 })
    pass(1)
  }

import db

def main = { run() }
"""
            .ReplaceLineEndings "\n")
    |> ignore
