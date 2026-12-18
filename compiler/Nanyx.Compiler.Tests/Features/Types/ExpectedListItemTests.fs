/// A list literal given for a parameter's list checks its items against the element type the parameter writes, not
/// against what the arguments before it have made that type so far, so that a tag given in one argument and a value of the
/// declared union in another both fit (#3827).
module Nanyx.Compiler.Tests.Features.ExpectedListItems

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private types =
    """type Node(a) = #node(list(a), list(Node(a)))

def node: list(a), list(Node(a)) -> Node(a) = { messages, children -> #node(messages, children) }

type Msg = #start | #tick

def kids: list(Node(Msg)) = []
"""

[<Fact>]
let ``A tag in one argument and a nested call of the declared type in a list in another check together`` () =
    compileClean (
        types
        + """
def nested: Node(Msg) = node([#start], [node([], kids)])

def named: Node(Msg) = node([#start], [node([#tick], kids)])

def item: Node(Msg) = node([#start], [nested])

def tagged: Node(Msg) = node([#start], [#node([], kids)])
"""
    )
    |> ignore

[<Fact>]
let ``Runs of items around a spread take the tags of different items together`` () =
    compileClean (
        types
        + """
def spread: bool -> Node(Msg) = { shown ->
  node([], [node([#start], []), ...if shown then [node([#tick], [])] else [], node([#tick], kids)])
}
"""
    )
    |> ignore

[<Fact>]
let ``An item of another type than the tag's argument is still a type mismatch`` () =
    let source =
        types
        + """
def counts: list(Node(int)) = []

def mixed: Node(Msg) = node([#start], [node([], counts)])
"""
    let code, _ = singleError source
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
