/// A lazy value whose function can reach the lazy value itself is NYX0337, at the reference (#3903): worked out, it
/// would hold the cell that holds it, a cycle counting never frees.
module Nanyx.Compiler.Tests.Features.LazySelfReference

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private stream = "type Stream = protected (head: int, tail: Lazy(Stream))\n\n"

/// Each diagnostic of `source`: its code, the text it is reported at and its message.
let private errorsOf (source: string) =
    let source = normalized source
    (Compiler.compile source).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, textAt source (spanOf diagnostic), diagnostic.Message)

let private selfReference = DiagnosticCodes.LazySelfReference.Code

let private refersToItself (name: string) =
    $"The function of the lazy value '{name}' refers to '{name}' itself, so once worked out it would hold the cell that holds it, and reading it while it is worked out would never end: make the recursion go through a function or a `seq`"

[<Fact>]
let ``A local rec lazy value that names itself is an error at the name`` () =
    let source =
        stream
        + """def f = {
  rec ones = lazy { Stream(head = 1, tail = ones) }
  ones
}"""
    Assert.Equal<(string * string * string) list>([ selfReference, "ones", refersToItself "ones" ], errorsOf source)

[<Fact>]
let ``A top-level lazy value that reads itself is this error, not an initialisation cycle`` () =
    let source = stream + "def ones = lazy { Stream(head = 1, tail = ones) }"
    Assert.Equal<(string * string * string) list>([ selfReference, "ones", refersToItself "ones" ], errorsOf source)

[<Fact>]
let ``A top-level lazy value that reaches itself through a function names the function`` () =
    let source =
        stream
        + """def ones = lazy { mk() }

def mk = { -> Stream(head = 1, tail = ones) }"""
    Assert.Equal<(string * string * string) list>(
        [ selfReference,
          "mk",
          "The function of the lazy value 'ones' reaches 'ones' through 'mk', so once worked out it would hold the cell that holds it, and reading it while it is worked out would never end: make the recursion go through a function or a `seq`" ],
        errorsOf source)

[<Fact>]
let ``Two top-level lazy values that read each other are each an error`` () =
    let source =
        """def a: Lazy(int) = lazy { Lazy.value(b) + 1 }

def b: Lazy(int) = lazy { Lazy.value(a) + 1 }"""
    let errors = errorsOf source
    Assert.Equal<(string * string) list>([ selfReference, "b"; selfReference, "a" ], errors |> List.map (fun (code, at, _) -> code, at))

[<Fact>]
let ``A lazy value that reads another lazy value is fine`` () =
    let source =
        """def two = lazy { 2 }

def four = lazy { Lazy.value(two) * 2 }

def f = {
  rec count = { n -> if n == 0 then lazy { 0 } else lazy { Lazy.value(count(n - 1)) + 1 } }
  count(3)
}"""
    Assert.Empty(errorsOf source)
