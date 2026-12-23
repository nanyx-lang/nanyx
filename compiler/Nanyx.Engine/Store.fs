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

    /// How many bytes follow the index: where it starts, and the magic number.
    let private foot = 12

    /// Writes a segment to `stream`: `blobs` by fingerprint, and `answers`. The blobs are asked for one at a time, as
    /// each is written, so a segment made of others' never has more than one in memory.
    let write (stream: Stream) (blobs: (Fingerprint * byte array) seq) (answers: (AnswerId * StoredAnswer) seq) : unit =
        use writer = new BinaryWriter(stream, Encoding.UTF8, true)
        let fingerprint (value: Fingerprint) =
            writer.Write value.High
            writer.Write value.Low
        let places = ResizeArray<struct (Fingerprint * int64 * int)>()
        for of', blob in blobs do
            writer.Flush()
            places.Add(struct (of', stream.Position, blob.Length))
            writer.Write blob
        writer.Flush()
        let index = stream.Position
        writer.Write places.Count
        for struct (of', at, length) in places do
            fingerprint of'
            writer.Write at
            writer.Write length
        // An answer and what it read are named by their places in a table of each kind and each id written once.
        let answers = Array.ofSeq answers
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

    /// The index of `file`: where each answer's bytes are, and the answers. None if `file` is not a whole segment
    /// with a sound index: one cut short by a machine that stopped, or one whose bytes have since been changed.
    /// Nothing in a file can make this fail: a count that is too large for what is left of the index, a place
    /// outside the file and a number that names nothing are each a file that is no segment.
    let index (file: SafeFileHandle) : ((Fingerprint * int64 * int)[] * (AnswerId * StoredAnswer)[]) option =
        try
            let length = RandomAccess.GetLength file
            if length < int64 foot then None
            else
                let footer = readExactly file (length - int64 foot) foot
                let start = BitConverter.ToInt64(footer, 0)
                let indexLength = length - int64 foot - start
                if BitConverter.ToInt32(footer, 8) <> magic || start < 0L || indexLength < 0L || indexLength > int64 Int32.MaxValue then None
                else
                    let bytes = new MemoryStream(readExactly file start (int indexLength))
                    use reader = new BinaryReader(bytes, Encoding.UTF8)
                    // How many of something follow, each at least `least` bytes: no more than the index has left.
                    let count (least: int) =
                        let count = reader.ReadInt32()
                        if count < 0 || int64 count * int64 least > bytes.Length - bytes.Position then raise (InvalidDataException())
                        count
                    let fingerprint () =
                        let high = reader.ReadUInt64()
                        { High = high; Low = reader.ReadUInt64() }
                    let blobs = Array.init (count 28) (fun _ ->
                        let of' = fingerprint ()
                        let at = reader.ReadInt64()
                        let blobLength = reader.ReadInt32()
                        if at < 0L || blobLength < 0 || at + int64 blobLength > start then raise (InvalidDataException())
                        of', at, blobLength)
                    let kinds = Array.init (count 1) (fun _ -> reader.ReadString())
                    let ids = Array.init (count 5) (fun _ ->
                        let kind = kinds[reader.ReadInt32()]
                        (struct (kind, reader.ReadString()): AnswerId))
                    let answers = Array.init (count 24) (fun _ ->
                        let id = ids[reader.ReadInt32()]
                        let of' = fingerprint ()
                        let read = Array.init (count 20) (fun _ ->
                            let read = ids[reader.ReadInt32()]
                            struct (read, fingerprint ()))
                        id, { Fingerprint = of'; Read = read })
                    Some(blobs, answers)
        with
        | :? OutOfMemoryException -> reraise ()
        | _ -> None

/// Answers on disk, for every process (see The store, in The compiler's architecture). A store is a directory of
/// segments. A process reads the index of each when it opens the store, and writes what it has worked out since as
/// one new segment when it saves: written whole beside its place and renamed into it, so a reader never sees half of
/// one, and two processes that save at once each write their own. No file of a store is ever changed.
///
/// An answer's bytes are read when the answer is asked for and not before: an answer that stands is known to by its
/// fingerprint alone.
///
/// A store can say that it has not kept a thing, and nothing worse: a file that is no sound segment is passed over
/// and removed, and bytes that can't be read, or that are not the bytes their fingerprint is of, are bytes it
/// doesn't have, so the answer is worked out again.
[<Sealed; AllowNullLiteral>]
type Store private (directory: string) =
    /// More segments than this are written again as one when the store is saved.
    static let mostSegments = 16

    /// A file left by a process that stopped while writing a segment is removed once it is this old: a process that
    /// is writing one now has had it for seconds.
    static let abandonedAfter = TimeSpan.FromHours 1.0

    static let writingExtension = ".writing"

    let gate = obj ()
    let segments = ResizeArray<struct (string * SafeFileHandle)>()
    let answers = Dictionary<AnswerId, StoredAnswer>()
    /// Where the bytes of each answer on disk are.
    let places = Dictionary<Fingerprint, struct (SafeFileHandle * int64 * int)>()
    /// What has been kept since the store was last saved: each answer, the bytes of those answers that are not on
    /// disk, and how many of those answers name each of those bytes. Bytes the last answer to name them no longer
    /// names are let go at once, so a process that goes on holds one answer's bytes for each key, not every one it
    /// has ever worked out.
    let unsavedAnswers = Dictionary<AnswerId, StoredAnswer>()
    let unsavedBlobs = Dictionary<Fingerprint, byte array>()
    let unsavedNamed = Dictionary<Fingerprint, int>()

    let remove (path: string) =
        // One another process has open, or has removed already, is left to it.
        try File.Delete path with :? IOException | :? UnauthorizedAccessException -> ()

    /// Opens the segment at `path` and takes in its index, or removes the file if it is no sound segment. A later
    /// segment's answer is the one kept.
    let take (path: string) =
        // Another process may delete it, having written it again with others as one.
        let file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read ||| FileShare.Delete)
        match Segment.index file with
        | Some(blobs, found) ->
            segments.Add(struct (path, file))
            for of', at, length in blobs do places[of'] <- struct (file, at, length)
            for id, answer in found do answers[id] <- answer
        | None ->
            file.Dispose()
            remove path

    /// Writes a segment with `write` whole, and gives its path. A name sorts after those written before it.
    let writeSegment (write: Stream -> unit) =
        let name = $"{DateTime.UtcNow.Ticks:x16}-{Guid.NewGuid():N}"
        let beside = Path.Combine(directory, name + writingExtension)
        let path = Path.Combine(directory, name + Segment.extension)
        (use stream = new FileStream(beside, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 <<< 16)
         write stream)
        File.Move(beside, path)
        path

    /// The bytes at `place`, if they can be read and are the bytes `fingerprint` is of.
    let read (fingerprint: Fingerprint) (struct (file: SafeFileHandle, at: int64, length: int)) : byte array voption =
        try
            let bytes = Segment.blob file at length
            if Fingerprint.ofBytes (ReadOnlySpan bytes) = fingerprint then ValueSome bytes else ValueNone
        with :? IOException | :? ObjectDisposedException | :? UnauthorizedAccessException -> ValueNone

    /// Writes every answer the store has, and the bytes they name, as one segment in place of them all. Bytes no
    /// answer names any longer are left behind, and so are bytes that can't be read.
    let writeAsOne () =
        let named = HashSet<Fingerprint>()
        let blobs =
            seq {
                for answer in answers.Values do
                    match places.TryGetValue answer.Fingerprint with
                    | true, place when named.Add answer.Fingerprint ->
                        match read answer.Fingerprint place with
                        | ValueSome bytes -> yield answer.Fingerprint, bytes
                        | ValueNone -> ()
                    | _ -> ()
            }
        let all = answers |> Seq.map (fun (KeyValue(id, answer)) -> id, answer) |> Array.ofSeq
        let path = writeSegment (fun stream -> Segment.write stream blobs all)
        let old = segments.ToArray()
        segments.Clear()
        places.Clear()
        take path
        for struct (oldPath, file) in old do
            file.Dispose()
            remove oldPath

    do
        Directory.CreateDirectory directory |> ignore
        for path in Directory.GetFiles(directory, "*" + writingExtension) do
            try
                if DateTime.UtcNow - File.GetLastWriteTimeUtc path > abandonedAfter then remove path
            with :? IOException | :? UnauthorizedAccessException -> ()
        for path in Directory.GetFiles(directory, "*" + Segment.extension) |> Array.sort do
            try take path with :? IOException | :? UnauthorizedAccessException -> ()

    /// The store in `directory`, which is made if it isn't there.
    static member Open(directory: string) : Store = new Store(directory)

    /// How many segments the store is on disk.
    member _.Segments = lock gate (fun () -> segments.Count)

    /// How many bytes of answers the store holds in memory, kept and not yet saved.
    member _.UnsavedBytes = lock gate (fun () -> unsavedBlobs.Values |> Seq.sumBy (fun bytes -> int64 bytes.Length))

    /// What the store has of the answer `id`.
    member _.Answer(id: AnswerId) : StoredAnswer voption =
        lock gate (fun () ->
            match answers.TryGetValue id with
            | true, answer -> ValueSome answer
            | false, _ -> ValueNone)

    /// The bytes of the answer with `fingerprint`, if the store has them: those not yet saved, or those on disk that
    /// can be read and are the bytes the fingerprint is of.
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
        | Choice2Of3 place -> read fingerprint place
        | Choice3Of3() -> ValueNone

    /// Keeps `answer` as the answer `id`, with its `bytes`. It is on disk once the store is saved.
    member _.Keep(id: AnswerId, answer: StoredAnswer, bytes: byte array) =
        lock gate (fun () ->
            // The bytes of the answer this one takes the place of, where it was the last to name them.
            match unsavedAnswers.TryGetValue id with
            | true, before ->
                match unsavedNamed.TryGetValue before.Fingerprint with
                | true, 1 ->
                    unsavedNamed.Remove before.Fingerprint |> ignore
                    unsavedBlobs.Remove before.Fingerprint |> ignore
                | true, named -> unsavedNamed[before.Fingerprint] <- named - 1
                | false, _ -> ()
            | false, _ -> ()
            answers[id] <- answer
            unsavedAnswers[id] <- answer
            if not (places.ContainsKey answer.Fingerprint) then
                unsavedBlobs[answer.Fingerprint] <- bytes
                unsavedNamed[answer.Fingerprint] <-
                    match unsavedNamed.TryGetValue answer.Fingerprint with
                    | true, named -> named + 1
                    | false, _ -> 1)

    /// Writes what has been kept since the store was last saved to disk, as one segment. Nothing is written if
    /// nothing was kept.
    member _.Save() =
        lock gate (fun () ->
            if unsavedAnswers.Count > 0 then
                let blobs = unsavedBlobs |> Seq.map (fun (KeyValue(of', bytes)) -> of', bytes)
                let kept = unsavedAnswers |> Seq.map (fun (KeyValue(id, answer)) -> id, answer) |> Array.ofSeq
                take (writeSegment (fun stream -> Segment.write stream blobs kept))
                unsavedAnswers.Clear()
                unsavedBlobs.Clear()
                unsavedNamed.Clear()
                if segments.Count > mostSegments then writeAsOne ())

    interface IDisposable with
        member _.Dispose() =
            lock gate (fun () ->
                for struct (_, file) in segments do file.Dispose()
                segments.Clear()
                places.Clear())
