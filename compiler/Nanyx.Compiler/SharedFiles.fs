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

    /// The text of `path`, as `File.ReadAllText` reads it (UTF-8 unless a byte order mark says otherwise), letting
    /// another process write or delete it meanwhile; or of the file a build made up at `path` (see `generate`).
    let readText (path: string) : string =
        match tryGenerated path with
        | Some text -> text
        | None ->
        use stream = openRead path
        use reader = new StreamReader(stream, Encoding.UTF8, true)
        reader.ReadToEnd()
