module Nanyx.Compiler.Tests.Features.Engine.Engine

open System.Collections.Generic
open System.Threading.Tasks
open Xunit
open Nanyx.Engine
open Nanyx.Compiler.Tests.TestSupport.MadeUpQuestions

// The engine that answers the compiler's questions (see The compiler's architecture, in the docs' Work in progress
// section). The questions here are made up: a text for each name, how long it is, and whether that is even.


[<Fact>]
let ``An answer is worked out once, and given again without being worked out`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let length = lengthOf (textsFrom texts)
    let engine = Engine()
    Assert.Equal(4, engine.Ask(length, "a"))
    Assert.Equal(4, engine.Ask(length, "a"))
    Assert.Equal(1, engine.TimesAnswered "length")

[<Fact>]
let ``An answer is worked out again when what it read has changed, and not when something else has`` () =
    let texts = Dictionary(dict [ "a", "four"; "b", "three" ])
    let text = textsFrom texts
    let length = lengthOf text
    let engine = Engine()
    Assert.Equal(4, engine.Ask(length, "a"))
    Assert.Equal(5, engine.Ask(length, "b"))
    engine.Set(text, "a", "sixsix")
    Assert.Equal(6, engine.Ask(length, "a"))
    Assert.Equal(5, engine.Ask(length, "b"))
    // `a` twice, `b` once: `b` read nothing that changed.
    Assert.Equal(3, engine.TimesAnswered "length")

[<Fact>]
let ``An answer that comes out as it was leaves what read it standing`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let text = textsFrom texts
    let length = lengthOf text
    let even = evenOf length
    let engine = Engine()
    Assert.True(engine.Ask(even, "a"))
    // Another text as long: its length is worked out again, and is what it was, so whether it is even is not.
    engine.Set(text, "a", "five")
    Assert.True(engine.Ask(even, "a"))
    Assert.Equal(2, engine.TimesAnswered "length")
    Assert.Equal(1, engine.TimesAnswered "even")
    // A longer one: both are.
    engine.Set(text, "a", "seven")
    Assert.False(engine.Ask(even, "a"))
    Assert.Equal(3, engine.TimesAnswered "length")
    Assert.Equal(2, engine.TimesAnswered "even")

[<Fact>]
let ``An input set to the value it has changes nothing`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let text = textsFrom texts
    let length = lengthOf text
    let engine = Engine()
    Assert.Equal(4, engine.Ask(length, "a"))
    engine.Set(text, "a", "four")
    Assert.Equal(4, engine.Ask(length, "a"))
    Assert.Equal(1, engine.TimesAnswered "length")

[<Fact>]
let ``An input is loaded when it is first read, and again only when the engine is told to`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let text = textsFrom texts
    let length = lengthOf text
    let engine = Engine()
    Assert.Equal(4, engine.Ask(length, "a"))
    texts["a"] <- "sixsix"
    Assert.Equal(4, engine.Ask(length, "a"))
    engine.Reload(text, "a")
    Assert.Equal(6, engine.Ask(length, "a"))

[<Fact>]
let ``An answer depends on what it read the last time it was worked out, and no longer on what it read before`` () =
    let texts = Dictionary(dict [ "which", "a"; "a", "four"; "b", "three" ])
    let text = textsFrom texts
    let length = lengthOf text
    // The length of the text the text `which` names.
    let chosen = Question<unit, int>("chosen", { Text = (fun () -> ""); OfText = ignore }, intForm, fun asker () -> asker.Ask(length, asker.Read(text, "which")))
    let engine = Engine()
    Assert.Equal(4, engine.Ask(chosen, ()))
    engine.Set(text, "which", "b")
    Assert.Equal(5, engine.Ask(chosen, ()))
    Assert.Equal(2, engine.TimesAnswered "chosen")
    // It read `b` last, not `a`: a change to `a` is nothing to it.
    engine.Set(text, "a", "sixsix")
    Assert.Equal(5, engine.Ask(chosen, ()))
    Assert.Equal(2, engine.TimesAnswered "chosen")

[<Fact>]
let ``A question that asks for its own answer through another is a cycle, which names each on the way`` () =
    let engine = Engine()
    let mutable second = Unchecked.defaultof<Question<string, int>>
    let first = Question<string, int>("first", Key.text, intForm, fun asker name -> asker.Ask(second, name) + 1)
    second <- Question<string, int>("second", Key.text, intForm, fun asker name -> asker.Ask(first, name) + 1)
    let cycle = Assert.Throws<QuestionCycle>(fun () -> engine.Ask(first, "a") |> ignore)
    Assert.Equal<AnswerId list>([ struct ("first", "a"); struct ("second", "a"); struct ("first", "a") ], cycle.Chain)
    // Nothing is kept of an answer that was never reached.
    Assert.Equal(0, engine.TimesAnswered "first")

[<Fact>]
let ``Two askers that each ask for what the other is working out are a cycle, not a wait without end`` () =
    let engine = Engine()
    // Each waits, the first time it is worked out, until the other has started too.
    use bothStarted = new System.Threading.CountdownEvent(2)
    let started () =
        (try bothStarted.Signal() |> ignore with :? System.InvalidOperationException -> ())
        bothStarted.Wait(System.TimeSpan.FromSeconds 5.0) |> ignore
    let mutable second = Unchecked.defaultof<Question<string, int>>
    let first = Question<string, int>("first", Key.text, intForm, fun asker name ->
        started ()
        asker.Ask(second, name) + 1)
    second <- Question<string, int>("second", Key.text, intForm, fun asker name ->
        started ()
        asker.Ask(first, name) + 1)
    let asking (work: unit -> int) = onOwnThread (fun () -> try work () |> ignore; false with QuestionCycle _ -> true)
    let one = asking (fun () -> engine.Ask(first, "a"))
    let other = asking (fun () -> engine.Ask(second, "a"))
    Assert.True(Task.WaitAll([| one :> Task; other |], System.TimeSpan.FromSeconds 10.0), "the two askers wait for each other")
    Assert.True(one.Result && other.Result)

[<Fact>]
let ``An answer asked for by many at once is worked out once`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let slow = Question<string, int>("slow", Key.text, intForm, fun asker name ->
        System.Threading.Thread.Sleep 20
        (asker.Read(textsFrom texts, name)).Length)
    let engine = Engine()
    let answers = Array.zeroCreate 16
    Parallel.For(0, 16, fun index -> answers[index] <- engine.Ask(slow, "a")) |> ignore
    Assert.All(answers, fun answer -> Assert.Equal(4, answer))
    Assert.Equal(1, engine.TimesAnswered "slow")

[<Fact>]
let ``Work that moves to another thread still asks through its asker`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let text = textsFrom texts
    let length = lengthOf text
    // As the checker does for its stack: the answer is worked out on a thread of its own.
    let moved = Question<string, int>("moved", Key.text, intForm, fun asker name -> Nanyx.LargeStack.run (fun () -> asker.Ask(length, name) * 2))
    let engine = Engine()
    Assert.Equal(8, engine.Ask(moved, "a"))
    engine.Set(text, "a", "sixsix")
    Assert.Equal(12, engine.Ask(moved, "a"))

[<Fact>]
let ``A fingerprint is its value's: the same for the same text, another for another, and for parts in another order`` () =
    Assert.Equal(Fingerprint.ofText "four", Fingerprint.ofText "four")
    Assert.NotEqual(Fingerprint.ofText "four", Fingerprint.ofText "five")
    let a, b = Fingerprint.ofText "a", Fingerprint.ofText "b"
    Assert.Equal(Fingerprint.ofParts [ a; b ], Fingerprint.ofParts [ a; b ])
    Assert.NotEqual(Fingerprint.ofParts [ a; b ], Fingerprint.ofParts [ b; a ])
    Assert.NotEqual(Fingerprint.ofParts [ a ], Fingerprint.ofParts [ a; a ])
    Assert.Equal(32, (string a).Length)

[<Fact>]
let ``A chain of answers longer than a thread's stack is worked out, and looked at again, without running out of it`` () =
    let texts = Dictionary(dict [ "start", "0" ])
    let text = textsFrom texts
    let depth = ref Unchecked.defaultof<Question<int, int>>
    depth.Value <-
        Question<int, int>(
            "depth",
            { Text = string; OfText = int },
            intForm,
            fun asker level -> if level = 0 then int (asker.Read(text, "start")) else asker.Ask(depth.Value, level - 1) + 1
        )
    let engine = Engine()
    let levels = 200_000
    Assert.Equal(levels, engine.Ask(depth.Value, levels))
    // Each answer of the chain is looked at, from the last down, and worked out again from the first up.
    engine.Set(text, "start", "5")
    Assert.Equal(levels + 5, engine.Ask(depth.Value, levels))
    Assert.Equal(2 * (levels + 1), engine.TimesAnswered "depth")
