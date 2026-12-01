module Nanyx.Compiler.Tests.Features.TableLiterals

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// Table literals (#1255): `[| name | age | ... |]` is a list literal of records, so it is typed as one.

[<Fact>]
let ``A table literal is a list of records of its header's fields`` () =
    let source =
        """
def namesAndAges =
  [| name     | age |
   | "Alex"   | 22  |
   | "Taylor" | 30  |
   | "Sam"    | 28  |
   | "Morgan" | 45  |]
"""
    let typed = compileClean (normalized source)
    Assert.Equal("list(name: string, age: int)", Unifier.tyToDisplayString Ascii typed.Types.["namesAndAges"])

[<Fact>]
let ``A table literal takes the type it is declared as`` () =
    let source =
        """
type Stock = (ticker: string, price: float)

def stocks: list(Stock) =
  [| ticker | price  |
   | "GOOG" | 505.24 |
   | "YHOO" | 27.38  |]

def prices: Array((ticker: string, price: float)) = [| ticker | price |
 | "CNET" | 8.62  |]
"""
    let typed = compileClean (normalized source)
    Assert.Equal("list(Stock)", Unifier.tyToDisplayString Ascii typed.Types.["stocks"])
    Assert.Equal("array(ticker: string, price: float)", Unifier.tyToDisplayString Ascii typed.Types.["prices"])

let private stock = "type Stock = (ticker: string, price: float = 0.0, note?: string)\n"

[<Fact>]
let ``A blank cell leaves its field out, so the field takes its default, or none where it is optional`` () =
    let source =
        stock
        + """
def stocks: list(Stock) =
  [| ticker | price  | note    |
   | "GOOG" |        | "tech"  |
   | "YHOO" | 27.38  |         |]
"""
    compileClean (normalized source) |> ignore

[<Fact>]
let ``A blank cell for a field with no default is a missing field`` () =
    let source =
        stock
        + """
def stocks: list(Stock) =
  [| ticker | price  |
   | "GOOG" | 505.24 |
   |        | 27.38  |]
"""
    let code, at = singleError (normalized source)
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Equal("""|        | 27.38  |""", at)
