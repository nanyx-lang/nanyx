[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.UnitEngine

open Xunit
open Transpiler.Wasm
open TranspilerWasmTestHelpers

// The backend asks an engine what each unit of a program shows lowering (see `UnitEngine`, and step N5.2, in The
// compiler's architecture), and a process that keeps its builds keeps the engine: a build that follows another works
// out again only the units that were checked again, and the program's own, which every build makes anew. The counts
// are a budget, as the engine's are (see Guards, in The compiler's architecture): a change that makes an edit work
// out more, or less, changes them in the same pull request, and says why.

/// A module of shapes: `area` is `area`'s body.
let private shapes (area: string) = $"export module shapes\n\nexport def area: int, int -> int = {{ w, h -> {area} }}\n"

/// A module that imports `shapes`.
let private prices = "export module prices\n\nimport shapes as (area)\n\nexport def cost: int, int -> int = { w, h -> area(w, h) * 3 }\n"

/// A module that imports neither.
let private labels = "export module labels\n\nexport def label: int -> string = { n -> \"#{n}\" }\n"

/// The package's tests, which import all three.
let private tests =
    "module shop.tests\n\nimport shapes as (area)\nimport prices as (cost)\nimport labels as (label)\n\n@test\ndef `areas` = {\n  assert(area(2, 3) == 6)\n  assert(cost(2, 3) == 18)\n  assert(label(4) == \"#4\")\n}\n"

let private package =
    [ "src/shapes.nyx", shapes "w * h"
      "src/prices.nyx", prices
      "src/labels.nyx", labels
      "tests/shop_tests.nyx", tests ]

/// Builds the test build of a package after each of `steps`, the files written before the build, in a process that
/// keeps its builds, and gives for each how many units' answers were worked out. Each build is the one made with
/// nothing kept.
let private workedOutInTurn (steps: (string * string) list list) : int list =
    use directory = testedPackage "tests/**/*.nyx" []
    UnitEngine.forget ()
    UnitEngine.Enabled <- true
    try
        steps
        |> List.map (fun files ->
            for path, text in files do
                directory.Write path text
            let before = UnitEngine.ShownWorkedOut
            let wasm, errors = testBuildOf directory
            let workedOut = UnitEngine.ShownWorkedOut - before
            Assert.Empty errors
            // The same program, asked of an engine that has answered nothing.
            UnitEngine.Enabled <- false
            let whole = try fst (testBuildOf directory) finally UnitEngine.Enabled <- true
            Assert.Equal<byte array>(whole, wasm)
            workedOut)
    finally
        UnitEngine.Enabled <- false
        UnitEngine.forget ()

[<Fact>]
let ``Unit engine - a build that changes nothing works out no unit again`` () =
    match workedOutInTurn [ package; []; [] ] with
    | [ first; unchanged; again ] ->
        // The first build of a process has no answer kept: the three modules, the tests, and the library's it reaches.
        Assert.True(first > 4, $"{first} units were worked out")
        Assert.Equal(0, unchanged)
        Assert.Equal(0, again)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Unit engine - a build after an edit to a body works out the unit edited, and not those that import it`` () =
    match workedOutInTurn [ package; [ "src/shapes.nyx", shapes "h * w" ]; [ "src/shapes.nyx", shapes "h * w" ] ] with
    | [ _; edited; same ] ->
        // `shapes` was checked again. `prices` and the tests, which import it, were not: what it shows them is what it
        // showed.
        Assert.Equal(1, edited)
        // The file written again as it was is not checked again.
        Assert.Equal(0, same)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Unit engine - a build after an edit to what a module exports works out its unit and those of the modules that import it`` () =
    let more = shapes "w * h" + "\nexport def square: int -> int = { side -> area(side, side) }\n"
    match workedOutInTurn [ package; [ "src/shapes.nyx", more ] ] with
    // `shapes`, and `prices` and the tests, which import it and were checked again. `labels` stands, and the library.
    | [ _; edited ] -> Assert.Equal(3, edited)
    | other -> Assert.Fail $"%A{other}"
