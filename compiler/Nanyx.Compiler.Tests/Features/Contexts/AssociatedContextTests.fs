module Nanyx.Compiler.Tests.Features.AssociatedContexts

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// An associated context, a context's member of kind `context`, is what an instance's members require, which the
// instance fixes as it fixes an associated type: everything its definitions require in its place (#4024).

let private walk =
    """context Walk(c) = (
  effect: context
  first: [effect] c -> int
  second: [effect] c -> int
)

type Quiet = (n: int)

type Loud = (n: int)

def Quiet.first: Quiet -> int = { q -> q.n }

def Quiet.second: Quiet -> int = { q -> q.n }

def Loud.first: Loud -> int = { l -> l.n }

def Loud.second: [Console] Loud -> int = { l ->
  println("second")
  l.n
}

def total: [Walk(c)] c -> int = { xs -> first(xs) + second(xs) }
"""

[<Fact>]
let ``a function that leaves the associated context unwritten requires the instance's where it is called`` () =
    let source = walk + "\ndef quietly: Loud -> int = { l -> total(l) }\n"
    let code, message, at = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Contains("'total' requires the context 'Console', which 'quietly' does not declare", message)
    Assert.Equal("total", at)

[<Fact>]
let ``an instance's associated context is what its definitions require together, each member allowed less`` () =
    let types =
        definedTypes (
            walk
            + """
def loud: [Console] Loud -> int = { l -> total(l) }

def quiet: Quiet -> int = { q -> total(q) }
"""
        )
    Assert.Equal("Quiet -> int", Unifier.tyToString types.["quiet"])

[<Fact>]
let ``a def that writes no type is inferred to require the instance's associated context`` () =
    let source = walk + "\ndef inferred = { (l: Loud) -> total(l) }\n\ndef quietly: Loud -> int = { l -> inferred(l) }\n"
    let code, message, at = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Contains("'inferred' requires the context 'Console', which 'quietly' does not declare", message)
    Assert.Equal("inferred", at)

[<Fact>]
let ``an associated context written only in the result goes there, and the call does not require it`` () =
    definedTypes (
        walk
        + """
def later: [Walk(c)] c -> [Walk(c), effect] () -> int = { xs -> { second(xs) } }

def made: Loud -> int = { l ->
  def thunk = later(l)
  0
}
"""
    )
    |> ignore

[<Fact>]
let ``an associated context fixed in a signature takes only instances that require no more`` () =
    let source = walk + "\ndef pure: [Walk(c, effect = [])] c -> int = { xs -> first(xs) }\n\ndef loud: [Console] Loud -> int = { l -> pure(l) }\n"
    let code, message, at = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.AssociatedTypeFixedTwice.Code, code)
    Assert.Contains("The instance 'Walk(Loud, effect = [])' requires [Console] in its associated context 'effect', which the signature fixes as []", message)
    Assert.Equal("pure", at)

[<Fact>]
let ``a signature that fixes an associated context to what the instance requires takes it`` () =
    definedTypes (
        walk
        + """
def pure: [Walk(c, effect = [])] c -> int = { xs -> first(xs) }

def loud: [Walk(c, effect = [Console]), Console] c -> int = { xs -> first(xs) }

def quiet: Quiet -> int = { q -> pure(q) }

def both: [Console] Loud, Quiet -> int = { l, q -> loud(l) + loud(q) }
"""
    )
    |> ignore

[<Fact>]
let ``an associated context named in the list is the variable the instance fixes`` () =
    definedTypes (walk + "\ndef named: [Walk(c), effect] c -> int = { xs -> first(xs) }\n\ndef loud: [Console] Loud -> int = { l -> named(l) }\n")
    |> ignore

[<Fact>]
let ``an associated context can't have a default`` () =
    let source = "context Walk(c) = (\n  effect: context = []\n  first: [effect] c -> int\n)\n"
    let code, message, _ = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.InvalidAssociatedType.Code, code)
    Assert.Contains("An associated context can't have a default", message)

[<Fact>]
let ``an associated context is fixed with a list of contexts`` () =
    let source = walk + "\ndef wrong: [Walk(c, effect = Console)] c -> int = { xs -> first(xs) }\n"
    let code, message, at = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.InvalidAssociatedType.Code, code)
    Assert.Contains("'effect' is an associated context, fixed with a list of contexts in brackets", message)
    Assert.Equal("Console", at)

[<Fact>]
let ``a memory block's Memory is not the associated context of an instance the def around it requires`` () =
    // `first` and `total` inside the block require the instance's `effect`, which is the caller's, not the block's.
    let source =
        walk
        + "\ndef inBlock: [Walk(c)] c -> int = { xs -> memory { first(xs) + total(xs) } }\n\ndef loud: [Console] Loud -> int = { l -> inBlock(l) }\n"
    definedTypes source |> ignore
    let code, message, _ = onlyDiagnostic (source + "\ndef quietly: Loud -> int = { l -> inBlock(l) }\n")
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Contains("'inBlock' requires the context 'Console', which 'quietly' does not declare", message)

[<Fact>]
let ``a signature that leaves the associated context out shows the variables of its associated types apart`` () =
    // The bare context the def requires is `effect`'s variable, named apart from `c`, not taken for another's.
    let source =
        normalized
            """context Iter(c) = (
  elem: type
  effect: context
  first: [effect] c -> elem
)

def count: [Iter(c)] c -> int = { xs ->
  first(xs)
  1
}
"""
    Assert.Equal(Some "def count: [Iter(c, effect = [a]), a] c -> int", hoverType source "count:")
