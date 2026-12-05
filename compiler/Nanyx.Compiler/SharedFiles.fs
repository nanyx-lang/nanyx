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

    /// The text of `path`, as `File.ReadAllText` reads it (UTF-8 unless a byte order mark says otherwise), letting
    /// another process write or delete it meanwhile.
    let readText (path: string) : string =
        use stream = openRead path
        use reader = new StreamReader(stream, Encoding.UTF8, true)
        reader.ReadToEnd()
