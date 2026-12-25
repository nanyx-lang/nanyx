module Nanyx.Compiler.Tests.Features.Engine.KeyHandles

open System.Collections.Generic
open Xunit
open Nanyx.Engine
open Nanyx.Compiler.Tests.TestSupport
open Nanyx.Compiler.Tests.TestSupport.MadeUpQuestions

// A key is a handle within a process (see The engine, in The compiler's architecture): it is written out as text
// once, when the engine first meets it, and after that the engine goes by a handle of its own.

/// A key of two parts, as a definition's name is, written out as `first/second`, and how many times one was.
type private Pair = { First: string; Second: string }

let private pairKey (written: int ref) : Key<Pair> =
    { Text = (fun pair -> written.Value <- written.Value + 1; $"{pair.First}/{pair.Second}")
      OfText = fun text -> (let parts = text.Split '/' in { First = parts[0]; Second = parts[1] }) }

[<Fact>]
let ``A key is written out once, however often it is asked for, looked at and worked out again`` () =
    let written = ref 0
    let texts = Dictionary(dict [ "a", "four"; "b", "three" ])
    let text = textsFrom texts
    // How long the texts of a pair of names are together.
    let both = Question<Pair, int>("both", pairKey written, intForm, fun asker pair -> (asker.Read(text, pair.First)).Length + (asker.Read(text, pair.Second)).Length)
    let twice = Question<Pair, int>("twice", pairKey written, intForm, fun asker pair -> 2 * asker.Ask(both, pair))
    let engine = Engine()
    let pair = { First = "a"; Second = "b" }
    for _ in 1..50 do Assert.Equal(18, engine.Ask(twice, pair))
    // Looked at, and worked out again.
    engine.Set(text, "a", "five")
    Assert.Equal(18, engine.Ask(twice, pair))
    engine.Set(text, "a", "sixsix")
    for _ in 1..50 do Assert.Equal(22, engine.Ask(twice, { First = "a"; Second = "b" }))
    // Once for `twice`'s answer and once for `both`'s.
    Assert.Equal(2, written.Value)

[<Fact>]
let ``What two engines keep for one question's key is each engine's own`` () =
    let one = Dictionary(dict [ "a", "four" ])
    let other = Dictionary(dict [ "a", "sevens!" ])
    // One question, and one input, asked by two engines by turns: each reads its own text.
    let which = ref one
    let text = Input<string, string>("text", Key.text, Fingerprint.ofText, fun name -> which.Value[name])
    let length = lengthOf text
    let first, second = Engine(), Engine()
    for _ in 1..3 do
        which.Value <- one
        Assert.Equal(4, first.Ask(length, "a"))
        which.Value <- other
        Assert.Equal(7, second.Ask(length, "a"))
    Assert.Equal(1, first.TimesAnswered "length")
    Assert.Equal(1, second.TimesAnswered "length")

[<Fact>]
let ``A store holds what an answer read by name, and a second process finds its own handles for them`` () =
    withTempDir (fun directory ->
        let written = ref 0
        let ask (texts: (string * string) list) =
            use store = Store.Open directory
            let text = textsFrom (Dictionary(dict texts))
            let both = Question<Pair, int>("both", pairKey written, intForm, fun asker pair -> (asker.Read(text, pair.First)).Length + (asker.Read(text, pair.Second)).Length)
            let engine = Engine(store)
            engine.Knows text
            let answer, work = engine.Measure(fun () -> engine.Ask(both, { First = "a"; Second = "b" }))
            store.Save()
            answer, work
        Assert.Equal((9, Map [ "both", 1 ]), ask [ "a", "four"; "b", "three" ])
        // Taken from the store, with the two texts it read found by their names and unchanged.
        Assert.Equal((9, Map [ "both from the store", 1; "both looked at", 1 ]), ask [ "a", "four"; "b", "three" ])
        // One of them another length: found by name, and worked out again.
        Assert.Equal((10, Map [ "both", 1; "both looked at", 1 ]), ask [ "a", "fives"; "b", "three" ]))