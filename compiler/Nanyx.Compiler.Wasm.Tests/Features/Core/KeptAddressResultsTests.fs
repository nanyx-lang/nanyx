[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.KeptAddressResults

open Xunit
open Transpiler.Wasm
open TranspilerWasmTestHelpers

// Which functions give back an address made from their arguments is a fact of the whole program, worked out from
// every function until nothing changes (see `CoreIrCounting.inferAddressResults`). A build that follows another of
// the same functions works it out again for those that are other objects, the functions in a cycle of calls with
// one, and, where a result comes out other than it was, every function that calls one of those (see
// `addressResultsFrom`). Either way the module is the one a build with nothing kept makes, which every test here
// checks. The counts are a budget (see Guards, in The compiler's architecture).

/// A program whose `pick` and `ping` call each other, and each calls itself through the other: `ping` gives back
/// `given` where it stops, and `other` is a function that calls neither.
let private program (given: string) (other: string) =
    $"""def pick = {{ a: int, b: int -> if a > 100 then a else ping(a + 1, b) }}

def ping = {{ a: int, b: int -> if b > 100 then {given} else pick(a, b + 3) }}

def other = {{ n: int -> if n > 50 then other(n - 7) else {other} }}

def main = {{ -> println("{{pick(1, 2)}} {{other(60)}}") }}
"""

/// Compiles each of `sources` in turn, in a process that keeps its builds, and gives for each how many functions'
/// results were worked out. Each is the module compiled with nothing kept.
let private inTurn (sources: string list) : int list =
    let whole =
        sources
        |> List.map (fun source ->
            CoreIrCounting.forgetAddressResults ()
            transpileWat source)
    CoreIrCounting.forgetAddressResults ()
    // A build after an edit is given the functions the edit didn't touch as the objects they were.
    LowerCache.Enabled <- true
    InlineCache.Enabled <- true
    try
        (sources, whole)
        ||> List.map2 (fun source expected ->
            let before = CoreIrCounting.AddressResultsWorkedOut
            Assert.Equal(expected, transpileWat source)
            CoreIrCounting.AddressResultsWorkedOut - before)
    finally
        LowerCache.Enabled <- false
        InlineCache.Enabled <- false
        CoreIrCounting.forgetAddressResults ()

[<Fact>]
let ``Kept address results - an edit to a function in no cycle works out that function's again`` () =
    match inTurn [ program "b" "n - 1"; program "b" "n - 2" ] with
    | [ first; second ] ->
        // `pick`, `ping`, `other`, and the library's function that writes a number.
        Assert.Equal(4, first)
        // `other`, which calls itself.
        Assert.Equal(1, second)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept address results - an edit to a function in a cycle works out the cycle's again, and what calls it when its result is another`` () =
    // `ping` gave back either argument, its second or what `pick` gives, and then gives back a number or what `pick`
    // gives: `pick`, which gives back its first or what `ping` does, gave back either too, and now only its first. A
    // result carried on from the build before would have kept what the two say of each other.
    match inTurn [ program "b" "n - 1"; program "0" "n - 1"; program "b" "n - 1"; program "a + b" "n - 1" ] with
    | [ _; toNumber; back; both ] ->
        // `pick` and `ping`, and, their results being others, the functions that call them: the two again.
        Assert.Equal<int list>([ 4; 4 ], [ toNumber; back ])
        // Either argument, as it gave back before: the two, and no caller.
        Assert.Equal(2, both)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept address results - a build of the same functions works out none`` () =
    match inTurn [ program "b" "n - 1"; program "b" "n - 1" + "-- a comment at the end\n" ] with
    | [ _; again ] -> Assert.Equal(0, again)
    | other -> Assert.Fail $"%A{other}"