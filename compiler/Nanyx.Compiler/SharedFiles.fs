namespace NyxCompiler

open System.IO
open System.Text

/// Reading the files a user edits, a package's sources and its manifest, while an editor may save them. `File.ReadAllText`
/// opens a file letting others only read it, so a save that comes while the compiler reads fails in the editor with "the
/// process cannot access the file" (#3813). These read a file letting others write and delete it meanwhile, as `nanyx
/// run`'s watcher and its copy of a package's static files do.
module SharedFiles =
    /// Opens `path` to read, letting another process write or delete it meanwhile.
    let openRead (path: string) : FileStream =
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite ||| FileShare.Delete)

    /// The files a build makes up rather than reads, by path, with their text: the modules of the tests in doc comments
    /// (see `DocTests`). No file on disk has such a path.
    let private generated = System.Collections.Concurrent.ConcurrentDictionary<string, string>(System.StringComparer.Ordinal)

    /// Holds `text` as the made-up file at `path`, which `readText` then reads.
    let generate (path: string) (text: string) = generated[path] <- text

    /// The text of the made-up file at `path`, if a build made one up (see `generate`).
    let tryGenerated (path: string) : string option =
        match generated.TryGetValue path with
        | true, text -> Some text
        | _ -> None

    /// What is told of each read made in this flow of control, if it is recorded (see `recording`).
    let private recorded = System.Threading.AsyncLocal<(string -> string option -> unit) option>()

    /// Has `record` told of each file `readText` reads from now on, with its text, or none for one that couldn't be
    /// read, until what it gives is disposed: how a build finds out which files it was built from (see the CLI's
    /// `KeptRun`). Only the reads of the caller's own work are told, on this thread and on the threads and tasks it
    /// starts, not those of another build going on beside it in the process. A thread it started may outlive the
    /// recording and tell of a read after it is disposed, which is `record`'s to ignore.
    let recording (record: string -> string option -> unit) : System.IDisposable =
        let before = recorded.Value
        recorded.Value <- Some record
        { new System.IDisposable with
            member _.Dispose() = recorded.Value <- before }

    /// The files read so far by the build under way in this flow of control, by path, each with the text it read, if a
    /// build is reading each file once (see `readingOnce`).
    let private readOnce = System.Threading.AsyncLocal<System.Collections.Concurrent.ConcurrentDictionary<string, string> option>()


    /// Has each file read from now on, in this flow of control and the threads and tasks it starts, read once, until
    /// what it gives is disposed: a later read of the same path is given the text the first read. A build reads a file
    /// again for every check it finds to stand, to see that the file is as the check read it, which for a package of a
    /// hundred files was two thousand reads of them for one build; and a build that reads a file once sees one text of
    /// it throughout, though an editor saves it meanwhile. Inside another such build this does nothing, and the reads
    /// are the outer one's.
    let readingOnce () : System.IDisposable =
        match readOnce.Value with
        | Some _ -> { new System.IDisposable with member _.Dispose() = () }
        | None ->
            readOnce.Value <- Some (System.Collections.Concurrent.ConcurrentDictionary<string, string>(System.StringComparer.Ordinal))
            { new System.IDisposable with
                member _.Dispose() = readOnce.Value <- None }

    /// What is told of each file opened in this flow of control, if its opens are counted (see `countingOpens`).
    let private opened = System.Threading.AsyncLocal<(string -> unit) option>()

    /// Has `told` told of each file `readText` opens from now on, in this flow of control and the threads and tasks it
    /// starts, until what it gives is disposed: not of a read given from one before (see `readingOnce`). For the tests,
    /// which hold a build to opening each file once.
    let internal countingOpens (told: string -> unit) : System.IDisposable =
        let before = opened.Value
        opened.Value <- Some told
        { new System.IDisposable with
            member _.Dispose() = opened.Value <- before }

    /// The text of `path`, as `File.ReadAllText` reads it (UTF-8 unless a byte order mark says otherwise), letting
    /// another process write or delete it meanwhile; or of the file a build made up at `path` (see `generate`); or
    /// what the build under way read of it before (see `readingOnce`).
    let readText (path: string) : string =
        match tryGenerated path with
        | Some text -> text
        | None ->
        let told (text: string option) =
            match recorded.Value with
            | Some record -> record path text
            | None -> ()
        let before =
            match readOnce.Value with
            | Some read ->
                match read.TryGetValue path with
                | true, text -> Some text
                | false, _ -> None
            | None -> None
        match before with
        | Some text ->
            // A build that keeps what it read is told of this read as of any other (see `recording`).
            told (Some text)
            text
        | None ->
        try
            opened.Value |> Option.iter (fun told -> told path)
            use stream = openRead path
            use reader = new StreamReader(stream, Encoding.UTF8, true)
            let text = reader.ReadToEnd()
            readOnce.Value |> Option.iter (fun read -> read[path] <- text)
            told (Some text)
            text
        with _ ->
            told None
            reraise ()
