module Nanyx.Compiler.Tests.Features.BoundedTypes

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// `type [Num(a)] Length(a) = (base: a)`: a type whose parameters must have the contexts of its bound (NYX0326, NYX0327).

let private length =
    """
type [Num(a)] Length(a) = (base: a)
"""

let private codesOf (source: string) =
    (Compiler.compile (normalized source)).Diagnostics |> List.map _.Code

[<Fact>]
let ``A bounded type is made, written and read at arguments within its bound`` () =
    let source =
        length
        + """
def twice: Length(int) -> Length(int) = { l -> Length(base = l.base * 2) }

def half: Length(float) -> float = { l -> l.base / 2.0 }
"""
    Assert.Empty(codesOf source)

[<Fact>]
let ``A signature that names a bounded type at a type variable requires its bound without writing it`` () =
    let source =
        length
        + """
def total: Length(a), list(Length(a)) -> Length(a) = { first, ls ->
  Length(base = ls \fold(first.base, { acc, l -> acc + l.base }))
}

def Length.add: Length(a), Length(a) -> Length(a) = { x, y -> Length(base = x.base + y.base) }

def make: a -> Length(a) = { x -> (base = x) }

def written: [Num(a)] Length(a) -> a = { l -> l.base * l.base }
"""
    Assert.Empty(codesOf source)
    // Without the bound, `+` on an `a` is a missing context.
    let unbounded = "type Length(a) = (base: a)\n\ndef add: Length(a), Length(a) -> a = { x, y -> x.base + y.base }\n"
    Assert.Equal<string list>([ DiagnosticCodes.MissingContextMembers.Code ], codesOf unbounded |> List.distinct)

[<Fact>]
let ``A type that holds a bounded type at its own parameter has that type's bound`` () =
    let source =
        length
        + """
type Span(a) = (start: Length(a), end: Length(a))

def width: Span(a) -> a = { s -> s.end.base - s.start.base }
"""
    Assert.Empty(codesOf source)
    let diagnostic = Assert.Single (Compiler.compile (normalized (source + "\ndef f: Span(string) -> () = { s -> () }\n"))).Diagnostics
    Assert.Equal(DiagnosticCodes.TypeArgumentOutsideBound.Code, diagnostic.Code)
    Assert.StartsWith("This type writes 'Span' at string, which has no instance of 'Num' of its own", diagnostic.Message)

[<Fact>]
let ``A bounded type at a type with the compiler's own instance and no attached member is within its bound`` () =
    // `char` attaches no `==` or `compare`: asking whether its parts have their own once asked about `char` forever.
    let source = """
type [Ord(a)] Ordered(a) = (value: a)
type [Eq(a)] Compared(a) = (value: a)

def f: Ordered(char), Compared(char), Interval(char) -> bool = { o, c, i -> true }
"""
    Assert.Empty(codesOf source)
    let diagnostic = Assert.Single (Compiler.compile (normalized (source + "\ndef g: Ordered(int -> int) -> () = { o -> () }\n"))).Diagnostics
    Assert.Equal(DiagnosticCodes.TypeArgumentOutsideBound.Code, diagnostic.Code)

[<Fact>]
let ``A type written with an argument outside its type's bound is an error at the type`` () =
    let source = length + "\ndef f: Length(string) -> string = { l -> l.base }\n"
    let diagnostic = Assert.Single (Compiler.compile (normalized source)).Diagnostics
    Assert.Equal(DiagnosticCodes.TypeArgumentOutsideBound.Code, diagnostic.Code)
    Assert.Equal(
        "This type writes 'Length' at string, which has no instance of 'Num' of its own: `type [Num(a)] Length(a)` requires `Num(a)` of the type itself, and a `use` can't supply it",
        diagnostic.Message
    )

[<Fact>]
let ``Constructing a bounded type at an argument outside its bound is an error at the call`` () =
    let source = length + "\ndef f = { -> Length(base = \"x\") }\n"
    Assert.Equal<string list>([ DiagnosticCodes.TypeArgumentOutsideBound.Code ], codesOf source)

[<Fact>]
let ``A bound applied to none of the type's parameters is an error, so it can't hand a context to the type's values`` () =
    let source =
        """
type [Console] Hide(a) = (secretlyPrintln: a -> ())
"""
    let diagnostic = Assert.Single (Compiler.compile (normalized source)).Diagnostics
    Assert.Equal(DiagnosticCodes.InvalidTypeBound.Code, diagnostic.Code)
    Assert.StartsWith("`Console` names none of 'Hide''s parameters", diagnostic.Message)

[<Fact>]
let ``A bound gives the type's body nothing: a field's function can't use the bound's context`` () =
    let source =
        """
type [Num(a)] Doubler(a) = (double: a -> a)

def doubler: Doubler(int) = Doubler(double = { x -> x * 2 })
"""
    Assert.Empty(codesOf source)
    // The field's function requires nothing, whatever the bound: one that prints isn't one.
    let printing =
        """
type [Num(a)] Shout(a) = (shout: a -> ())

def shout: Shout(int) = Shout(shout = { x -> println(x) })
"""
    Assert.Equal<string list>([ DiagnosticCodes.ContextsNotAllowed.Code ], codesOf printing)

[<Fact>]
let ``A bound takes the instance a type gives itself, and not one a use loads, which could have effects`` () =
    let source =
        """
context Labelled(k) = (label: k -> string)

type Box = protected (n: int)

def Box.label: Box -> string = { b -> "box {b.n}" }

type [Labelled(k)] Shelf(k) = (key: k)

def good: Shelf(Box) = Shelf(key = Box(n = 1))

def bad = { ->
  use Labelled(int)(label = { k -> "#{k}" })
  Shelf(key = 1)
}
"""
    let diagnostic = Assert.Single (Compiler.compile (normalized source)).Diagnostics
    Assert.Equal(DiagnosticCodes.TypeArgumentOutsideBound.Code, diagnostic.Code)
    Assert.Equal(Some ((normalized source).IndexOf "Shelf(key = 1)"), diagnostic.Span |> Option.map _.Start)

[<Fact>]
let ``A bound names a context, applied to as many of the type's own parameters as it takes`` () =
    Assert.Equal<string list>([ DiagnosticCodes.InvalidTypeBound.Code ], codesOf "type [Nope(a)] T(a) = (x: a)\n")
    Assert.Equal<string list>([ DiagnosticCodes.InvalidTypeBound.Code ], codesOf "type [Num(b)] T(a) = (x: a)\n")
    Assert.Equal<string list>([ DiagnosticCodes.InvalidTypeBound.Code ], codesOf "type [Num(a, b)] T(a, b) = (x: a, y: b)\n")
