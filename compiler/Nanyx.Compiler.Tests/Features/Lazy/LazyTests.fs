/// `Lazy(a)`'s types: its function is pure, so that reading it changes nothing a program can observe (see "Lazy
/// values" in the docs' work in progress).
module Nanyx.Compiler.Tests.Features.Lazy

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``A lazy value needs no context to make or read`` () =
    let source =
        """def index: string -> Lazy(int) = { s -> Lazy.of { string.length(s) } }

def length: Lazy(int) -> int = { index -> Lazy.value(index) }"""
    Assert.Empty((Compiler.compile (normalized source)).Diagnostics)

[<Fact>]
let ``A lazy value's function that requires a context is NYX0227`` () =
    let source =
        """def greeting = { name ->
  Lazy.of {
    println(name)
    1
  }
}"""
    let code, text = singleError (normalized source)
    Assert.Equal(DiagnosticCodes.ContextsNotAllowed.Code, code)
    Assert.StartsWith("{\n    println", text)

[<Fact>]
let ``A lazy value's function can't capture a mutable reference, so it can't take one out of its memory block`` () =
    let source =
        """import nanyx/memory

def escaped = { n ->
  memory {
    def r = MRef.new(n)
    Lazy.of { r }
  }
}"""
    let code, text = singleError (normalized source)
    Assert.Equal(DiagnosticCodes.ContextsNotAllowed.Code, code)
    Assert.Equal("{ r }", text)
