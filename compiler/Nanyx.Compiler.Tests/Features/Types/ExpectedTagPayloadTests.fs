/// A tag's payload is checked against what the tag holds in the union expected of it: a def's declared type, and a
/// lambda's declared result, so that a list in it of different tags of the union is a list of the union (#3678).
module Nanyx.Compiler.Tests.Features.ExpectedTagPayloads

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private types =
    """type T = #x | #y
type V(t) = #node(list(t), list(V(t)))
"""

[<Fact>]
let ``A tag a def's lambda gives back takes its payload's type from the declared result`` () =
    compileClean (
        types
        + """
def atTop: V(T) = #node([], [#node([#x], []), #node([#y], [])])

def inLambda: int -> V(T) = { n -> #node([], [#node([#x], []), #node([#y], [])]) }

def inBlock: int -> V(T) = { n ->
  def first = #node([#x], [])
  #node([#x, #y], [first, #node([#y], [])])
}
"""
    )
    |> ignore

[<Fact>]
let ``A tag a lambda gives back whose payload holds a tag the union doesn't have is a type mismatch`` () =
    let source =
        types
        + """
def h: int -> V(T) = { n -> #node([], [#node([#z], [])]) }
"""
    let code, _ = singleError source
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
