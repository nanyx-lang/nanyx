module Nanyx.Compiler.Tests.Features.Engine.Store

open System.Collections.Generic
open System.IO
open Xunit
open Nanyx.Engine
open Nanyx.Compiler.Tests.TestSupport
open Nanyx.Compiler.Tests.TestSupport.MadeUpQuestions

// The store that keeps the engine's answers on disk (see The store, in The compiler's architecture). A second process
// is a second store opened on the first one's directory, with an engine of its own.

/// The budgets of this file's scenarios, read from `store.budgets` beside it.
let private budgets = lazy (Budget.read (File.ReadAllText(Path.Combine(__SOURCE_DIRECTORY__, "store.budgets"))))

let private within (scenario: string) (work: Map<string, int>) = MadeUpQuestions.within budgets.Value scenario work

/// What a process that asks whether `a` and `b` of `texts` are even, over the store in `directory`, gives and works
/// out, and the fingerprints its engine is left with. The store is saved after. The engine is told of the kinds
/// before it is asked, unless `told` is false.
let private processOver (directory: string) (told: bool) (texts: (string * string) list) =
    use store = Store.Open directory
    let text = textsFrom (Dictionary(dict texts))
    let length = lengthOf text
    let even = evenOf length
    let engine = Engine(store)
    if told then
        engine.Knows text
        engine.Knows length
        engine.Knows even
    let answers, work = engine.Measure(fun () -> engine.Ask(even, "a"), engine.Ask(even, "b"))
    store.Save()
    answers, work, engine.Fingerprints()

[<Fact>]
let ``A second process works out what its budgets allow, and reads from the store only the answers it is asked for`` () =
    withTempDir (fun directory ->
        let first, work, _ = processOver directory true [ "a", "four"; "b", "three" ]
        Assert.Equal((true, false), first)
        within "asked the first time, with a store" work
        let again, work, _ = processOver directory true [ "a", "four"; "b", "three" ]
        Assert.Equal((true, false), again)
        within "asked in a second process, nothing changed" work
        let asLong, work, _ = processOver directory true [ "a", "five"; "b", "three" ]
        Assert.Equal((true, false), asLong)
        within "asked in a second process, one text of two changed to another as long" work
        let longer, work, _ = processOver directory true [ "a", "seven"; "b", "three" ]
        Assert.Equal((false, false), longer)
        within "asked in a second process, one text of two changed to a longer one" work)

[<Fact>]
let ``An answer in the store that read a kind the engine was not told of is worked out again`` () =
    withTempDir (fun directory ->
        processOver directory true [ "a", "four"; "b", "three" ] |> ignore
        let answers, work, _ = processOver directory false [ "a", "four"; "b", "three" ]
        Assert.Equal((true, false), answers)
        within "asked in a second process that was not told of the kinds" work)

[<Fact>]
let ``What an engine has from a store through changes is what one with no store works out`` () =
    withTempDir (fun directory ->
        for a, b in [ "four", "three"; "five", "three"; "seven", "three"; "seven", "eleven!"; "four", "three"; "", "x" ] do
            let _, _, kept = processOver directory true [ "a", a; "b", b ]
            let text = textsFrom (Dictionary(dict [ "a", a; "b", b ]))
            let even = evenOf (lengthOf text)
            let afresh = Engine()
            afresh.Ask(even, "a") |> ignore
            afresh.Ask(even, "b") |> ignore
            Assert.Equal<Map<string * string, Fingerprint>>(afresh.Fingerprints(), kept))

let private idOf (kind: string) (key: string) : AnswerId = struct (kind, key)

/// An answer with the bytes `bytes`, that read `read`.
let private answerOf (bytes: byte array) (read: (AnswerId * Fingerprint) list) : StoredAnswer =
    { Fingerprint = Fingerprint.ofBytes (System.ReadOnlySpan bytes)
      Read = [| for id, had in read -> struct (id, had) |] }

[<Fact>]
let ``What a store keeps is there when it is saved and opened again, and is one segment for each save that kept anything`` () =
    withTempDir (fun directory ->
        let text = answerOf [| 1uy; 2uy; 3uy |] []
        let length = answerOf [| 3uy |] [ idOf "text" "a", text.Fingerprint ]
        (use store = Store.Open directory
         Assert.Equal(ValueNone, store.Answer(idOf "length" "a"))
         store.Keep(idOf "length" "a", length, [| 3uy |])
         // Kept and not yet saved, it is there for this process.
         Assert.Equal(ValueSome length, store.Answer(idOf "length" "a"))
         Assert.Equal<byte array voption>(ValueSome [| 3uy |], store.Blob length.Fingerprint)
         Assert.Equal(0, store.Segments)
         store.Save()
         store.Save()
         Assert.Equal(1, store.Segments))
        use opened = Store.Open directory
        Assert.Equal(1, opened.Segments)
        let found = (opened.Answer(idOf "length" "a")).Value
        Assert.Equal(length.Fingerprint, found.Fingerprint)
        Assert.Equal<struct (AnswerId * Fingerprint)[]>(length.Read, found.Read)
        Assert.Equal<byte array voption>(ValueSome [| 3uy |], opened.Blob length.Fingerprint)
        Assert.Equal(ValueNone, opened.Blob text.Fingerprint))

[<Fact>]
let ``Two processes that save to one store each write a segment, and the next has what both kept`` () =
    withTempDir (fun directory ->
        let one, other = answerOf [| 1uy |] [], answerOf [| 2uy |] []
        (use first = Store.Open directory
         use second = Store.Open directory
         first.Keep(idOf "length" "a", one, [| 1uy |])
         second.Keep(idOf "length" "b", other, [| 2uy |])
         first.Save()
         second.Save())
        use opened = Store.Open directory
        Assert.Equal(2, opened.Segments)
        Assert.Equal<byte array voption>(ValueSome [| 1uy |], opened.Blob one.Fingerprint)
        Assert.Equal<byte array voption>(ValueSome [| 2uy |], opened.Blob other.Fingerprint))

[<Fact>]
let ``A store of many segments is written again as one, without the bytes no answer names any longer`` () =
    withTempDir (fun directory ->
        let first = answerOf [| 0uy |] []
        let mutable last = first
        for save in 0..16 do
            use store = Store.Open directory
            last <- answerOf [| byte save |] []
            // The one answer is kept again by each save, with other bytes; another is kept by each and stays.
            store.Keep(idOf "length" "a", last, [| byte save |])
            store.Keep(idOf "length" (string save), last, [| byte save |])
            store.Save()
        use opened = Store.Open directory
        Assert.Equal(1, opened.Segments)
        Assert.Equal(1, Directory.GetFiles(directory).Length)
        Assert.Equal(ValueSome last, opened.Answer(idOf "length" "a"))
        Assert.Equal<byte array voption>(ValueSome [| 16uy |], opened.Blob last.Fingerprint)
        Assert.Equal<byte array voption>(ValueSome [| 0uy |], opened.Blob first.Fingerprint)
        // Bytes that only an answer since kept again named are gone.
        let forgotten = answerOf [| 200uy |] []
        (use store = Store.Open directory
         store.Keep(idOf "length" "a", forgotten, [| 200uy |])
         store.Save()
         store.Keep(idOf "length" "a", last, [| 16uy |])
         store.Save())
        for _ in 0..16 do
            use store = Store.Open directory
            store.Keep(idOf "length" "z", last, [| 16uy |])
            store.Save()
        use after = Store.Open directory
        Assert.Equal(ValueNone, after.Blob forgotten.Fingerprint)
        Assert.Equal(ValueSome last, after.Answer(idOf "length" "a")))

[<Fact>]
let ``A file that is not a whole segment is passed over`` () =
    withTempDir (fun directory ->
        let kept = answerOf [| 1uy |] []
        (use store = Store.Open directory
         store.Keep(idOf "length" "a", kept, [| 1uy |])
         store.Save())
        let whole = File.ReadAllBytes(Directory.GetFiles(directory)[0])
        File.WriteAllBytes(Path.Combine(directory, "cut-short.segment"), whole[.. whole.Length - 5])
        File.WriteAllBytes(Path.Combine(directory, "empty.segment"), [||])
        File.WriteAllBytes(Path.Combine(directory, "left-while-writing.writing"), whole)
        use opened = Store.Open directory
        Assert.Equal(1, opened.Segments)
        Assert.Equal(ValueSome kept, opened.Answer(idOf "length" "a")))

[<Fact>]
let ``An answer that stands but whose bytes the store no longer has is worked out again`` () =
    withTempDir (fun directory ->
        processOver directory true [ "a", "four"; "b", "three" ] |> ignore
        // The same store without any answer's bytes: its one segment written again with the answers alone.
        let path = Directory.GetFiles(directory)[0]
        let answers =
            use store = Store.Open directory
            [ for kind, key in [ "length", "a"; "length", "b"; "even", "a"; "even", "b" ] -> idOf kind key, (store.Answer(idOf kind key)).Value ]
        File.WriteAllBytes(path, Segment.write [] answers)
        let again, work, _ = processOver directory true [ "a", "four"; "b", "three" ]
        Assert.Equal((true, false), again)
        // Each `even` stands, and is worked out for want of its bytes. Its `length` is then read, and worked out too.
        Assert.Equal<Map<string, int>>(Map [ "even", 2; "even looked at", 2; "length", 2; "length looked at", 2 ], work))
