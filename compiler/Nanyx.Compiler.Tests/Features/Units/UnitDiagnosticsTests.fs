module Nanyx.Compiler.Tests.Features.UnitDiagnostics

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// #3743: a plain number where a measured value is expected, or the other way round, is reported at the expression that
// has it, says what was expected of it there, and how to make one the other, with a fix that does it.

let private money =
    """dimension GBP(int)
@baseUnit unit gbp: GBP
"""

let private time =
    """dimension Time(int)
@baseUnit unit ms: Time
unit s: Time = 1_000ms
"""

/// The one diagnostic compiling `source` gives: its code, its message, the text it is reported at, its help lines, and
/// the text each of its fixes writes in place of what it is reported at.
let private reported (source: string) =
    let source = normalized source
    let diagnostic = Assert.Single (Compiler.compile source).Diagnostics
    let fixes = diagnostic.Fixes |> List.collect _.Edits |> List.map _.NewText
    diagnostic.Code, diagnostic.Message, textAt source (spanOf diagnostic), diagnostic.Suggestions, fixes

[<Fact>]
let ``A field given a plain number is reported at the field's value, with a multiplication by a unit`` () =
    let source =
        money
        + """type Priced = (name: string, qty: int, cost: GBP)
type Product = (name: string, price: int)

def priced: Product, int -> Priced = { p, qty -> Priced(name = p.name, qty = qty, cost = p.price * qty) }
"""
    Assert.Equal(
        (DiagnosticCodes.TypeMismatch.Code,
         "'cost' of 'Priced' is a 'GBP', but 'p.price * qty' is an 'int'",
         "p.price * qty",
         [ "a number becomes a 'GBP' when it is multiplied by one of its units: 'p.price * qty * 1gbp'"
           "'p.price' is an 'int'; a 'price' that is a 'GBP' would keep its unit throughout" ],
         [ "p.price * qty * 1gbp" ]),
        reported source
    )

[<Fact>]
let ``An argument given a plain number says what the function takes`` () =
    let source = time + "def wait: Time -> int = { _ -> 1 }\ndef w = { n: int -> wait(n) }\n"
    Assert.Equal(
        (DiagnosticCodes.TypeMismatch.Code,
         "'wait' takes a 'Time' here, but 'n' is an 'int'",
         "n",
         [ "a number becomes a 'Time' when it is multiplied by one of its units: 'n * 1ms'" ],
         [ "n * 1ms" ]),
        reported source
    )

[<Fact>]
let ``A sum is put in parentheses before it is multiplied`` () =
    let source = time + "def wait: Time -> int = { _ -> 1 }\ndef w = { a: int, b: int -> wait(a + b) }\n"
    let _, _, _, _, fixes = reported source
    Assert.Equal<string list>([ "(a + b) * 1ms" ], fixes)

[<Fact>]
let ``A literal is written with the dimension's default display unit`` () =
    let source = time + "def wait: Time = 500\n"
    Assert.Equal(
        (DiagnosticCodes.TypeMismatch.Code,
         "'500' has no unit, so it is no 'Time'",
         "500",
         [ "write it with a unit of 'Time', '500ms', or `zero` for nothing of it" ],
         [ "500ms" ]),
        reported source
    )

[<Fact>]
let ``A measured value where a plain number is expected is divided by a unit`` () =
    let source = time + "def wait: Time -> int = { t -> t }\n"
    Assert.Equal(
        (DiagnosticCodes.TypeMismatch.Code,
         "'t' is a 'Time', where an 'int' is expected",
         "t",
         [ "a 'Time' becomes a number when it is divided by one of its units: 't / 1ms', or 't // 1ms' for a whole number" ],
         [ "t // 1ms" ]),
        reported source
    )

[<Fact>]
let ``A measured field given where a plain number is expected says what the field is`` () =
    let source =
        time
        + """type Timing = (count: int)

def timed: Time -> Timing = { t -> Timing(count = t) }
"""
    let code, message, at, help, fixes = reported source
    Assert.Equal((DiagnosticCodes.TypeMismatch.Code, "'count' of 'Timing' is an 'int', but 't' is a 'Time'", "t"), (code, message, at))
    Assert.Equal<string list>([ "t // 1ms" ], fixes)
    Assert.Single help |> ignore
