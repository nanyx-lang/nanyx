module Nanyx.Compiler.Tests.Features.Engine.Groups

open System
open System.Collections.Generic
open System.IO
open System.Threading
open System.Threading.Tasks
open Xunit
open Nanyx.Engine
open Nanyx.Compiler.Tests.TestSupport
open Nanyx.Compiler.Tests.TestSupport.MadeUpQuestions

// Answers that depend on each other, worked out together (see Groups, in The compiler's architecture). The questions
// are made up after the two the design has a group among: a definition's text is the names it calls, after `typed`
// if it writes its type; `signature` is its type, written or as its check finds it; `checked` is its check, which
// asks for the signature of each definition it calls.

let private budgets = lazy (Budget.read (File.ReadAllText(Path.Combine(__SOURCE_DIRECTORY__, "groups.budgets"))))

let private within (scenario: string) (work: Map<string, int>) = MadeUpQuestions.within budgets.Value scenario work

/// The made-up definitions of `texts`: their texts, their signatures and their checks. `beforeChecking` is run as a
/// definition's check alone begins.
let private definitionsWith (beforeChecking: unit -> unit) (texts: Dictionary<string, string>) =
    let text = textsFrom texts
    let calls (asker: Asker) (name: string) =
        (asker.Read(text, name)).Split(' ', StringSplitOptions.RemoveEmptyEntries) |> Array.filter (fun word -> word <> "typed")
    let checked' = ref Unchecked.defaultof<Question<string, string>>
    let signature =
        Question<string, string>("signature", Key.text, Form.text, fun asker name ->
            if (asker.Read(text, name)).StartsWith "typed" then "written" else "as checked: " + asker.Ask(checked'.Value, name))
    let signatures (asker: Asker) (called: string) = $"{called}: {asker.Ask(signature, called)}"
    checked'.Value <-
        Question<string, string>(
            "checked",
            Key.text,
            Form.text,
            (fun asker name ->
                beforeChecking ()
                let read = calls asker name |> Array.map (signatures asker) |> String.concat ", "
                $"{name}({read})"),
            together =
                fun asker names ->
                    let group = String.concat "," names
                    names |> Array.map (fun name ->
                        let read =
                            calls asker name
                            |> Array.map (fun called -> if Array.contains called names then $"{called}: together" else signatures asker called)
                            |> String.concat ", "
                        $"{name} with {group}({read})"))
    text, signature, checked'.Value

let private definitions (texts: (string * string) list) = definitionsWith ignore (Dictionary(dict texts))

[<Fact>]
let ``Two answers that each need the other are worked out together, once each`` () =
    let _, signature, checked' = definitions [ "a", "b"; "b", "a" ]
    let engine = Engine()
    Assert.Equal("a with a,b(b: together)", engine.Ask(checked', "a"))
    Assert.Equal("b with a,b(a: together)", engine.Ask(checked', "b"))
    Assert.Equal(2, engine.TimesAnswered "checked")
    // What was begun for each alone, and given up, left nothing.
    Assert.Equal(0, engine.TimesAnswered "signature")
    Assert.Equal("as checked: a with a,b(b: together)", engine.Ask(signature, "a"))

[<Fact>]
let ``A group is the same whichever of it is asked for first, and through whichever question`` () =
    for first in [ "a"; "b"; "c" ] do
        let _, signature, checked' = definitions [ "a", "b"; "b", "a c"; "c", "b" ]
        let engine = Engine()
        if first = "c" then engine.Ask(signature, first) |> ignore else engine.Ask(checked', first) |> ignore
        // `a` and `b` are found first from `a`, and `c` when the two of them are worked out: the group grows.
        Assert.Equal("a with a,b,c(b: together)", engine.Ask(checked', "a"))
        Assert.Equal("b with a,b,c(a: together, c: together)", engine.Ask(checked', "b"))
        Assert.Equal("c with a,b,c(b: together)", engine.Ask(checked', "c"))
        Assert.Equal(3, engine.TimesAnswered "checked")

[<Fact>]
let ``An answer that needs itself is a group of one`` () =
    let _, _, checked' = definitions [ "a", "a" ]
    let engine = Engine()
    Assert.Equal("a with a(a: together)", engine.Ask(checked', "a"))
    Assert.Equal(1, engine.TimesAnswered "checked")

[<Fact>]
let ``What breaks the cycle leaves each answer to be worked out alone`` () =
    // `b` writes its type, so its signature needs no check.
    let _, _, checked' = definitions [ "a", "b"; "b", "typed a" ]
    let engine = Engine()
    Assert.Equal("a(b: written)", engine.Ask(checked', "a"))
    Assert.Equal("b(a: as checked: a(b: written))", engine.Ask(checked', "b"))

[<Fact>]
let ``A group is worked out again when what it reads changes, and only then`` () =
    let text, _, checked' = definitions [ "a", "b d"; "b", "a"; "d", "typed" ]
    let engine = Engine()
    let askBoth () = engine.Ask(checked', "a"), engine.Ask(checked', "b")
    let first, work = engine.Measure askBoth
    Assert.Equal(("a with a,b(b: together, d: written)", "b with a,b(a: together)"), first)
    within "a group of two, asked the first time" work
    within "a group of two, asked again" (engine.Measure askBoth |> snd)
    engine.Set(text, "d", "typed a")
    within "a group of two, something it reads changed and came out as it was" (engine.Measure askBoth |> snd)
    engine.Set(text, "a", "d b")
    let changed, work = engine.Measure askBoth
    Assert.Equal(("a with a,b(d: written, b: together)", "b with a,b(a: together)"), changed)
    within "a group of two, one of them changed" work
    engine.Set(text, "b", "")
    let apart, work = engine.Measure askBoth
    Assert.Equal(("a(d: written, b: as checked: b())", "b()"), apart)
    within "a group of two, one changed so that they are no group" work

[<Fact>]
let ``A group kept in a store stands in a second process`` () =
    withTempDir (fun directory ->
        let inProcess () =
            use store = Store.Open directory
            let text, signature, checked' = definitions [ "a", "b d"; "b", "a"; "d", "typed" ]
            let engine = Engine(store)
            engine.Knows text
            engine.Knows signature
            engine.Knows checked'
            let answers, work = engine.Measure(fun () -> engine.Ask(checked', "a"), engine.Ask(checked', "b"))
            store.Save()
            answers, work
        let first, _ = inProcess ()
        let second, work = inProcess ()
        Assert.Equal(first, second)
        within "a group of two, asked in a second process" work)

[<Fact>]
let ``What an engine keeps as groups form and break is what one that starts from the last of it works out`` () =
    let texts = Dictionary(dict [ "a", ""; "b", ""; "c", "" ])
    let text, _, checked' = definitionsWith ignore texts
    let kept = Engine()
    for a, b, c in [ "b", "a", "a"; "b", "a c", "b"; "b", "typed a c", "b"; "b", "c", "a"; "a", "", "c b"; "", "b a", "typed" ] do
        let afresh = Engine()
        for name, value in [ "a", a; "b", b; "c", c ] do
            kept.Set(text, name, value)
            afresh.Set(text, name, value)
        for engine in [ kept; afresh ] do
            for name in [ "c"; "a"; "b" ] do engine.Ask(checked', name) |> ignore
        // The signatures the two have differ only in which were asked for on the way; the checks are all there.
        let checks (engine: Engine) = engine.Fingerprints() |> Map.filter (fun (kind, _) _ -> kind = "checked")
        Assert.Equal<Map<string * string, Fingerprint>>(checks afresh, checks kept)

[<Fact>]
let ``A group known before it is worked out is asked for as one`` () =
    // Each name's text is the names it is known to be grouped with, itself among them.
    let texts = Dictionary(dict [ "a", "a b"; "b", "a b"; "c", "c" ])
    let text = textsFrom texts
    let grouped = ref Unchecked.defaultof<Question<string, string>>
    grouped.Value <-
        Question<string, string>(
            "grouped",
            Key.text,
            Form.text,
            (fun asker name ->
                match (asker.Read(text, name)).Split ' ' with
                | [| _ |] -> $"{name} alone"
                | names -> asker.AnswerTogether(grouped.Value, names)),
            together = fun _ names -> names |> Array.map (fun name -> $"{name} of {names.Length}"))
    let engine = Engine()
    Assert.Equal("b of 2", engine.Ask(grouped.Value, "b"))
    Assert.Equal("a of 2", engine.Ask(grouped.Value, "a"))
    Assert.Equal("c alone", engine.Ask(grouped.Value, "c"))
    Assert.Equal(3, engine.TimesAnswered "grouped")

[<Fact>]
let ``A group that asks for one of its own answers is a cycle`` () =
    let selfish = ref Unchecked.defaultof<Question<string, string>>
    selfish.Value <-
        Question<string, string>(
            "selfish",
            Key.text,
            Form.text,
            (fun asker name -> asker.Ask(selfish.Value, name)),
            together = fun asker names -> names |> Array.map (fun name -> asker.Ask(selfish.Value, name)))
    let cycle = Assert.Throws<QuestionCycle>(fun () -> Engine().Ask(selfish.Value, "a") |> ignore)
    Assert.Equal<AnswerId list>([ struct ("selfish", "a"); struct ("selfish", "a") ], cycle.Chain)

[<Fact>]
let ``Two askers that each begin one of a group both get its answers`` () =
    for _ in 1..20 do
        // Each waits, the first time its check begins, until the other's has begun too.
        use bothBegun = new CountdownEvent(2)
        let begun () =
            (try bothBegun.Signal() |> ignore with :? InvalidOperationException -> ())
            bothBegun.Wait(TimeSpan.FromSeconds 5.0) |> ignore
        let _, _, checked' = definitionsWith begun (Dictionary(dict [ "a", "b"; "b", "a" ]))
        let engine = Engine()
        let one = onOwnThread (fun () -> engine.Ask(checked', "a"))
        let other = onOwnThread (fun () -> engine.Ask(checked', "b"))
        Assert.True(Task.WaitAll([| one :> Task; other |], TimeSpan.FromSeconds 20.0), "the two askers wait for each other")
        Assert.Equal("a with a,b(b: together)", one.Result)
        Assert.Equal("b with a,b(a: together)", other.Result)
        Assert.Equal(2, engine.TimesAnswered "checked")
