module Nanyx.Compiler.Tests.Features.Engine.AskForward

open System.Collections.Generic
open Xunit
open Nanyx.Engine
open Nanyx.Compiler.Tests.TestSupport
open Nanyx.Compiler.Tests.TestSupport.MadeUpQuestions

// Asking forward from the inputs that changed (see The engine, in The compiler's architecture): the engine keeps,
// with each answer, the answers that read it, and after a change looks only at what the change reaches that way.

/// The budgets of this file's scenarios, read from `engine.budgets` beside it.
let private budgets = lazy (Budget.read (System.IO.File.ReadAllText(System.IO.Path.Combine(__SOURCE_DIRECTORY__, "engine.budgets"))))

[<Fact>]
let ``A change to one input of many looks at what it reaches, however many the engine holds`` () =
    for held in [ 2; 50; 500 ] do
        let names = [ for index in 1..held -> $"n{index}" ]
        let texts = Dictionary(dict [ for name in names -> name, "four" ])
        let text = textsFrom texts
        let even = evenOf (lengthOf text)
        let engine = Engine()
        let askAll () = for name in names do engine.Ask(even, name) |> ignore
        askAll ()
        engine.Set(text, "n1", "seven")
        MadeUpQuestions.within budgets.Value "one text of many changed to a longer one" (engine.Measure askAll |> snd)

[<Fact>]
let ``An answer is reached by a change to what it read the last time it was worked out, and not to what it read before`` () =
    let texts = Dictionary(dict [ "which", "a"; "a", "four"; "b", "three" ])
    let text = textsFrom texts
    let length = lengthOf text
    // The length of the text the text `which` names.
    let chosen = Question<unit, int>("chosen", { Text = (fun () -> ""); OfText = ignore }, intForm, fun asker () -> asker.Ask(length, asker.Read(text, "which")))
    let engine = Engine()
    Assert.Equal(4, engine.Ask(chosen, ()))
    engine.Set(text, "which", "b")
    Assert.Equal(5, engine.Ask(chosen, ()))
    // It read `b` last, not `a`: a change to `a` doesn't reach it, and it is not so much as looked at.
    engine.Set(text, "a", "sixsix")
    let answer, work = engine.Measure(fun () -> engine.Ask(chosen, ()))
    Assert.Equal(5, answer)
    Assert.Equal<Map<string, int>>(Map.empty, work)
    // A change to `b` does.
    engine.Set(text, "b", "sevens!")
    Assert.Equal(7, engine.Ask(chosen, ()))

[<Fact>]
let ``A change reaches an answer through every answer between them, and stops where one comes out as it was`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let text = textsFrom texts
    let even = evenOf (lengthOf text)
    // Whether a name's text has an odd length: three answers deep.
    let odd = Question<string, bool>("odd", Key.text, boolForm, fun asker name -> not (asker.Ask(even, name)))
    let engine = Engine()
    Assert.False(engine.Ask(odd, "a"))
    // Another text as long: its length is worked out and is what it was, so the two after it are looked at and stand.
    engine.Set(text, "a", "five")
    let answer, work = engine.Measure(fun () -> engine.Ask(odd, "a"))
    Assert.False answer
    MadeUpQuestions.within budgets.Value "a text three answers down changed to another as long" work
    // A longer one: each is worked out.
    engine.Set(text, "a", "seven")
    Assert.True(engine.Ask(odd, "a"))

[<Fact>]
let ``An answer taken from a store is reached by a change once it has been found to stand`` () =
    withTempDir (fun directory ->
        let ask (texts: (string * string) list) (change: (string * string) option) =
            use store = Store.Open directory
            let table = Dictionary(dict texts)
            let text = textsFrom table
            let even = evenOf (lengthOf text)
            let engine = Engine(store)
            engine.Knows text
            let first = engine.Ask(even, "a")
            let after =
                change |> Option.map (fun (name, value) ->
                    engine.Set(text, name, value)
                    engine.Measure(fun () -> engine.Ask(even, "a")))
            store.Save()
            first, after
        Assert.Equal((true, None), ask [ "a", "four" ] None)
        // A second process takes the answer from the store, and nothing has told it what read what until it looks.
        let first, after = ask [ "a", "four" ] (Some ("a", "seven"))
        Assert.True first
        let changed, work = after.Value
        Assert.False changed
        MadeUpQuestions.within budgets.Value "one text of many changed to a longer one" work)