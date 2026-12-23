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

/// A segment's bytes: `blobs` by fingerprint, and `answers`.
let private segmentOf (blobs: (Fingerprint * byte array) list) (answers: (AnswerId * StoredAnswer) list) : byte array =
    use stream = new MemoryStream()
    Segment.write stream blobs answers
    stream.ToArray()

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
        File.WriteAllBytes(path, segmentOf [] answers)
        let again, work, _ = processOver directory true [ "a", "four"; "b", "three" ]
        Assert.Equal((true, false), again)
        // Each `even` stands, and is worked out for want of its bytes. Its `length` is then read, and worked out too.
        Assert.Equal<Map<string, int>>(Map [ "even", 2; "even looked at", 2; "length", 2; "length looked at", 2 ], work))

/// The one segment of the store in `directory`, and its bytes.
let private onlySegment (directory: string) =
    let path = Assert.Single(Directory.GetFiles(directory, "*.segment"))
    path, File.ReadAllBytes path

[<Fact>]
let ``A segment whose index is damaged is passed over and removed, whatever the damage`` () =
    let kept = answerOf [| 1uy; 2uy; 3uy |] []
    let whole = segmentOf [ kept.Fingerprint, [| 1uy; 2uy; 3uy |] ] [ idOf "length" "a", kept ]
    // The index starts after the three bytes of the one answer, with how many answers' bytes there are.
    let damaged (change: byte array -> unit) =
        let bytes = Array.copy whole
        change bytes
        bytes
    let damages =
        [ "a count far too large", damaged (fun bytes -> System.BitConverter.GetBytes(System.Int32.MaxValue).CopyTo(bytes, 3))
          "a count below nothing", damaged (fun bytes -> System.BitConverter.GetBytes(-1).CopyTo(bytes, 3))
          "bytes placed outside the file", damaged (fun bytes -> System.BitConverter.GetBytes(1_000_000L).CopyTo(bytes, 3 + 4 + 16))
          "an answer of an id that is not in the table", damaged (fun bytes -> bytes[bytes.Length - 12 - 24] <- 200uy)
          "an index of other bytes", damaged (fun bytes -> for at in 3 .. bytes.Length - 13 do bytes[at] <- 0xFFuy)
          "an index that starts after the file's end", damaged (fun bytes -> System.BitConverter.GetBytes(System.Int64.MaxValue).CopyTo(bytes, bytes.Length - 12)) ]
    for name, bytes in damages do
        withTempDir (fun directory ->
            let path = Path.Combine(directory, "damaged.segment")
            File.WriteAllBytes(path, bytes)
            use store = Store.Open directory
            Assert.True((store.Segments = 0), name)
            Assert.True((store.Answer(idOf "length" "a") = ValueNone), name)
            Assert.False(File.Exists path, name))
    // The same bytes undamaged are a segment.
    withTempDir (fun directory ->
        File.WriteAllBytes(Path.Combine(directory, "whole.segment"), whole)
        use store = Store.Open directory
        Assert.Equal(ValueSome kept, store.Answer(idOf "length" "a")))

[<Fact>]
let ``Bytes on disk that are not the bytes their fingerprint is of are bytes the store doesn't have`` () =
    withTempDir (fun directory ->
        let kept = answerOf [| 1uy; 2uy; 3uy |] []
        (use store = Store.Open directory
         store.Keep(idOf "length" "a", kept, [| 1uy; 2uy; 3uy |])
         store.Save())
        let path, bytes = onlySegment directory
        bytes[1] <- 9uy
        File.WriteAllBytes(path, bytes)
        use store = Store.Open directory
        // The answer is known, and its bytes are not there to read.
        Assert.Equal(ValueSome kept, store.Answer(idOf "length" "a"))
        Assert.Equal<byte array voption>(ValueNone, store.Blob kept.Fingerprint))

[<Fact>]
let ``An answer whose bytes on disk have been changed is worked out again, and the command goes on`` () =
    withTempDir (fun directory ->
        processOver directory true [ "a", "four"; "b", "three" ] |> ignore
        let path, bytes = onlySegment directory
        // Every byte of the answers' bytes, which come first: each is one of `even` or four of `length`.
        for at in 0..9 do bytes[at] <- bytes[at] ^^^ 0x55uy
        File.WriteAllBytes(path, bytes)
        let again, work, _ = processOver directory true [ "a", "four"; "b", "three" ]
        Assert.Equal((true, false), again)
        Assert.Equal(2, work |> Map.find "even")
        Assert.False(work.ContainsKey "even from the store"))

[<Fact>]
let ``A file left by a process that stopped while writing is removed once it is old, and one being written is left`` () =
    withTempDir (fun directory ->
        let abandoned = Path.Combine(directory, "abandoned.writing")
        let beingWritten = Path.Combine(directory, "now.writing")
        File.WriteAllBytes(abandoned, [| 1uy |])
        File.WriteAllBytes(beingWritten, [| 1uy |])
        File.SetLastWriteTimeUtc(abandoned, System.DateTime.UtcNow.AddHours -2.0)
        use store = Store.Open directory
        Assert.False(File.Exists abandoned)
        Assert.True(File.Exists beingWritten))

[<Fact>]
let ``The bytes of an answer since worked out again are let go before the store is saved`` () =
    withTempDir (fun directory ->
        use store = Store.Open directory
        let bytesOf (round: int) : byte array = Array.create 1000 (byte round)
        for round in 1..50 do
            store.Keep(idOf "length" "a", answerOf (bytesOf round) [], bytesOf round)
        // One answer, the last, and its thousand bytes.
        Assert.Equal(1000L, store.UnsavedBytes)
        // Two answers with the same bytes hold them once, and they stay while either names them.
        store.Keep(idOf "length" "b", answerOf (bytesOf 50) [], bytesOf 50)
        Assert.Equal(1000L, store.UnsavedBytes)
        store.Keep(idOf "length" "a", answerOf (bytesOf 51) [], bytesOf 51)
        Assert.Equal(2000L, store.UnsavedBytes)
        Assert.Equal<byte array voption>(ValueSome(bytesOf 50), store.Blob((answerOf (bytesOf 50) []).Fingerprint))
        store.Save()
        Assert.Equal(0L, store.UnsavedBytes))

[<Fact>]
let ``Many threads keep, read and save at once, and the next process has every answer`` () =
    withTempDir (fun directory ->
        let threads, each = 8, 200
        let bytesOf (thread: int) (index: int) : byte array = System.BitConverter.GetBytes(thread * 100_000 + index)
        (use store = Store.Open directory
         System.Threading.Tasks.Parallel.For(0, threads, fun thread ->
             for index in 0 .. each - 1 do
                 let bytes = bytesOf thread index
                 let answer = answerOf bytes []
                 store.Keep(idOf "length" $"{thread}-{index}", answer, bytes)
                 Assert.Equal<byte array voption>(ValueSome bytes, store.Blob answer.Fingerprint)
                 if index % 25 = 0 then store.Save())
         |> ignore
         store.Save())
        use opened = Store.Open directory
        for thread in 0 .. threads - 1 do
            for index in 0 .. each - 1 do
                let bytes = bytesOf thread index
                let answer = (opened.Answer(idOf "length" $"{thread}-{index}")).Value
                Assert.Equal<byte array voption>(ValueSome bytes, opened.Blob answer.Fingerprint))
