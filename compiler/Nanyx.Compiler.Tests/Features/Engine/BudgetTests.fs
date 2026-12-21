module Nanyx.Compiler.Tests.Features.Engine.Budgets

open System.Collections.Generic
open System.IO
open Xunit
open Nanyx.Engine

// The guards of the compiler's design (see Guards, in The compiler's architecture): what a scenario may work out is
// written in a budgets file and counted, and what the engine keeps must be what working it out afresh gives.

/// The budgets of this file's scenarios, read from `engine.budgets` beside it.
let private budgets = lazy (Budget.read (File.ReadAllText(Path.Combine(__SOURCE_DIRECTORY__, "engine.budgets"))))

/// Fails if `scenario` worked out anything but what its budget allows, saying what differs and what the budget would be.
let private within (scenario: string) (work: Map<string, int>) =
    match Budget.over budgets.Value scenario work with
    | Some problem -> Assert.Fail problem
    | None -> ()

/// An engine's made-up questions over `texts`: each name's text, how long it is and whether that is even.
let private questionsOver (texts: Dictionary<string, string>) =
    let text = Input<string, string>("text", id, Fingerprint.ofText, fun name -> texts[name])
    let length = Question<string, int>("length", id, string >> Fingerprint.ofText, fun asker name -> (asker.Read(text, name)).Length)
    let even = Question<string, bool>("even", id, string >> Fingerprint.ofText, fun asker name -> asker.Ask(length, name) % 2 = 0)
    text, even

[<Fact>]
let ``The engine works out what its budgets allow, and no more`` () =
    let texts = Dictionary(dict [ "a", "four"; "b", "three" ])
    let text, even = questionsOver texts
    let engine = Engine()
    let askBoth () = engine.Ask(even, "a") |> ignore; engine.Ask(even, "b") |> ignore
    within "asked the first time" (engine.Measure askBoth |> snd)
    within "asked again, nothing changed" (engine.Measure askBoth |> snd)
    engine.Set(text, "a", "five")
    within "one text of two changed to another as long" (engine.Measure askBoth |> snd)
    engine.Set(text, "a", "seven")
    within "one text of two changed to a longer one" (engine.Measure askBoth |> snd)

[<Fact>]
let ``What an engine keeps through changes is what one that starts from the last of them works out`` () =
    let texts = Dictionary(dict [ "a", "four"; "b", "three" ])
    let text, even = questionsOver texts
    let kept = Engine()
    for a, b in [ "four", "three"; "five", "three"; "seven", "three"; "seven", "eleven!"; "four", "three"; "", "x" ] do
        kept.Set(text, "a", a)
        kept.Set(text, "b", b)
        let afresh = Engine()
        afresh.Set(text, "a", a)
        afresh.Set(text, "b", b)
        for engine in [ kept; afresh ] do
            engine.Ask(even, "a") |> ignore
            engine.Ask(even, "b") |> ignore
        Assert.Equal<Map<string * string, Fingerprint>>(afresh.Fingerprints(), kept.Fingerprints())

[<Fact>]
let ``A budgets file is scenarios, each with the kinds it may work out`` () =
    let read = Budget.read "# About.\n\n[first]\nParsed 1\nChecked 12\n\n[second, with nothing]\n\n[third]\nan answer 3\n"
    Assert.Equal<Map<string, Map<string, int>>>(
        Map [ "first", Map [ "Parsed", 1; "Checked", 12 ]; "second, with nothing", Map.empty; "third", Map [ "an answer", 3 ] ],
        read)
    Assert.Throws<exn>(fun () -> Budget.read "Parsed 1\n" |> ignore) |> ignore
    Assert.Throws<exn>(fun () -> Budget.read "[a]\n[a]\n" |> ignore) |> ignore
    Assert.Throws<exn>(fun () -> Budget.read "[a]\nParsed many\n" |> ignore) |> ignore

[<Fact>]
let ``Work over or under a budget, or with none, is said with what differs and what the budget would be`` () =
    let budgets = Budget.read "[edit]\nParsed 1\nChecked 1\n"
    Assert.Equal(None, Budget.over budgets "edit" (Map [ "Parsed", 1; "Checked", 1 ]))
    // A kind worked out no times is as one not counted.
    Assert.Equal(None, Budget.over budgets "edit" (Map [ "Parsed", 1; "Checked", 1; "Lowered", 0 ]))
    let more = (Budget.over budgets "edit" (Map [ "Parsed", 1; "Checked", 3; "Lowered", 2 ])).Value
    Assert.Contains("Checked: 3 worked out, 1 allowed", more)
    Assert.Contains("Lowered: 2 worked out, 0 allowed", more)
    Assert.DoesNotContain("Parsed:", more)
    Assert.Contains("[edit]\nChecked 3\nLowered 2\nParsed 1", more)
    // Less than the budget fails too: the budget is then out of date, and is tightened.
    Assert.Contains("Checked: 0 worked out, 1 allowed", (Budget.over budgets "edit" (Map [ "Parsed", 1 ])).Value)
    Assert.Contains("No budget is written", (Budget.over budgets "another" (Map [ "Parsed", 1 ])).Value)
