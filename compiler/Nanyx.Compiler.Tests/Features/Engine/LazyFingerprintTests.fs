module Nanyx.Compiler.Tests.Features.Engine.LazyFingerprints

open Xunit
open Nanyx.Engine

// An answer's fingerprint is of the answer written out, which may cost as much as working it out. The engine works
// one out only to tell whether an answer worked out again is the one it was, or to keep it in a store (see The
// engine, in The compiler's architecture): an answer nothing works out again is never written out. The counts here
// are a budget, as the engine's own are: a change that writes out more, or less, changes them, and says why.

/// A text for each name, with how many times one was fingerprinted; how long each is, and whether that is even, each
/// with how many times an answer of it was written out.
type private Counted() =
    let mutable fingerprinted = 0
    let mutable lengthsWritten = 0
    let mutable evensWritten = 0
    member _.Fingerprinted = fingerprinted
    member _.LengthsWritten = lengthsWritten
    member _.EvensWritten = evensWritten
    member val Text =
        Input<string, string>("text", Key.text, (fun text -> fingerprinted <- fingerprinted + 1; Fingerprint.ofText text), fun name -> failwith $"'{name}' was not told")
    member this.Length =
        let form: Form<int> = { Bytes = (fun length -> lengthsWritten <- lengthsWritten + 1; System.BitConverter.GetBytes length); OfBytes = fun bytes -> System.BitConverter.ToInt32(bytes, 0) }
        let text = this.Text
        Question<string, int>("length", Key.text, form, fun asker name -> (asker.Read(text, name): string).Length)
    member _.EvenOf(length: Question<string, int>) =
        let form: Form<bool> = { Bytes = (fun even -> evensWritten <- evensWritten + 1; System.BitConverter.GetBytes even); OfBytes = fun bytes -> System.BitConverter.ToBoolean(bytes, 0) }
        Question<string, bool>("even", Key.text, form, fun asker name -> asker.Ask(length, name) % 2 = 0)

[<Fact>]
let ``An answer nothing works out again is never written out`` () =
    let counted = Counted()
    let length = counted.Length
    let even = counted.EvenOf length
    let engine = Engine()
    engine.Set(counted.Text, "a", "four")
    Assert.True(engine.Ask(even, "a"))
    Assert.True(engine.Ask(even, "a"))
    Assert.Equal((0, 0), (counted.LengthsWritten, counted.EvensWritten))

[<Fact>]
let ``An answer worked out again is written out as it was and as it is, and what read it is not`` () =
    let counted = Counted()
    let length = counted.Length
    let even = counted.EvenOf length
    let engine = Engine()
    engine.Set(counted.Text, "a", "four")
    Assert.True(engine.Ask(even, "a"))
    // Another text as long: its length is worked out again, and is told to be what it was by its fingerprint then and
    // now. Whether it is even stands, and is not written out.
    engine.Set(counted.Text, "a", "five")
    Assert.True(engine.Ask(even, "a"))
    Assert.Equal((2, 0), (counted.LengthsWritten, counted.EvensWritten))
    Assert.Equal(1, engine.TimesAnswered "even")
    // Asked again with nothing changed, nothing more is written out.
    Assert.True(engine.Ask(even, "a"))
    Assert.Equal((2, 0), (counted.LengthsWritten, counted.EvensWritten))

[<Fact>]
let ``A value told without its fingerprint has one worked out only when what read the value before is looked at`` () =
    let counted = Counted()
    let length = counted.Length
    let engine = Engine()
    engine.SetUnread(counted.Text, "a", "four")
    engine.SetUnread(counted.Text, "b", "three")
    Assert.Equal(4, engine.Ask(length, "a"))
    Assert.Equal(5, engine.Ask(length, "b"))
    Assert.Equal(0, counted.Fingerprinted)
    // `a` is told again, as it was: the two values' fingerprints are worked out where its length is looked at, and
    // are the same, so the length stands. `b`, which was not told again, has none.
    engine.SetUnread(counted.Text, "a", "four")
    Assert.Equal(4, engine.Ask(length, "a"))
    Assert.Equal(5, engine.Ask(length, "b"))
    Assert.Equal(2, counted.Fingerprinted)
    Assert.Equal(2, engine.TimesAnswered "length")
    // Told another, its length is worked out again.
    engine.SetUnread(counted.Text, "a", "sixsix")
    Assert.Equal(6, engine.Ask(length, "a"))
    Assert.Equal(3, counted.Fingerprinted)
    Assert.Equal(3, engine.TimesAnswered "length")

[<Fact>]
let ``An answer kept in a store is written out when it is worked out`` () =
    let counted = Counted()
    let length = counted.Length
    let directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName())
    try
        use store = Store.Open directory
        let engine = Engine store
        engine.Set(counted.Text, "a", "four")
        Assert.Equal(4, engine.Ask(length, "a"))
        Assert.Equal(1, counted.LengthsWritten)
    finally
        if System.IO.Directory.Exists directory then System.IO.Directory.Delete(directory, true)
