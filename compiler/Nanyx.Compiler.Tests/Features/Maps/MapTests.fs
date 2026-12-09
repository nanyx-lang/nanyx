module Nanyx.Compiler.Tests.Features.Maps

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

[<Fact>]
let ``A map literal is a map from its keys' type to its values' type`` () =
    let source = withFinalNewline """def m = ["a" => 1, "b" => 2]
def byPoint = [(x = 1, y = 2) => [1], (x = 3, y = 4) => []]"""
    Assert.Equal<string list>([ "Map(string, int)"; "Map((x: int, y: int), list(int))" ], typesOf source [ "m"; "byPoint" ])

[<Fact>]
let ``A map literal's values of different tags are joined, as a list literal's are`` () =
    // An entry is checked against `__map`'s `(k, v)`, a tuple of variables, so the values are joined rather than the first
    // fixing what `v` is (#2882).
    let source =
        withFinalNewline """def m = ["k" => #s("a"), "v" => #n(1.0)]
def made = { r: float -> ["kind" => #s("a"), "radius" => #n(r)] }
def fromList = Map.fromList([("k", #s("a")), ("v", #n(1.0))])"""
    Assert.Equal<string list>(
        [ "Map(string, #s(string) | #n(float))"; "float -> Map(string, #s(string) | #n(float))"; "Map(string, #s(string) | #n(float))" ],
        typesOf source [ "m"; "made"; "fromList" ])

[<Fact>]
let ``Map literals of a recursive union's tags in two branches check`` () =
    let source =
        withFinalNewline """type J = #s(string) | #n(float) | #o(Map(string, J))

type Shape = #circle(float) | #rect(float, float)

def g: float, bool -> J = { r, b ->
  if b then #o(["kind" => #s("a"), "radius" => #n(r)]) else #o(["kind" => #s("b"), "width" => #n(r)])
}

def encode: Shape -> J = {
  | #circle(r) -> #o(["kind" => #s("circle"), "radius" => #n(r)])
  | #rect(w, h) -> #o(["kind" => #s("rect"), "width" => #n(w), "height" => #n(h)])
}"""
    Assert.Empty((Compiler.compile source).Diagnostics)

[<Fact>]
let ``Map(k, v) and Map(k, v) are the same type`` () =
    let source =
        normalized """def m: Map(string, int) = ["a" => 1]
def n: Map(string, int) = m
def count: Map(string, int) -> int = { x -> Map.length(x) }
def c = count(m)
"""
    Assert.Equal<string list>([ "Map(string, int)"; "Map(string, int)"; "int" ], typesOf source [ "m"; "n"; "c" ])

[<Fact>]
let ``Calling a map is a lookup, which finds the value or #notFound`` () =
    let source =
        normalized """def m = ["a" => 1]
def found = m("a")
type Shop = (prices: Map(string, float))
def price = { (shop: Shop) -> shop.prices("tea") }
"""
    Assert.Equal<string list>([ "#some(int) | #notFound"; "Shop -> #some(float) | #notFound" ], typesOf source [ "found"; "price" ])

[<Fact>]
let ``A map's functions are attached to Map, so a pipe finds them`` () =
    let source = withFinalNewline """def m = ["a" => 1] \insert("b", 2) \remove("a")
def n = m \length"""
    Assert.Equal<string list>([ "Map(string, int)"; "int" ], typesOf source [ "m"; "n" ])

[<Fact>]
let ``List.groupBy gives a map from each key to its elements`` () =
    let source = withFinalNewline """def groups = ["a", "bb", "cc"] \list.groupBy { s -> s.length }"""
    Assert.Equal<string list>([ "Map(int, list(string))" ], typesOf source [ "groups" ])

[<Fact>]
let ``A lookup with a key of another type is a mismatch`` () =
    let code, message, _ = onlyDiagnostic (withFinalNewline """def m = ["a" => 1]
def found = m(2)""")
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Contains("string", message)

[<Fact>]
let ``A key type with no equality is an error at the literal`` () =
    let code, message, _ = onlyDiagnostic "def m = [{ (x: int) -> x } => 1]\n"
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Equal("'__map' compares values of type 'int -> int', which cannot be compared: functions have no equality", message)

[<Fact>]
let ``Maps and sets can be compared with ==, and so can what holds them`` () =
    let source =
        """type Shop = (prices: Map(string, int))
def same = ["a" => 1] == ["a" => 1]
def differ = Set.fromList([1]) != Set.fromList([2])
def shops = Shop(prices = ["a" => 1]) == Shop(prices = ["a" => 1])
def generic: [Eq(k), Eq(v)] Map(k, v), Map(k, v) -> bool = { m, n -> m == n }
"""
    let source = source.ReplaceLineEndings "\n"
    Assert.Equal<string list>([ "bool"; "bool"; "bool" ], typesOf source [ "same"; "differ"; "shops" ])

[<Fact>]
let ``A map whose values are functions cannot be compared with ==`` () =
    let code, message, _ = onlyDiagnostic "def same = [1 => { (x: int) -> x }] == [1 => { (x: int) -> x }]\n"
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Equal("'Map(int, (int -> int))' cannot be compared with ==: a value it holds is a function, and functions have no equality", message)

[<Fact>]
let ``A map compared by a local function is compared by the compiler's own ==`` () =
    let local =
        """def same = {
  def local = { a, b -> a == b }
  local(["a" => 1], ["a" => 1])
}
"""
    Assert.Empty((Compiler.compile (local.ReplaceLineEndings "\n")).Diagnostics)

[<Fact>]
let ``A call generic in the types of the sets it compares is passed the == derived for them`` () =
    let source = "def count: [Eq(a)] list(Set(a)) -> int = { xs -> list.distinct(xs) \\list.length }\n"
    Assert.Equal<string list>([ "list(Set(a)) -> int" ], typesOf source [ "count" ])

[<Fact>]
let ``Maps and sets cannot be ordered, but are hashed, so they can be keys`` () =
    let code, message, _ = onlyDiagnostic (withFinalNewline """def less = ["a" => 1] < ["a" => 1]""")
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Equal("'Map(string, int)' cannot be ordered with <: maps have no order", message)
    Assert.Empty((Compiler.compile "def keyed = [Set.fromList([1]) => 1, Set.fromList([2]) => 2]\n").Diagnostics)

[<Fact>]
let ``A key whose type attaches == and no hash is an error at the literal`` () =
    let source =
        normalized """type Email = protected string
def Email.`==`: Email, Email -> bool = { a, b -> true }
def m = [Email("a") => 1]
"""
    let code, message, _ = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Equal("'__map' hashes values of type 'Email', which cannot be hashed: 'Email' defines its own ==, so its hash must agree with it: attach 'Email.hash'", message)

[<Fact>]
let ``Set(a) and Set(a) are the same type, made by the Set functions`` () =
    let source =
        normalized """def s = Set.fromList([1, 2, 2])
def t: Set(int) = s \insert(3)
def u: Set(string) = Set.empty
def n = Set.length(t)
"""
    Assert.Equal<string list>([ "Set(int)"; "Set(int)"; "Set(string)"; "int" ], typesOf source [ "s"; "t"; "u"; "n" ])

[<Fact>]
let ``An element type with no equality is an error`` () =
    let code, message, _ = onlyDiagnostic "def s = Set.fromList([{ (x: int) -> x }])\n"
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Equal("'set.fromList' compares values of type 'int -> int', which cannot be compared: functions have no equality", message)
[<Fact>]
let ``A hover shows a map and a set by their own types, not the stores they are held as`` () =
    let source =
        normalized """def m = ["a" => 1]
def s: Set(int) = [1, 2]
def entries = Map.toList(m)
"""
    Assert.Equal(Some "def m: Map(string, int)", hoverType source "m =")
    Assert.Equal(Some "def s: Set(int)", hoverType source "s:")
    Assert.Equal(Some "def entries: list((string, int))", hoverType source "entries")
