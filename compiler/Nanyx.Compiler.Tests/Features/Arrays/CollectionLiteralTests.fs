module Nanyx.Compiler.Tests.Features.CollectionLiterals

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// Square-bracket literals of any type with a `fromArray` (#1543): `[1, 2]` where an `Array(int)` is expected, and
// `Array[1, 2]`. NYX0257 for a type with none (NYX0109 for a name that is no type in scope), NYX0258 for a spread of something that can't be iterated (#1869).
// A literal of a type variable with `FromArray` is built through it (#1867).

let private codes (source: string) =
    (Compiler.compile (normalized source)).Diagnostics |> List.map _.Code

[<Fact>]
let ``A literal's type is the expected type, the type named before it, or a list`` () =
    let source =
        """
def a: Array(int) = [1, 2]
def b = Array[1, 2]
def s = Set[1, 2]
def m = Map["a" => 1]
def l = [1, 2]
def e = []
def n = ["a" => 1]
"""
    let typed = compileClean (normalized source)
    let typeOf = asciiTypeIn typed
    Assert.Equal("array(int)", typeOf "a")
    Assert.Equal("array(int)", typeOf "b")
    Assert.Equal("Set(int)", typeOf "s")
    Assert.Equal("Map(string, int)", typeOf "m")
    Assert.Equal("list(int)", typeOf "l")
    Assert.Equal("list(undefined)", typeOf "e")
    Assert.Equal("Map(string, int)", typeOf "n")

[<Fact>]
let ``A literal written under a typed def's = takes the declared type`` () =
    let source =
        """
type Stock = (name: string, count: int)

def a: Array(int) =
  [1, 2]

def m: Map(string, int) =
  ["a" => 1]

def s: Set(int) =
  def first = 1
  [first, 2]

def stocks: Array(Stock) =
  [| name    | count |
   | "bolts" | 3     |]
"""
    let typed = compileClean (normalized source)
    let typeOf = asciiTypeIn typed
    Assert.Equal("array(int)", typeOf "a")
    Assert.Equal("Map(string, int)", typeOf "m")
    Assert.Equal("Set(int)", typeOf "s")
    Assert.Equal("array(Stock)", typeOf "stocks")

[<Fact>]
let ``An expected type with no fromArray is an error at the literal`` () =
    let source =
        """
type Bag = protected (items: list(int))

def bag: Bag = [1, 2]
"""
    let source = normalized source
    let diagnostic = Assert.Single (Compiler.compile source).Diagnostics
    Assert.Equal(DiagnosticCodes.NoFromArray.Code, diagnostic.Code)
    Assert.StartsWith("'Bag' has no `fromArray`, so a square-bracket literal can't build one", diagnostic.Message)
    Assert.Equal(source.IndexOf "[1, 2]", diagnostic.Span.Value.Start)

[<Fact>]
let ``A name before the brackets with no fromArray is an error at the name`` () =
    let source =
        """
type Bag = protected (items: list(int))

def bag = Bag[1, 2]
"""
    let source = normalized source
    let diagnostic = Assert.Single (Compiler.compile source).Diagnostics
    Assert.Equal(DiagnosticCodes.NoFromArray.Code, diagnostic.Code)
    Assert.Equal(source.IndexOf "Bag[", diagnostic.Span.Value.Start)
    Assert.Equal(source.IndexOf "Bag[" + 3, diagnostic.Span.Value.End)

[<Fact>]
let ``A name before the brackets that is no type in scope is an unknown type, not one with no fromArray`` () =
    let source = normalized "def items = MArray[0]\n"
    let diagnostic = Assert.Single (Compiler.compile source).Diagnostics
    Assert.Equal(DiagnosticCodes.UnknownType.Code, diagnostic.Code)
    Assert.StartsWith("'MArray' is not in scope, and 'MArray' is defined in", diagnostic.Message)
    Assert.Equal(source.IndexOf "MArray[", diagnostic.Span.Value.Start)
    Assert.Equal(source.IndexOf "MArray[" + 6, diagnostic.Span.Value.End)

[<Fact>]
let ``A spread of a record is an error at the record`` () =
    let source =
        """
def p = (x = 1, y = 2)
def a = Array[...p, 3]
"""
    let source = normalized source
    let diagnostic = Assert.Single (Compiler.compile source).Diagnostics
    Assert.Equal(DiagnosticCodes.InvalidCollectionSpread.Code, diagnostic.Code)
    Assert.Equal(source.IndexOf "...p" + 3, diagnostic.Span.Value.Start)

[<Fact>]
let ``A list literal that is only a spread of a record is an error at the record`` () =
    let source =
        """
def r = (a = 1)
def xs = [...r]
"""
    let source = normalized source
    let diagnostic = Assert.Single (Compiler.compile source).Diagnostics
    Assert.Equal(DiagnosticCodes.InvalidCollectionSpread.Code, diagnostic.Code)
    Assert.Equal(source.IndexOf "...r" + 3, diagnostic.Span.Value.Start)

[<Fact>]
let ``A spread of a type with no loop names the spread and the missing definition`` () =
    let source =
        """
type Point = protected (x: int, y: int)

def a = [0, ...Point(x = 1, y = 2)]
"""
    let diagnostic = Assert.Single (Compiler.compile (normalized source)).Diagnostics
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, diagnostic.Code)
    Assert.Contains("Spreading a value of type 'Point' into a collection literal", diagnostic.Message)
    Assert.Contains("'Point.begin' and 'Point.step' are not defined", diagnostic.Message)

[<Fact>]
let ``A list literal that spreads a set is a list of its elements`` () =
    let types = (Compiler.compile (normalized "def s = Set[1, 2]\ndef xs = [...s, 3]\n")).Typed.Value.Types
    Assert.Equal("list(int)", Unifier.tyToString types.["xs"])

[<Fact>]
let ``A fromArray that requires a context makes the literal require it`` () =
    let source =
        """
import nanyx/collections.mutable

def outside = MStack[1, 2]
"""
    Assert.Equal<string list>([ DiagnosticCodes.MissingContextMembers.Code ], codes source)

[<Fact>]
let ``A literal builds the type a lambda's result, a record field and a spread's def expect`` () =
    // Not only a def's written type and a call's parameter (#1868).
    let source =
        """
type Box = (xs: Array(int))
def mk: () -> Array(int) = { -> [1, 2] }
def mkBlock: int -> Array(int) = { n ->
  def m = n
  [m, 2]
}
def apply: (int -> Array(int)) -> Array(int) = { f -> f(1) }
def applied = apply({ n -> [n] })
def box: Box = (xs = [1, 2])
def ys = [1, 2]
def spread: Array(int) = [...ys]
"""
    let typeOf = asciiTypeIn (compileClean (normalized source))
    Assert.Equal("() -> array(int)", typeOf "mk")
    Assert.Equal("int -> array(int)", typeOf "mkBlock")
    Assert.Equal("array(int)", typeOf "applied")
    Assert.Equal("Box", typeOf "box")
    Assert.Equal("array(int)", typeOf "spread")

[<Fact>]
let ``A literal ending a lambda whose result is a type variable stays a list`` () =
    let typeOf = asciiTypeIn (compileClean "def mk = { -> [1, 2] }\n")
    Assert.Equal("() -> list(int)", typeOf "mk")

[<Fact>]
let ``A range alone in a literal is its values, of the type the literal builds`` () =
    let source =
        normalized """def xs = [1..5]
def a = Array[1..3]
def s = Set[1..3]
def built: Array(int) = [1..3]
def counted = seq[1..3]
"""
    Assert.Equal<string list>(
        [ "list(int)"; "array(int)"; "Set(int)"; "array(int)"; "seq(int)" ],
        typesOf source [ "xs"; "a"; "s"; "built"; "counted" ])

[<Fact>]
let ``A range beside other items in a literal is NYX0336, at the range`` () =
    let cases =
        [ "def xs = [0, 2..4]\n", "2..4"
          "def xs = { ys: list(int) -> [1..5, ...ys] }\n", "1..5"
          "def xs = Array[2..4, 9]\n", "2..4" ]
    for source, range in cases do
        let code, _, text = onlyDiagnostic (normalized source)
        Assert.Equal(DiagnosticCodes.RangeBesideItems.Code, code)
        Assert.Equal(range, text)

[<Fact>]
let ``A set and an array of tags with a spread take the union expected`` () =
    // The runs of items around the spread are lists of the union, not of their own tags (#3551).
    let source =
        """
def flags: list(#read | #write) -> Set(#read | #write) = { more -> [#read, ...more, #read] }
def modes: list(#read | #write) -> Array(#read | #write) = { more -> [#read, ...more, #write] }
"""
    let typeOf = asciiTypeIn (compileClean (normalized source))
    Assert.Equal("list(#read | #write) -> Set(#read | #write)", typeOf "flags")
    Assert.Equal("list(#read | #write) -> array(#read | #write)", typeOf "modes")

[<Fact>]
let ``A tag the union doesn't have beside a spread in a set is a type mismatch at the tag`` () =
    let source = "def flags: list(#read | #write) -> Set(#read | #write) = { more -> [#read, ...more, #exec] }\n"
    let code, _, text = onlyDiagnostic (normalized source)
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Equal("#exec", text)

[<Fact>]
let ``A literal of a type variable with FromArray builds whichever type the function is called at`` () =
    let source =
        """
type Bag = (items: list(int))

def Bag.fromArray: array(int) -> Bag = { xs -> Bag(items = list.fromArray(xs)) }

def pair: [FromArray(c)] item, item -> c = { x, y -> [x, y] }
def entries: [FromArray(c, item = (k, v))] k, v -> c = { k, v -> [k => v] }
def around: [FromArray(c)] item, list(item) -> c = { x, xs -> [x, ...xs, x] }

def s: Set(int) = pair(1, 2)
def l: list(string) = pair("a", "b")
def b: Bag = pair(3, 4)
def m: Map(string, int) = entries("a", 1)
def a: Array(int) = around(0, [1, 2])
"""
    let typeOf = asciiTypeIn (compileClean (normalized source))
    Assert.Equal("item, item -> c", typeOf "pair")
    Assert.Equal("Set(int)", typeOf "s")
    Assert.Equal("list(string)", typeOf "l")
    Assert.Equal("Bag", typeOf "b")
    Assert.Equal("Map(string, int)", typeOf "m")
    Assert.Equal("array(int)", typeOf "a")

[<Fact>]
let ``A literal of a type variable without FromArray stays a list`` () =
    let source =
        """
def same: a -> a = { x -> x }
def l = same([1, 2])
def m = same(["a" => 1])
"""
    let typeOf = asciiTypeIn (compileClean (normalized source))
    Assert.Equal("list(int)", typeOf "l")
    Assert.Equal("Map(string, int)", typeOf "m")

[<Fact>]
let ``Requiring FromArray of a type with no fromArray is NYX0205, naming the fromArray to attach`` () =
    let source =
        """
type Point = (x: int, y: int)

def pair: [FromArray(c)] item, item -> c = { x, y -> [x, y] }

def p: Point = pair(1, 2)
"""
    let code, message, text = onlyDiagnostic (normalized source)
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Contains("'Point.fromArray' is not defined", message)
    Assert.Equal("pair", text)

[<Fact>]
let ``Items of another type than the fromArray takes are NYX0205 at the call`` () =
    let source =
        """
def pair: [FromArray(c)] item, item -> c = { x, y -> [x, y] }

def s: Set(int) = pair("a", "b")
"""
    let code, message, text = onlyDiagnostic (normalized source)
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Contains("FromArray(Set(int), item = string)", message)
    Assert.Equal("pair", text)

[<Fact>]
let ``An item of another type than the item FromArray fixes is a type mismatch at the item`` () =
    let source = "def ints: [FromArray(c, item = int)] int -> c = { n -> [n, \"two\"] }\n"
    let code, _, text = onlyDiagnostic (normalized source)
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Equal("\"two\"", text)
