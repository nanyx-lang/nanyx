module Nanyx.Compiler.Tests.Features.Engine.AskAll

open System.Collections.Generic
open Xunit
open Nanyx.Engine
open Nanyx.Compiler.Tests.TestSupport
open Nanyx.Compiler.Tests.TestSupport.MadeUpQuestions

// A command asking for many answers together (`Engine.AskAll`, see The engine, in The compiler's architecture), over
// the made-up questions of the engine's own tests.

/// The budgets of this file's scenarios, read from `engine.budgets` beside it.
let private budgets = lazy (Budget.read (System.IO.File.ReadAllText(System.IO.Path.Combine(__SOURCE_DIRECTORY__, "engine.budgets"))))

[<Fact>]
let ``Answers asked for together are those asked for one by one, in the order of their keys`` () =
    let names = [ for index in 1..40 -> $"n{index}" ]
    let texts = Dictionary(dict [ for index, name in List.indexed names -> name, String.replicate index "x" ])
    let even = evenOf (lengthOf (textsFrom texts))
    let together = Engine().AskAll(even, names)
    let single = Engine()
    Assert.Equal<bool list>([ for name in names -> single.Ask(even, name) ], List.ofArray together)

[<Fact>]
let ``Asked for together, each answer is worked out once, and what they share once`` () =
    let texts = Dictionary(dict [ "a", "four"; "b", "three" ])
    let length = lengthOf (textsFrom texts)
    // Whether two names' texts are as long as each other: each of the two asks for both lengths.
    let alike =
        Question<string, bool>("alike", Key.text, boolForm, fun asker pair ->
            let names = pair.Split '+'
            asker.Ask(length, names[0]) = asker.Ask(length, names[1]))
    let engine = Engine()
    let answers, work = engine.Measure(fun () -> engine.AskAll(alike, [ "a+b"; "b+a"; "a+a" ]))
    Assert.Equal<bool list>([ false; false; true ], List.ofArray answers)
    MadeUpQuestions.within budgets.Value "three answers asked for together, that share two" work

[<Fact>]
let ``Answers asked for together are worked out at once`` () =
    // Each waits, as it is worked out, until the other is being worked out too: one after the other, neither would end.
    use both = new System.Threading.Barrier(2)
    let met = Question<string, bool>("met", Key.text, boolForm, fun _ _ -> both.SignalAndWait(System.TimeSpan.FromSeconds 30.0))
    Assert.Equal<bool list>([ true; true ], List.ofArray (Engine().AskAll(met, [ "a"; "b" ])))

[<Fact>]
let ``Two answers asked for together that each ask for the other are a cycle`` () =
    let engine = Engine()
    use bothStarted = new System.Threading.CountdownEvent(2)
    let started () =
        (try bothStarted.Signal() |> ignore with :? System.InvalidOperationException -> ())
        bothStarted.Wait(System.TimeSpan.FromSeconds 5.0) |> ignore
    let mutable other = Unchecked.defaultof<Question<string, int>>
    let each =
        Question<string, int>("each", Key.text, intForm, fun asker name ->
            started ()
            asker.Ask(other, (if name = "a" then "b" else "a")) + 1)
    other <- each
    // The failure is the cycle itself, not that one of several askings failed.
    Assert.Throws<QuestionCycle>(fun () -> engine.AskAll(each, [ "a"; "b" ]) |> ignore) |> ignore

[<Fact>]
let ``Asking for no answers, or for one, asks for those`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let length = lengthOf (textsFrom texts)
    let engine = Engine()
    Assert.Empty(engine.AskAll(length, []))
    Assert.Equal<int list>([ 4 ], List.ofArray (engine.AskAll(length, [ "a" ])))