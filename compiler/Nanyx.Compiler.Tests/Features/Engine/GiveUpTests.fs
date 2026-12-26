module Nanyx.Compiler.Tests.Features.Engine.GiveUp

open System
open System.Collections.Generic
open System.Threading
open Xunit
open Nanyx.Engine
open Nanyx.Compiler.Tests.TestSupport.MadeUpQuestions

// Giving an asking up (see The engine, in The compiler's architecture): when an input changes while a command's
// question is being answered, the engine stops that work at the next thing it asks, and gives the command nothing.

/// A question that reads the text of its name, says it has, and waits to be let on before it gives the length.
let private waitingLength (text: Input<string, string>) (reached: ManualResetEventSlim) (letOn: ManualResetEventSlim) =
    Question<string, int>("waiting", Key.text, intForm, fun asker name ->
        let length = (asker.Read(text, name)).Length
        reached.Set()
        Assert.True(letOn.Wait(TimeSpan.FromSeconds 30.0), "the test never let the answer on")
        length)

[<Fact>]
let ``An asking under way when an input changes is given up, and the next gives what is so now`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let text = textsFrom texts
    use reached = new ManualResetEventSlim()
    use letOn = new ManualResetEventSlim()
    let waiting = waitingLength text reached letOn
    let engine = Engine()
    let asking = onOwnThread (fun () -> try Some (engine.Ask(waiting, "a")) with AskingGivenUp -> None)
    Assert.True(reached.Wait(TimeSpan.FromSeconds 30.0))
    // It has read `four`. The text changes, and it goes on: its answer is of a text that is no longer there.
    engine.Set(text, "a", "sevens!")
    letOn.Set()
    Assert.Equal(None, asking.Result)
    // The answer it finished is kept, and not known to stand: asked again, it is looked at and worked out again.
    let answer, work = engine.Measure(fun () -> engine.Ask(waiting, "a"))
    Assert.Equal(7, answer)
    Assert.Equal<Map<string, int>>(Map [ "waiting", 1; "waiting looked at", 1 ], work)

[<Fact>]
let ``An engine that gives nothing up lets an asking go on, and the next finds what it finished not to stand`` () =
    let texts = Dictionary(dict [ "a", "four" ])
    let text = textsFrom texts
    use reached = new ManualResetEventSlim()
    use letOn = new ManualResetEventSlim()
    let waiting = waitingLength text reached letOn
    let engine = Engine(GivesUp = false)
    let asking = onOwnThread (fun () -> engine.Ask(waiting, "a"))
    Assert.True(reached.Wait(TimeSpan.FromSeconds 30.0))
    engine.Set(text, "a", "sevens!")
    letOn.Set()
    // It read `four`, and says so: a command that read a file while it was saved is given what it read.
    Assert.Equal(4, asking.Result)
    // The next asking is not: the answer is looked at, and worked out again.
    let answer, work = engine.Measure(fun () -> engine.Ask(waiting, "a"))
    Assert.Equal(7, answer)
    Assert.Equal<Map<string, int>>(Map [ "waiting", 1; "waiting looked at", 1 ], work)

[<Fact>]
let ``An asking given up stops at the next thing it asks`` () =
    let texts = Dictionary(dict [ "a", "four"; "b", "three" ])
    let text = textsFrom texts
    let length = lengthOf text
    use reached = new ManualResetEventSlim()
    use letOn = new ManualResetEventSlim()
    let asked = ref 0
    // The length of `a`, and then, once it is let on, that of `b`.
    let both =
        Question<unit, int>("both", { Text = (fun () -> ""); OfText = ignore }, intForm, fun asker () ->
            let first = asker.Ask(length, "a")
            reached.Set()
            Assert.True(letOn.Wait(TimeSpan.FromSeconds 30.0), "the test never let the answer on")
            asked.Value <- asked.Value + 1
            first + asker.Ask(length, "b"))
    let engine = Engine()
    let asking = onOwnThread (fun () -> try Some (engine.Ask(both, ())) with AskingGivenUp -> None)
    Assert.True(reached.Wait(TimeSpan.FromSeconds 30.0))
    // A change to a text it never read: the asking is given up all the same, since its command is told of the change.
    engine.Set(text, "c", "x")
    letOn.Set()
    Assert.Equal(None, asking.Result)
    Assert.Equal(1, asked.Value)
    // The length of `b` was never worked out, and `both` was never finished.
    Assert.Equal(1, engine.TimesAnswered "length")
    Assert.Equal(0, engine.TimesAnswered "both")
    // What it finished before the change, the length of `a`, stands: the next asking works out what was left.
    reached.Reset()
    let answer, work = engine.Measure(fun () -> engine.Ask(both, ()))
    Assert.Equal(9, answer)
    Assert.Equal<Map<string, int>>(Map [ "both", 1; "length", 1 ], work)

[<Fact>]
let ``Answers asked for together are given up together`` () =
    let texts = Dictionary(dict [ "a", "four"; "b", "three" ])
    let text = textsFrom texts
    use reached = new CountdownEvent(2)
    use letOn = new ManualResetEventSlim()
    let waiting =
        Question<string, int>("waiting", Key.text, intForm, fun asker name ->
            let length = (asker.Read(text, name)).Length
            // Signalled by the first two workings out; those of the asking that follows find it done.
            (try reached.Signal() |> ignore with :? InvalidOperationException -> ())
            Assert.True(letOn.Wait(TimeSpan.FromSeconds 30.0), "the test never let the answer on")
            length)
    let engine = Engine()
    let asking = onOwnThread (fun () -> try Some (engine.AskAll(waiting, [ "a"; "b" ])) with AskingGivenUp -> None)
    Assert.True(reached.Wait(TimeSpan.FromSeconds 30.0))
    engine.Set(text, "a", "sevens!")
    letOn.Set()
    Assert.Equal(None, asking.Result)
    Assert.Equal<int list>([ 7; 5 ], List.ofArray (engine.AskAll(waiting, [ "a"; "b" ])))

[<Fact>]
let ``What an engine keeps through inputs that change as it is asked is what one that starts from the last works out`` () =
    let names = [ for index in 1..12 -> $"n{index}" ]
    let texts = Dictionary(dict [ for name in names -> name, "four" ])
    let text = textsFrom texts
    let even = evenOf (lengthOf text)
    // Whether an even number of the texts have an even length: one answer that reads every other.
    let all = Question<unit, bool>("all", { Text = (fun () -> ""); OfText = ignore }, boolForm, fun asker () -> (names |> List.filter (fun name -> asker.Ask(even, name)) |> List.length) % 2 = 0)
    let engine = Engine()
    let last = Dictionary(texts)
    let stop = ref false
    // One thread asks again and again, and is given up again and again. Another changes the texts as it does.
    let asker =
        onOwnThread (fun () ->
            let mutable given, givenUp = 0, 0
            while not (Volatile.Read &stop.contents) do
                try
                    engine.Ask(all, ()) |> ignore
                    given <- given + 1
                with AskingGivenUp -> givenUp <- givenUp + 1
            given, givenUp)
    let random = Random 20261225
    for _ in 1..3000 do
        let name = names[random.Next names.Length]
        let value = String.replicate (random.Next(1, 6)) "x"
        last[name] <- value
        engine.Set(text, name, value)
    Volatile.Write(&stop.contents, true)
    asker.Result |> ignore
    // With the texts at rest, what the engine gives and keeps is what a fresh one works out from them.
    let answer = engine.Ask(all, ())
    let afresh = Engine()
    let freshText = textsFrom last
    let freshEven = evenOf (lengthOf freshText)
    let freshAll = Question<unit, bool>("all", { Text = (fun () -> ""); OfText = ignore }, boolForm, fun asker () -> (names |> List.filter (fun name -> asker.Ask(freshEven, name)) |> List.length) % 2 = 0)
    Assert.Equal(afresh.Ask(freshAll, ()), answer)
    // An answer the last asking didn't reach again may be older than the texts, and is then not known to stand: each
    // is asked for, and what the engine has after that is the fresh engine's.
    for name in names do engine.Ask(even, name) |> ignore
    Assert.Equal<Map<string * string, Fingerprint>>(afresh.Fingerprints(), engine.Fingerprints())