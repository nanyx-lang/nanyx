module Nanyx.Compiler.Tests.Features.StructuralMismatch

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// #3729: a mismatch inside a record, a tuple, a tag's payload or a function says where it is, a record is written by the
// name of its type, the fields that differ are listed, and two fields of one value that make a variable two types are
// both named.

let private state =
    """type State = (count: int, message: string)

def step: State -> State = { s -> s }
"""

[<Fact>]
let ``Two fields that make a variable two types are both named, at the literal that is wrong`` () =
    let source =
        normalized (
            state
            + """def apply: (init: a, step: a -> a) -> a = { r -> r.step(r.init) }
def a = apply((init = (count = 0), step = step))
"""
        )
    Assert.Equal(
        (DiagnosticCodes.TypeMismatch.Code,
         "field 'init' makes 'α' a '(count: int)', but the input of field 'step' makes it a 'State': '(count: int)' has no 'message: string'",
         "(count = 0)"),
        onlyDiagnostic source
    )

[<Fact>]
let ``Two fields neither of which is written out are reported at the first, with the second related`` () =
    let source =
        normalized (
            state
            + """def apply: (init: a, step: a -> a) -> a = { r -> r.step(r.init) }
def start = (count = 0)
def a = apply((init = start, step = step))
"""
        )
    let diagnostic = Assert.Single (Compiler.compile source).Diagnostics
    let text = normalized source
    Assert.Equal("start", textAt text (spanOf diagnostic))
    let related = Assert.Single diagnostic.Related
    Assert.Equal(("step", "the input of field 'step' is here"), (textAt text (fst related), snd related))

[<Fact>]
let ``A record whose field lacks one says which field, from the outside in`` () =
    let source =
        normalized (
            state
            + """def takes: (init: State, step: State -> State) -> int = { _ -> 1 }
def b = (init = (count = 0), step = step)
def c = takes(b)
"""
        )
    Assert.Equal(
        (DiagnosticCodes.TypeMismatch.Code, "in field 'init': '(count: int)' has no 'message: string'", "b"),
        onlyDiagnostic source
    )

[<Fact>]
let ``A mismatch in a nested record names the dotted path to it`` () =
    let source =
        normalized
            """type Point = (x: int, y: int)
type Shape = (origin: Point, name: string)
type Scene = (shape: Shape)

def raw = (shape = (origin = (x = 1, y = "two"), name = "s"))
def scene: Scene = raw
"""
    let code, message, _ = onlyDiagnostic source
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "in field 'shape.origin.y': 'string' vs 'int'"), (code, message))

[<Fact>]
let ``A mismatch in a tag's payload says it is in the payload`` () =
    let source =
        normalized
            """type Point = (x: int, y: int)

def wrap: #ok(Point) -> int = { _ -> 1 }
def p = (x = 1, y = "no")
def w = wrap(#ok(p))
"""
    let code, message, _ = onlyDiagnostic source
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "in field 'y' of the payload of '#ok': 'string' vs 'int'"), (code, message))

[<Fact>]
let ``A record is written by the name of its type`` () =
    let diagnostic = Assert.Single (Compiler.compile "type Point = (x: int, y: int)\ndef p: Point = (x = 1, y = 2, z = 3)\n").Diagnostics
    Assert.Equal("'Point' has no 'z: int'", diagnostic.Message)

[<Fact>]
let ``Fields missing, extra and of the wrong type are each listed`` () =
    let source =
        normalized
            """def mixed: (a: int, b: string, c: bool) -> int = { _ -> 1 }
def given = (a = "no", b = 1, d = true)
def x = mixed(given)
"""
    let _, message, _ = onlyDiagnostic source
    Assert.Equal(
        "'(a: string, b: int, d: bool)' has no 'c: bool', and '(a: int, b: string, c: bool)' has no 'd: bool', and 'a' is 'string' vs 'int' and 'b' is 'int' vs 'string'",
        message
    )

[<Fact>]
let ``A long list of fields is cut short with how many more there are`` () =
    let source =
        normalized
            """def many: (a: int, b: int, c: int, d: int, e: int, f: int) -> int = { _ -> 1 }
def m = many((z = 1))
"""
    let _, message, _ = onlyDiagnostic source
    Assert.StartsWith("'(z: int)' has no 'a: int', 'b: int', 'c: int', 'd: int' and 2 more, and ", message)
