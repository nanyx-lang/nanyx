[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Core.KeptTail

open Xunit
open Transpiler.Wasm
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

// A build that follows another in a process that keeps its builds writes only the functions that changed, against
// the tables the build before numbered, where the rest of the module's text is what it was (`KeptTail`); and writes
// the whole module where it is not. Either way the module is the one a build from nothing writes, which every test
// here checks. The counts are a budget, as the engine's are (see Guards, in The compiler's architecture): a change
// that makes an edit write more, or less, changes them in the same pull request, and says why.

let private options = { WasmOptions.Default with Places = true }

/// A program of six functions of its own that each call themselves, so that none is inlined into another, and a
/// `main` that prints what they give: `count` is `count`'s body after its recursion's guard, and `describe` is
/// `describe`'s.
let private program (count: string) (describe: string) =
    let others =
        [ for index in 0..3 -> $"def f{index} = {{ n: int -> if n > {index + 20} then f{index}(n - {index + 1}) + {index} else n - {index} }}" ]
        |> String.concat "\n\n"
    $"""{others}

def count = {{ n: int -> if n > 50 then count(n - 7) else {count} }}

def describe: int -> string = {{ n -> if n > 90 then describe(n - 1) else {describe} }}

def main = {{ -> println("{{f0(40) + f1(40) + f2(40) + f3(40) + count(60)}} {{describe(95)}}") }}
"""

/// Compiles each of `sources` in turn, as a process that keeps its builds does after each edit, and gives for each
/// its text, whether only the functions that changed were written, and how many were.
let private builtInTurn (sources: string list) : (string * bool * int) list =
    KeptTail.forget ()
    LowerCache.Enabled <- true
    InlineCache.Enabled <- true
    EmitCache.Enabled <- true
    try
        sources
        |> List.map (fun source ->
            let fast, written = KeptTail.Fast, KeptTail.Written
            let text = transpileWatWith options source
            text, KeptTail.Fast > fast, KeptTail.Written - written)
    finally
        LowerCache.Enabled <- false
        InlineCache.Enabled <- false
        EmitCache.Enabled <- false
        KeptTail.forget ()

/// Asserts that each of `sources`, built in turn, is the module a build from nothing writes, and gives for each
/// whether only the functions that changed were written, and how many were.
let private asAfresh (sources: string list) : (bool * int) list =
    let afresh = sources |> List.map (transpileWatWith options)
    let built = builtInTurn sources
    for expected, (text, _, _) in List.zip afresh built do
        Assert.Equal(expected, text)
    built |> List.map (fun (_, fast, written) -> fast, written)

[<Fact>]
let ``Kept tail - a build after an edit to one body writes that function, and the module is the one written afresh`` () =
    match asAfresh [ program "n - 1" "\"few\""; program "n - 2" "\"few\""; program "n - 3" "\"few\"" ] with
    | [ first; second; third ] ->
        // The first build of a process has nothing kept, and writes the whole module.
        Assert.Equal((false, 0), first)
        Assert.Equal((true, 1), second)
        Assert.Equal((true, 1), third)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept tail - a build that changes no function writes none`` () =
    match asAfresh [ program "n - 1" "\"few\""; program "n - 1" "\"few\"" + "-- a comment at the end\n" ] with
    | [ _; again ] -> Assert.Equal((true, 0), again)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept tail - an edit back and forth writes the function each time`` () =
    let one, other = program "n - 1" "\"few\"", program "n + 1" "\"few\""
    match asAfresh [ one; other; one; other ] with
    | _ :: after -> Assert.All(after, fun built -> Assert.Equal((true, 1), built))
    | built -> Assert.Fail $"%A{built}"

[<Fact>]
let ``Kept tail - a string the module didn't have is the whole module written`` () =
    // The module's strings are its data, which every function's text has the addresses of.
    match asAfresh [ program "n - 1" "\"few\""; program "n - 1" "\"a few more\"" ] with
    | [ _; (fast, _) ] -> Assert.False fast
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept tail - a function the module didn't have is the whole module written`` () =
    let more = program "n - 1" "\"few\"" + "\ndef extra = { n: int -> if n > 5 then extra(n - 2) else n }\n"
    match asAfresh [ program "n - 1" "\"few\""; more; program "n - 1" "\"few\"" ] with
    | [ _; (added, _); (removed, _) ] ->
        Assert.False added
        Assert.False removed
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``Kept tail - an edit that changes what a function needs of the module is the module written afresh`` () =
    // Each of these is right whichever way it is written, which is what is checked: a closure made, a tag the module
    // didn't number, a float where there was none, a list built, a division, and each undone again.
    let bodies =
        [ "n - 1"
          "[1, 2, 3] \\map { x -> x + n } \\length"
          "n - 1"
          "match (if n > 3 then #high(n) else #low) { #high(k) -> k; #low -> 0 }"
          "n - 1"
          "if 1.5 * 2.0 > 2.5 then n else 0"
          "n // 3"
          "n % 3"
          "n - 1" ]
    asAfresh (bodies |> List.map (fun body -> program body "\"few\"")) |> ignore

[<Fact>]
let ``Kept tail - a top-level value's edit writes its function, and the module is the one written afresh`` () =
    let withValue (value: string) = program "n - 1" "\"few\"" + $"\ndef limit: int = count({value})\n\ndef useLimit = {{ n: int -> if n > limit then useLimit(n - 1) else n }}\n"
    match asAfresh [ withValue "70"; withValue "80"; withValue "70" ] with
    | [ _; (fast, written); _ ] ->
        Assert.True fast
        Assert.Equal(1, written)
    | other -> Assert.Fail $"%A{other}"
