[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.BackendEngine

open Xunit
open Transpiler.Wasm
open TranspilerWasmTestHelpers

// The backend asks an engine what each definition of a program's source modules shows the functions that name it
// (see `BackendEngine`, and N5 by definition, in The compiler's architecture), and a process that keeps its builds
// keeps the engine. A build that follows another tells it again the definitions of the modules that were checked
// again, and it works out again what those show that are not as they were: a definition is known by what it holds,
// not by the check it came from. The counts are a budget, as the engine's are (see Guards, in The compiler's
// architecture): a change that makes an edit work out more, or less, changes them in the same pull request, and
// says why.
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
/// keeps its builds, and gives for each how many definitions' answers were worked out. Each build is the one made with
/// nothing kept.
let private workedOutInTurn (steps: (string * string) list list) : int list =
    use directory = testedPackage "tests/**/*.nyx" []
    BackendEngine.forget ()
    BackendEngine.Enabled <- true
    try
        steps
        |> List.map (fun files ->
            for path, text in files do
                directory.Write path text
            let before = BackendEngine.ShownWorkedOut
            let wasm, errors = testBuildOf directory
            let workedOut = BackendEngine.ShownWorkedOut - before
            Assert.Empty errors
            // The same program, asked of an engine that has answered nothing.
            BackendEngine.Enabled <- false
            let whole = try fst (testBuildOf directory) finally BackendEngine.Enabled <- true
            Assert.Equal<byte array>(whole, wasm)
            workedOut)
    finally
        BackendEngine.Enabled <- false
        BackendEngine.forget ()

[<Fact>]
let ``Backend engine - a build that changes nothing works out what no definition shows`` () =
    match workedOutInTurn [ package; []; [] ] with
    | [ first; unchanged; again ] ->
        // The first build of a process has no answer kept: the package's definitions, and the library's it reaches.
        Assert.True(first > 4, $"{first} definitions' answers were worked out")
        Assert.Equal(0, unchanged)
        Assert.Equal(0, again)
    | other -> Assert.Fail $"%A{other}"

/// How many definitions the engine is told building a package, and then building it again with `files` written, in a
/// process that keeps its builds.
let private toldInTurn (files: (string * string) list) : int * int =
    use directory = testedPackage "tests/**/*.nyx" []
    BackendEngine.forget ()
    BackendEngine.Enabled <- true
    try
        for path, text in package do
            directory.Write path text
        let before = BackendEngine.DefinitionsTold
        Assert.Empty(snd (testBuildOf directory))
        let first = BackendEngine.DefinitionsTold
        for path, text in files do
            directory.Write path text
        Assert.Empty(snd (testBuildOf directory))
        first - before, BackendEngine.DefinitionsTold - first
    finally
        BackendEngine.Enabled <- false
        BackendEngine.forget ()

[<Fact>]
let ``Backend engine - a build that changes nothing tells the engine no definition again`` () =
    let first, unchanged = toldInTurn []
    Assert.True(first > 4, $"{first} definitions were told")
    Assert.Equal(0, unchanged)

[<Fact>]
let ``Backend engine - a build after an edit tells the engine the definitions of the modules checked again`` () =
    // `area` of `shapes`. `prices` and the tests, which import it, are not checked again after an edit to a body, and
    // no definition of the library is told again.
    let _, edited = toldInTurn [ "src/shapes.nyx", shapes "h * w" ]
    Assert.Equal(1, edited)

[<Fact>]
let ``Backend engine - a build after an edit to a body works out what that definition shows, and no other`` () =
    match workedOutInTurn [ package; [ "src/shapes.nyx", shapes "h * w" ]; [ "src/shapes.nyx", shapes "h * w" ] ] with
    | [ _; edited; same ] ->
        // `area`, whose body is another. It shows what it showed, so what read that stands.
        Assert.Equal(1, edited)
        // The file written again as it was is not checked again.
        Assert.Equal(0, same)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Backend engine - a definition of a module checked again that is as it was shows what it showed, unasked`` () =
    let more = shapes "w * h" + "\nexport def square: int -> int = { side -> area(side, side) }\n"
    match workedOutInTurn [ package; [ "src/shapes.nyx", more ] ] with
    // `square`, which the program didn't have. `shapes` was checked again, and `prices` and the tests, which import
    // it, with it: their definitions are told again, and each is found to hold what it held.
    | [ _; edited ] -> Assert.Equal(1, edited)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Backend engine - an edit to what a definition shows works out what it shows, and not what its callers show`` () =
    let renamed = "export module shapes\n\nexport def area: int, int -> int = { width, height -> width * height }\n"
    match workedOutInTurn [ package; [ "src/shapes.nyx", renamed ] ] with
    // `area` shows other names for its parameters. `cost`, which calls it, is as it was.
    | [ _; edited ] -> Assert.Equal(1, edited)
    | other -> Assert.Fail $"%A{other}"
[<Fact>]
let ``Backend engine - definitions that call each other in a round say together what they print`` () =
    // `ping` and `pong` call each other, and `pong` prints what it is given: each prints what the round prints, which
    // the engine works out for the two together. The build is the one made with nothing kept, after an edit too.
    let rounds (printed: string) =
        "export module rounds\n\nexport def ping: [ToString(a)] a, int -> int = { x, n -> if n > 0 then pong(x, n - 1) else 0 }\n\n"
        + $"export def pong: [ToString(a)] a, int -> int = {{ x, n ->\n  dbg({printed})\n  ping(x, n) + 1\n}}\n"
    let tests = "module rounds.tests\n\nimport rounds as (ping)\n\n@test\ndef `rounds` = {\n  assert(ping(\"a\", 2) == 2)\n  assert(ping(7, 1) == 1)\n}\n"
    match workedOutInTurn [ [ "src/rounds.nyx", rounds "x"; "tests/rounds_tests.nyx", tests ]; [ "src/rounds.nyx", rounds "(x, n)" ] ] with
    | [ first; edited ] ->
        Assert.True(first > 2, $"{first} definitions' answers were worked out")
        // `pong`, whose body is another: it shows what it showed.
        Assert.Equal(1, edited)
    | other -> Assert.Fail $"%A{other}"
[<Fact>]
let ``Backend engine - a generic definition whose module is checked again is read as the check has it now`` () =
    // A check numbers a definition's type variables, and a module checked again may number them otherwise: here a
    // generic definition is written before `pick`. What `pick` shows names its variables by those numbers, as the
    // functions that call it do, so it is what the new check gives and not what the check before gave.
    let picks (before: string) =
        $"export module picks\n\n{before}export def pick: a, a, bool -> a = {{ x, y, first -> if first then x else y }}\n"
    let tests =
        "module picks.tests\n\nimport picks as (pick)\n\n@test\ndef `picks` = {\n  assert(pick(1, 2, true) == 1)\n  assert(pick(\"a\", \"b\", false) == \"b\")\n}\n"
    let other = "export def other: b, c -> b = { kept, dropped -> kept }\n\n"
    match workedOutInTurn [ [ "src/picks.nyx", picks ""; "tests/picks_tests.nyx", tests ]; [ "src/picks.nyx", picks other ] ] with
    | [ _; edited ] -> Assert.True(edited >= 1, $"{edited} definitions' answers were worked out")
    | other -> Assert.Fail $"%A{other}"