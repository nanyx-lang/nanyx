namespace Nanyx.Engine

open System
open System.Collections.Generic
open System.IO
open System.Text
open Microsoft.Win32.SafeHandles

/// What a question or an input is known by in an engine: its kind's name and its key, written out.
type AnswerId = (struct (string * string))

/// What is kept of an answer besides the answer: its fingerprint, and what working it out read, in the order it read
/// it, each with the fingerprint it had.
[<Struct>]
type StoredAnswer =
    { Fingerprint: Fingerprint
      Read: struct (AnswerId * Fingerprint)[] }

/// One file of a store: answers and the bytes of answers, written once and never changed. The bytes come first, then
/// an index of them and the answers, then where the index starts. So opening one reads its index and no answer's
/// bytes.
module internal Segment =
    let private magic = 0x5358594E // "NYXS"
    let extension = ".segment"

    /// A segment's bytes: `blobs` by fingerprint, and `answers`.
    let write (blobs: (Fingerprint * byte array) seq) (answers: (AnswerId * StoredAnswer) seq) : byte array =
        use bytes = new MemoryStream()
        use writer = new BinaryWriter(bytes, Encoding.UTF8)
        let fingerprint (value: Fingerprint) =
            writer.Write value.High
            writer.Write value.Low
        let blobs = Array.ofSeq blobs
        let answers = Array.ofSeq answers
        let places = blobs |> Array.map (fun (_, blob) ->
            let at = bytes.Position
            writer.Write blob
            at)
        let index = bytes.Position
        writer.Write blobs.Length
        for (of', blob), at in Array.zip blobs places do
            fingerprint of'
            writer.Write at
            writer.Write blob.Length
        // An answer and what it read are named by their places in a table of each kind and each id written once.
        let kinds = Dictionary<string, int>()
        let ids = Dictionary<AnswerId, int>()
        let idsInOrder = ResizeArray<AnswerId>()
        let idOf (id: AnswerId) =
            match ids.TryGetValue id with
            | true, at -> at
            | false, _ ->
                let struct (kind, _) = id
                if not (kinds.ContainsKey kind) then kinds[kind] <- kinds.Count
                ids[id] <- ids.Count
                idsInOrder.Add id
                ids.Count - 1
        for id, answer in answers do
            idOf id |> ignore
            for struct (read, _) in answer.Read do idOf read |> ignore
        writer.Write kinds.Count
        for kind in kinds |> Seq.sortBy _.Value do writer.Write kind.Key
        writer.Write idsInOrder.Count
        for struct (kind, key) in idsInOrder do
            writer.Write kinds[kind]
            writer.Write key
        writer.Write answers.Length
        for id, answer in answers do
            writer.Write(idOf id)
            fingerprint answer.Fingerprint
            writer.Write answer.Read.Length
            for struct (read, had) in answer.Read do
                writer.Write(idOf read)
                fingerprint had
        writer.Write index
        writer.Write magic
        writer.Flush()
        bytes.ToArray()

    let private readExactly (file: SafeFileHandle) (at: int64) (length: int) : byte array =
        let bytes = Array.zeroCreate length
        let mutable have = 0
        while have < length do
            let got = RandomAccess.Read(file, Span(bytes, have, length - have), at + int64 have)
            if got = 0 then raise (EndOfStreamException())
            have <- have + got
        bytes

    /// The bytes of the answer at `at` in `file`, `length` long.
    let blob (file: SafeFileHandle) (at: int64) (length: int) : byte array = readExactly file at length

    /// The index of `file`: where each answer's bytes are, and the answers. None if `file` is not a whole segment,
    /// as one cut short by a machine that stopped is not.
    let index (file: SafeFileHandle) : ((Fingerprint * int64 * int)[] * (AnswerId * StoredAnswer)[]) option =
        let length = RandomAccess.GetLength file
        if length < 12L then None
        else
            let foot = readExactly file (length - 12L) 12
            let start = BitConverter.ToInt64(foot, 0)
            if BitConverter.ToInt32(foot, 8) <> magic || start < 0L || start > length - 12L then None
            else
                try
                    use reader = new BinaryReader(new MemoryStream(readExactly file start (int (length - 12L - start))), Encoding.UTF8)
                    let fingerprint () =
                        let high = reader.ReadUInt64()
                        { High = high; Low = reader.ReadUInt64() }
                    let blobs = Array.init (reader.ReadInt32()) (fun _ ->
                        let of' = fingerprint ()
                        let at = reader.ReadInt64()
                        of', at, reader.ReadInt32())
                    let kinds = Array.init (reader.ReadInt32()) (fun _ -> reader.ReadString())
                    let ids = Array.init (reader.ReadInt32()) (fun _ ->
                        let kind = kinds[reader.ReadInt32()]
                        (struct (kind, reader.ReadString()): AnswerId))
                    let answers = Array.init (reader.ReadInt32()) (fun _ ->
                        let id = ids[reader.ReadInt32()]
                        let of' = fingerprint ()
                        let read = Array.init (reader.ReadInt32()) (fun _ ->
                            let read = ids[reader.ReadInt32()]
                            struct (read, fingerprint ()))
                        id, { Fingerprint = of'; Read = read })
                    Some(blobs, answers)
                with
                | :? EndOfStreamException
                | :? IndexOutOfRangeException
                | :? OverflowException -> None

/// Answers on disk, for every process (see The store, in The compiler's architecture). A store is a directory of
/// segments. A process reads the index of each when it opens the store, and writes what it has worked out since as
/// one new segment when it saves: written whole beside its place and renamed into it, so a reader never sees half of
/// one, and two processes that save at once each write their own. No file of a store is ever changed.
///
/// An answer's bytes are read when the answer is asked for and not before: an answer that stands is known to by its
/// fingerprint alone.
[<Sealed; AllowNullLiteral>]
type Store private (directory: string) =
    /// More segments than this are written again as one when the store is saved.
    static let mostSegments = 16

    let gate = obj ()
    let segments = ResizeArray<struct (string * SafeFileHandle)>()
    let answers = Dictionary<AnswerId, StoredAnswer>()
    /// Where the bytes of each answer on disk are.
    let places = Dictionary<Fingerprint, struct (SafeFileHandle * int64 * int)>()
    /// What has been kept since the store was last saved.
    let unsavedAnswers = Dictionary<AnswerId, StoredAnswer>()
    let unsavedBlobs = Dictionary<Fingerprint, byte array>()

    /// Opens the segment at `path` and takes in its index. A later segment's answer is the one kept.
    let take (path: string) =
        // Another process may delete it, having written it again with others as one.
        let file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read ||| FileShare.Delete)
        match Segment.index file with
        | Some(blobs, found) ->
            segments.Add(struct (path, file))
            for of', at, length in blobs do places[of'] <- struct (file, at, length)
            for id, answer in found do answers[id] <- answer
        | None -> file.Dispose()

    /// Writes a segment's `bytes` whole, and gives its path. A name sorts after those written before it.
    let writeSegment (bytes: byte array) =
        let name = $"{DateTime.UtcNow.Ticks:x16}-{Guid.NewGuid():N}"
        let beside = Path.Combine(directory, name + ".writing")
        let path = Path.Combine(directory, name + Segment.extension)
        File.WriteAllBytes(beside, bytes)
        File.Move(beside, path)
        path

    /// Writes every answer the store has, and the bytes they name, as one segment in place of them all. Bytes no
    /// answer names any longer are left behind.
    let writeAsOne () =
        let named = HashSet<Fingerprint>()
        let blobs =
            [ for answer in answers.Values do
                  match places.TryGetValue answer.Fingerprint with
                  | true, struct (file, at, length) when named.Add answer.Fingerprint -> yield answer.Fingerprint, Segment.blob file at length
                  | _ -> () ]
        let path = writeSegment (Segment.write blobs (answers |> Seq.map (fun (KeyValue(id, answer)) -> id, answer)))
        let old = segments.ToArray()
        segments.Clear()
        places.Clear()
        take path
        for struct (oldPath, file) in old do
            file.Dispose()
            // One another process has open, or has deleted already, is left to it.
            try File.Delete oldPath with :? IOException | :? UnauthorizedAccessException -> ()

    do
        Directory.CreateDirectory directory |> ignore
        for path in Directory.GetFiles(directory, "*" + Segment.extension) |> Array.sort do
            try take path with :? FileNotFoundException -> ()

    /// The store in `directory`, which is made if it isn't there.
    static member Open(directory: string) : Store = new Store(directory)

    /// How many segments the store is on disk.
    member _.Segments = lock gate (fun () -> segments.Count)

    /// What the store has of the answer `id`.
    member _.Answer(id: AnswerId) : StoredAnswer voption =
        lock gate (fun () ->
            match answers.TryGetValue id with
            | true, answer -> ValueSome answer
            | false, _ -> ValueNone)

    /// The bytes of the answer with `fingerprint`, if the store has them.
    member _.Blob(fingerprint: Fingerprint) : byte array voption =
        let place =
            lock gate (fun () ->
                match unsavedBlobs.TryGetValue fingerprint with
                | true, bytes -> Choice1Of3 bytes
                | false, _ ->
                    match places.TryGetValue fingerprint with
                    | true, place -> Choice2Of3 place
                    | false, _ -> Choice3Of3())
        match place with
        | Choice1Of3 bytes -> ValueSome bytes
        | Choice2Of3(struct (file, at, length)) -> ValueSome(Segment.blob file at length)
        | Choice3Of3() -> ValueNone

    /// Keeps `answer` as the answer `id`, with its `bytes`. It is on disk once the store is saved.
    member _.Keep(id: AnswerId, answer: StoredAnswer, bytes: byte array) =
        lock gate (fun () ->
            answers[id] <- answer
            unsavedAnswers[id] <- answer
            if not (places.ContainsKey answer.Fingerprint) then unsavedBlobs[answer.Fingerprint] <- bytes)

    /// Writes what has been kept since the store was last saved to disk, as one segment. Nothing is written if
    /// nothing was kept.
    member _.Save() =
        lock gate (fun () ->
            if unsavedAnswers.Count > 0 then
                let blobs = unsavedBlobs |> Seq.map (fun (KeyValue(of', bytes)) -> of', bytes)
                let kept = unsavedAnswers |> Seq.map (fun (KeyValue(id, answer)) -> id, answer)
                take (writeSegment (Segment.write blobs kept))
                unsavedAnswers.Clear()
                unsavedBlobs.Clear()
                if segments.Count > mostSegments then writeAsOne ())

    interface IDisposable with
        member _.Dispose() =
            lock gate (fun () ->
                for struct (_, file) in segments do file.Dispose()
                segments.Clear()
                places.Clear())
