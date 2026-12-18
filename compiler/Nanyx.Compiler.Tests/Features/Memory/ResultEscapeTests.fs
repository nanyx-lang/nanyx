/// A `memory` block that gives back a value of its own, a reference or a value of a type in `Memory`'s scope, is reported
/// at that value, naming its type and what to give back instead (#2894). One that gives back a name whose def holds what
/// requires the block's `Memory` is reported at the name, where it leaves the block, with what the def holds.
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

/// The text each related location of `source`'s one diagnostic is at, with its note.
let private relatedOf (source: string) =
    let source = source.ReplaceLineEndings "\n"
    let diagnostic = single (Compiler.compile source)
    diagnostic.Related |> List.map (fun (span, note) -> textAt source span, note)

let private boxOfArray =
    """import nanyx/collections.mutable

type Box(a) = (val: a)

def c = {
  memory {
    def marray = MArray.init(3, { i -> i })
    def box = Box(val = marray)
    dbg(box)
    box
  }
}
"""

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

[<Fact>]
let ``A name given back whose def holds the block's value is reported where it leaves`` () =
    Assert.Equal(
        (escapes, "box", "'box' holds 'marray', which requires this 'memory' call's 'Memory', so 'box' cannot leave the call: return what 'marray' holds instead"),
        errorOf boxOfArray)

[<Fact>]
let ``A name given back points at where its def takes the block's value`` () =
    Assert.Equal<(string * string) list>(
        [ "marray", "'box' takes it here"
          "memory {\n    def marray = MArray.init(3, { i -> i })\n    def box = Box(val = marray)\n    dbg(box)\n    box\n  }", "the call that supplies it" ],
        relatedOf boxOfArray)

[<Fact>]
let ``A name given back whose def is a lambda over a cell names the cell`` () =
    let source =
        """def outer = {
  memory {
    mut total = 0
    def add = { x -> total := total + x }
    add
  }
}
"""
    Assert.Equal(
        (escapes, "add", "'add' holds the cell 'total', which requires this 'memory' call's 'Memory', so 'add' cannot leave the call: return what the cell 'total' holds instead"),
        errorOf source)

[<Fact>]
let ``A name in a tuple given back is reported at the name`` () =
    let source =
        """import nanyx/collections.mutable

def c = {
  memory {
    def marray = MArray.init(3, { i -> i })
    def kept = { marray }
    (kept, 1)
  }
}
"""
    Assert.Equal(
        (escapes, "kept", "'kept' holds 'marray', which requires this 'memory' call's 'Memory', so 'kept' cannot leave the call: return what 'marray' holds instead"),
        errorOf source)
