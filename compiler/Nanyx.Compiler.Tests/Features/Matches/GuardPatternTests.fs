/// A guard of several parameters is a predicate on a tuple of as many items, as a match of several values matches
/// (#3720).
module Nanyx.Compiler.Tests.Features.GuardPatterns

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The code and message of the one error `source` has.
let private onlyError (source: string) =
    let diagnostic = Assert.Single (Compiler.compile source).Diagnostics
    diagnostic.Code, diagnostic.Message

[<Fact>]
let ``A guard of two parameters tests the two values a match is on`` () =
    compileClean
        """@entry
def main = {
  def r = match 1, 2
    | { < } -> "less than"
    | { a, b -> a > b } -> "greater than"
    | _ -> "something else"

  println(r)
}
"""
    |> ignore

[<Fact>]
let ``A guard of as many parameters as a tuple has items tests the tuple`` () =
    compileClean
        """def order: (int, int) -> string = { pair ->
  match pair
    | { < } -> "ascending"
    | _ -> "not"
}

def triple: (int, string, bool) -> int = { t ->
  match t
    | { n, s, b -> b and n > string.length(s) } -> 1
    | { all -> all == (0, "", false) } -> 2
    | _ -> 3
}
"""
    |> ignore

[<Fact>]
let ``A guard whose parameters are neither one nor as many as the tuple's items names both counts`` () =
    let code, message =
        onlyError
            """def f: (int, int, int) -> int = { t ->
  match t
    | { a, b -> a < b } -> 1
    | _ -> 0
}
"""
    Assert.Equal(DiagnosticCodes.GuardNotAPredicate.Code, code)
    Assert.StartsWith("This guard takes 2 parameters, but the value it tests is a tuple of 3", message)

[<Fact>]
let ``A guard of several parameters on one value that is no tuple names the value's type`` () =
    let code, message =
        onlyError
            """def f: int -> int = { n ->
  match n
    | { < } -> 1
    | _ -> 0
}
"""
    Assert.Equal(DiagnosticCodes.GuardNotAPredicate.Code, code)
    Assert.StartsWith("This guard takes 2 parameters, but the value it tests is one value, of type 'int'", message)

[<Fact>]
let ``A guard in a slot of a tuple pattern tests that slot's one value`` () =
    let code, message =
        onlyError
            """def f: (int, int, int) -> int = { t ->
  match t
    | ({ < }, _, _) -> 1
    | _ -> 0
}
"""
    Assert.Equal(DiagnosticCodes.GuardNotAPredicate.Code, code)
    Assert.StartsWith("This guard takes 2 parameters, but the value it tests is one value, of type 'int'", message)

[<Fact>]
let ``A match whose arms are all guards of several parameters is not exhaustive`` () =
    let code, _ =
        onlyError
            """def f: int, int -> string = { a, b ->
  match a, b
    | { < } -> "less"
    | { >= } -> "not less"
}
"""
    Assert.Equal(DiagnosticCodes.NonExhaustiveMatch.Code, code)
