[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.KeptLowering

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

// A build that follows another in a process that keeps its builds lowers again only the functions an edit can reach
// (see `CoreIrLowerModule.Kept`): those of the modules a build checked again and of the modules that import them, the
// root's own, and what only they ask for. The rest it takes as they stood, and reads nothing of them again. Either way
// the module is the one a build with nothing kept makes, which every test here checks. The counts are a budget, as the
// engine's are (see Guards, in The compiler's architecture): a change that makes an edit lower more, or less, changes
// them in the same pull request, and says why.

/// A module of shapes: `area` is `area`'s body, and `sides` maps the lengths it is given with `mapped`.
let private shapes (area: string) (mapped: string) =
    $"export module shapes\n\nexport def area: int, int -> int = {{ w, h -> {area} }}\n\nexport def sides: list(int) -> int = {{ lengths -> list.length(list.map(lengths, {{ n -> {mapped} }})) }}\n"

/// A module that imports `shapes`.
let private prices = "export module prices\n\nimport shapes as (area)\n\nexport def cost: int, int -> int = { w, h -> area(w, h) * 3 }\n"

/// A module that imports neither: `label` is `label`'s body.
let private labels (label: string) =
    $"export module labels\n\nexport def label: int -> string = {{ n -> {label} }}\n\nexport def all: list(int) -> list(string) = {{ ns -> list.map(ns, {{ n -> label(n) }}) }}\n"

/// The package's tests, which import all three.
let private tests =
    "module shop.tests\n\nimport shapes as (area, sides)\nimport prices as (cost)\nimport labels as (label, all)\n\n@test\ndef `areas` = {\n  assert(area(2, 3) == 6)\n  assert(sides([1, 5, 2]) == 3)\n}\n\n@test\ndef `costs` = {\n  assert(cost(2, 3) == 18)\n}\n\n@test\ndef `labels` = {\n  assert(label(4) == \"#4\")\n  assert(list.length(all([1, 2])) == 2)\n}\n"

let private package =
    [ "src/shapes.nyx", shapes "w * h" "n + 1"
      "src/prices.nyx", prices
      "src/labels.nyx", labels "\"#{n}\""
      "tests/shop_tests.nyx", tests ]

/// Builds the test build of a package after each of `steps`, the files written before the build, in a process that
/// keeps its builds, and gives for each how many functions were taken as they stood and how many were lowered again.
/// Each build is the one made with nothing kept.
let private builtInTurn (steps: (string * string) list list) : (int * int) list =
    use directory = testedPackage "tests/**/*.nyx" []
    CoreIrLowerModule.forget ()
    LowerCache.Enabled <- true
    try
        steps
        |> List.map (fun files ->
            for path, text in files do
                directory.Write path text
            let stood, again = CoreIrLowerModule.Stood, CoreIrLowerModule.LoweredAgain
            let wasm, errors = testBuildOf directory
            let counts = CoreIrLowerModule.Stood - stood, CoreIrLowerModule.LoweredAgain - again
            Assert.Empty errors
            // The same program lowered whole, with nothing kept.
            LowerCache.Enabled <- false
            let whole = try fst (testBuildOf directory) finally LowerCache.Enabled <- true
            Assert.Equal<byte array>(whole, wasm)
            counts)
    finally
        LowerCache.Enabled <- false
        CoreIrLowerModule.forget ()

[<Fact>]
let ``Kept lowering - a build that changes nothing lowers again the tests' runner and what only it asks for`` () =
    match builtInTurn [ package; []; [] ] with
    | [ (stoodFirst, first); (stood, again); unchanged ] ->
        // The first build of a process has nothing kept, and lowers every function.
        Assert.Equal(0, stoodFirst)
        Assert.Equal(first, stood + again)
        // The root, which every build makes anew, and the test host's functions it asks for at its own types: no
        // function that stands asks for those, so nothing says they stand but what they read, which the cache reads
        // again. Every function of the package's own stands, and what those ask for.
        Assert.True(stood > 30 && again < first, $"{again} of {first} functions were lowered again")
        Assert.Equal((stood, again), unchanged)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept lowering - a build after an edit lowers again the functions of the module edited and of those that import it`` () =
    match
        builtInTurn
            [ package
              []
              [ "src/labels.nyx", labels "\"#{n + 0}\"" ]
              [ "src/shapes.nyx", shapes "h * w" "n + 1" ] ]
    with
    | [ (_, first); (_, unchanged); (stoodLabels, afterLabels); (stoodShapes, afterShapes) ] ->
        Assert.Equal(first, stoodLabels + afterLabels)
        Assert.Equal(first, stoodShapes + afterShapes)
        // Beside what a build that changes nothing lowers again: the three functions of `labels`, `all`'s lambda among
        // them, and the `list.map` only they ask for; and of the tests, which import it, the three tests, their table,
        // and the five functions only they ask for, which show and count what they assert. `shapes` and `prices` stand.
        Assert.Equal(13, afterLabels - unchanged)
        // The three functions of `shapes`, the four of the library's only they ask for, `cost` of `prices`, which
        // imports it, and the tests' nine. `labels` stands, with its `list.map`.
        Assert.Equal(17, afterShapes - unchanged)
    | other -> Assert.Fail $"%A{other}"
[<Fact>]
let ``Kept lowering - an edit that asks for a library function at another type lowers it there`` () =
    // `list.map` from `int` to `bool`, where it was to `int`: one function more, which the build before didn't have, and
    // one fewer.
    match builtInTurn [ package; [ "src/shapes.nyx", shapes "w * h" "n > 2" ]; [ "src/shapes.nyx", shapes "w * h" "n + 1" ] ] with
    | [ _; (stood, _); (stoodBack, _) ] ->
        Assert.True(stood > 0, "No function was taken as it stood")
        Assert.True(stoodBack > 0, "No function was taken as it stood")
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept lowering - a definition the program didn't have is the whole program lowered`` () =
    let more = shapes "w * h" "n + 1" + "\nexport def square: int -> int = { side -> area(side, side) }\n"
    let using = tests.Replace("(area, sides)", "(area, sides, square)").Replace("assert(area(2, 3) == 6)", "assert(area(2, 3) == 6)\n  assert(square(3) == 9)")
    match builtInTurn [ package; [ "src/shapes.nyx", more; "tests/shop_tests.nyx", using ] ] with
    | [ _; (stood, _) ] -> Assert.Equal(0, stood)
    | other -> Assert.Fail $"%A{other}"

/// Compiles each of `sources`, a script, in turn, in a process that keeps its builds, and gives for each how many
/// functions were taken as they stood. Each is the module compiled with nothing kept.
let private scriptsInTurn (sources: string list) : int list =
    let whole = sources |> List.map transpileWat
    CoreIrLowerModule.forget ()
    LowerCache.Enabled <- true
    try
        (sources, whole)
        ||> List.map2 (fun source expected ->
            let stood = CoreIrLowerModule.Stood
            Assert.Equal(expected, transpileWat source)
            CoreIrLowerModule.Stood - stood)
    finally
        LowerCache.Enabled <- false
        CoreIrLowerModule.forget ()

[<Fact>]
let ``Kept lowering - a script's own functions are lowered again, and the library's are taken as they stood`` () =
    let script (added: int) = $"def more = {{ n: int -> n + {added} }}\n\nprintln(\"{{[1, 2] \\ list.map(more)}}\")\n"
    match scriptsInTurn [ script 1; script 2; script 1 ] with
    | [ first; second; third ] ->
        Assert.Equal(0, first)
        Assert.True(second > 0, "No function of the library's was taken as it stood")
        Assert.Equal(second, third)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept lowering - a definition asked for at more types than it may be specialised at is lowered whole each time`` () =
    // Which of its specialisations are past the cap follows the order they are asked for in (see
    // `CoreIrLowerModule.boxedInstead`), which only a whole build goes through.
    let calls (last: int) =
        [ for i in 1..70 -> $"println(firstOr(list.map(list.reverse([(n{i} = 1), (n{i} = {(if i = 70 then last else i)})]), {{ r -> r.n{i} }})))" ]
        |> String.concat "\n"
    let script (last: int) = $"def firstOr: list(int) -> int = {{ xs ->\n  match list.head(xs)\n    | #some(x) -> x\n    | #empty -> 0\n}}\n\n{calls last}\n"
    Assert.Equal<int list>([ 0; 0; 0 ], scriptsInTurn [ script 70; script 71; script 70 ])
