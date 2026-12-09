/// A `memory` block that gives back a value of its own, a reference or a value of a type in `Memory`'s scope, is reported
/// at that value, naming its type and what to give back instead (#2894).
module Nanyx.Compiler.Tests.Features.Memory.ResultEscape

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private box =
    """import nanyx/memory

type Box(a) = [Memory] protected (value: MRef(a))

def Box.new: [Memory] = { v ->
  Box(value = MRef.new(v))
}

"""

/// The one diagnostic of `source`: its code, the text it is reported at and its message.
let private errorOf (source: string) =
    let source = source.ReplaceLineEndings "\n"
    let diagnostic = single (Compiler.compile source)
    diagnostic.Code, textAt source (spanOf diagnostic), diagnostic.Message

let private escapes = DiagnosticCodes.ScopedContextEscapes.Code

[<Fact>]
let ``A reference given back is reported at it, with MRef.get`` () =
    let source =
        box
        + """def outer = {
  memory {
    def b = Box.new(42)
    def r = b.value
    r
  }
}
"""
    Assert.Equal(
        (escapes, "r", "'r' has the type 'MRef(int)', which belongs to this 'memory' block, so it can't be given back from it: return 'MRef.get(r)' instead"),
        errorOf source)

[<Fact>]
let ``A value of a type in Memory's scope given back says to give back what it holds`` () =
    let source =
        box
        + """def outer = {
  memory {
    def b = Box.new(42)
    b
  }
}
"""
    Assert.Equal(
        (escapes, "b", "'b' has the type 'Box(int)', which belongs to this 'memory' block, so it can't be given back from it: return what it holds instead"),
        errorOf source)

[<Fact>]
let ``A lambda over a cell given back names the cell`` () =
    let source =
        """def outer = {
  memory {
    mut total = 0
    { x -> total := total + x }
  }
}
"""
    Assert.Equal(
        (escapes, "total", "The result of this 'memory' call requires its 'Memory' through the cell 'total', so it cannot leave the call: return what the cells hold instead"),
        errorOf source)
