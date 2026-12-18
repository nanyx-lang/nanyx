/// A `toString` attached to a dimension is the dimension's `ToString`, in place of writing a value in its units (#3788):
/// interpolation, `println`, `toString`, a function that requires `ToString`, `dbg`, `assert`'s values and a test's
/// output all write a value of the dimension with it. A format spec with a unit still writes it in the units, and a derived
/// dimension of it is still written in its parts' units.
module TranspilerWasmTests.Features.Units.RunDimensionToString

open System.IO
open Xunit
open TranspilerWasmTestHelpers

let private money =
    """dimension GBP(int)
@baseUnit unit gbp: GBP
unit p: GBP = 0.01gbp

def GBP.toString: GBP -> string = { m -> format(m, ".2f gbp") }

"""

[<Fact>]
let ``Interpolation, println, toString and a function that requires ToString write a value by the dimension's toString`` () =
    let source =
        money
        + """def show: [ToString(a)] a -> string = { x -> "<{x}>" }

println("{150p}")
println(150p)
println(150p \toString)
println(show(150p))
println([1gbp, 25p])
"""
    runSource (normalized source) |> assertRan "1.50gbp\n1.50gbp\n1.50gbp\n<1.50gbp>\n[1.00gbp, 0.25gbp]\n"

[<Fact>]
let ``dbg writes a value by the dimension's toString`` () =
    runSource (normalized (money + "dbg(150p)\n")) |> assertRanWithDbg "" "[main.nyx:7] 1.50gbp\n"

[<Fact>]
let ``A format spec with a unit still writes the value in that unit`` () =
    runSource (normalized (money + "println(\"{150p:.1f p}\")\n")) |> assertRan "150.0p\n"

[<Fact>]
let ``A derived dimension of one with its own toString is written in its parts' units`` () =
    let source =
        money
        + """dimension Time(int)
@baseUnit unit s: Time

println(3gbp * 2s)
"""
    runSource (normalized source) |> assertRan "6gbp*s\n"

[<Fact>]
let ``A failed assert writes its values by the dimension's toString`` () =
    let outcome = runSource (normalized (money + "assert(150p == 2gbp)\n"))
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains("  expected: 2.00gbp\n  actual:   1.50gbp\n", outcome.StandardError.ReplaceLineEndings "\n")

[<Fact>]
let ``A test's failed assert writes its expected and actual values by the dimension's toString`` () =
    use directory = new TempDirectory()
    directory.Write "prices.nyx" (money + "@test\ndef `prices` = {\n  assert(150p == 2gbp)\n}\n")
    let outcome = nanyxIn directory.Path [ "test"; "prices.nyx" ]
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains("    expected: 2.00gbp\n    actual:   1.50gbp\n", outcome.StandardOutput.ReplaceLineEndings "\n")

[<Fact>]
let ``A toString attached to a dimension another module declares is the dimension's ToString there`` () =
    use directory = new TempDirectory()
    directory.Write "app.nyxp" "(package = (name = \"app\", version = \"0.1.0\", sources = [\"src/**/*.nyx\"]), host = (package = \"nanyx.cli.host\"))\n"
    directory.Write "src/money.nyx" "module money\n\nexport dimension GBP(int)\n@baseUnit export unit gbp: GBP\n"
    directory.Write
        "src/main.nyx"
        "module main\n\nimport money\n\ndef GBP.toString: GBP -> string = { _ -> \"pounds\" }\n\n@entry\ndef main = {\n  println(\"{3gbp}\")\n}\n"
    let outcome = nanyxIn directory.Path [ "run" ]
    Assert.Equal("", outcome.StandardError)
    Assert.Equal("pounds\n", outcome.StandardOutput.ReplaceLineEndings "\n")
