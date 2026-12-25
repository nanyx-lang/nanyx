module Nanyx.Compiler.Tests.Features.ModuleShows

open Xunit
open NyxCompiler
open Nanyx.Engine
open Nanyx.Compiler.Tests.TestSupport

// What a module shows its importers (see Step 2.5, in The compiler's architecture): its fingerprint is the same after
// an edit no importer could tell from what was there, and another after one it could.

/// The fingerprint of what `source` shows, checked afresh.
let private shown (source: string) : Fingerprint =
    let checkedModules = Compiler.CheckedModules(None, None, CompileListener.none, SharedFiles.readText)
    match Nanyx.LargeStack.run (fun () -> Compiler.typecheckModule checkedModules InMemory (normalized source) Set.empty) with
    | Ok checkedModule ->
        Assert.True(checkedModule.Errors.IsEmpty, sprintf "%A" checkedModule.Errors)
        ModuleShows.fingerprint (ModuleShows.ofChecked checkedModule)
    | Error (_, diagnostics) -> failwithf "%A" diagnostics

let private shop =
    """module shop

export type Price = (amount: int)

export def double: int -> int = { n -> n * 2 }

export def twice = { price: Price -> Price(amount = double(price.amount)) }

def helper = { n -> n + 1 }
"""

[<Fact>]
let ``A module checked twice shows the same`` () =
    Assert.Equal(shown shop, shown shop)

[<Fact>]
let ``An edit to a body leaves what a module shows as it was`` () =
    Assert.Equal(shown shop, shown (shop.Replace("n * 2", "n + n")))
    Assert.Equal(shown shop, shown (shop.Replace("n + 1", "n + 2")))
    // A body that grows moves every definition after it.
    Assert.Equal(shown shop, shown (shop.Replace("{ n -> n * 2 }", "{ n ->\n  def other = n\n  other * 2\n}")))

[<Fact>]
let ``A blank line and a comment leave what a module shows as it was`` () =
    Assert.Equal(shown shop, shown (shop.Replace("export type", "\n-- The price of a thing.\nexport type")))

[<Fact>]
let ``An edit to a body that changes the type inferred for an export shows`` () =
    Assert.NotEqual(shown shop, shown (shop.Replace("Price(amount = double(price.amount))", "double(price.amount)")))

[<Fact>]
let ``An edit to a type shows`` () =
    Assert.NotEqual(shown shop, shown (shop.Replace("export def double: int -> int = { n -> n * 2 }", "export def double: float -> float = { n -> n * 2.0 }").Replace("double(price.amount)", "price.amount")))
    Assert.NotEqual(shown shop, shown (shop.Replace("(amount: int)", "(amount: int, currency: string)").Replace("Price(amount = double(price.amount))", "Price(amount = double(price.amount), currency = \"\")")))

[<Fact>]
let ``An export added or taken away shows`` () =
    Assert.NotEqual(shown shop, shown (shop.Replace("def helper", "export def helper")))
    Assert.NotEqual(shown shop, shown (shop.Replace("export def double", "def double")))

[<Fact>]
let ``An import added shows`` () =
    Assert.NotEqual(shown shop, shown (shop.Replace("module shop\n", "module shop\n\nimport nanyx/collections\n")))
