module TranspilerWasmTests.Features.Core.KeptFacts

open Xunit
open Parser.Program
open Transpiler.Wasm

// What the backend works out of one definition alone is kept with the definition, under what else it was worked out
// for (see `KeptFacts`, and Step 4.3.2, in The compiler's architecture): a build after an edit works out only the
// facts of the definitions it has that the build before didn't, or whose key has changed.

let private item () = TopLevelItem.synthetic (Expr (Expression.synthetic UnitExpr))

[<Fact>]
let ``Kept facts - a definition's fact is worked out once for a key, and again for another`` () =
    let kept = KeptFacts.Kept<int64, string>()
    let definition = item ()
    let mutable worked = 0
    let fact (key: int64) =
        kept.Of(definition, key, fun () ->
            worked <- worked + 1
            $"under {key}")
    Assert.Equal("under 1", fact 1L)
    Assert.Equal("under 1", fact 1L)
    Assert.Equal(1, worked)
    // The module was checked again: the fact is of its new check.
    Assert.Equal("under 2", fact 2L)
    Assert.Equal(2, worked)
    Assert.Equal(2, kept.WorkedOut)

[<Fact>]
let ``Kept facts - a fact is its own definition's, though another is written the same`` () =
    let kept = KeptFacts.Kept<unit, int>()
    let mutable worked = 0
    let fact (definition: TopLevelItem) =
        kept.Of(definition, (), fun () ->
            worked <- worked + 1
            worked)
    Assert.Equal(1, fact (item ()))
    Assert.Equal(2, fact (item ()))