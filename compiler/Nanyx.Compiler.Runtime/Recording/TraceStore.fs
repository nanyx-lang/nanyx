namespace Nanyx.Runtime.Recording

open System
open System.IO
open System.Text

/// A trace in the store: its file, its header, and whether it is pinned.
type StoredTrace =
    { Path: string
      Header: TraceHeader
      Pinned: bool }

/// Where a project keeps its traces (#3199): `.nanyx/traces` under its root, the directory of its manifest, or a
/// script's own, with a `.gitignore` that keeps it out of git. Each function has a directory of its own,
/// `<module>/<def>`, holding its traces, newest last by their names; the last `keep` are kept, and a pinned one, whose
/// name ends `.pinned.nyxtrace`, is never pruned.
module TraceStore =
    /// How many traces of a function are kept, beside those pinned.
    let keep = 20

    /// The directory a project with root `root` keeps its traces in.
    let directoryIn (root: string) = Path.Combine(root, ".nanyx", "traces")

    let private pinnedSuffix = ".pinned" + TraceFile.extension

    /// `name` as a file's name can be on any system: a character a name can't have, `%`, and a name of dots alone, are
    /// written `%` and their code, as `%2F`, and an empty name is `%`.
    let private escaped (name: string) =
        let invalid = Path.GetInvalidFileNameChars() |> Set.ofArray |> Set.add '/' |> Set.add '\\' |> Set.add ':' |> Set.add '%'
        let written = StringBuilder()
        for c in name do
            if invalid.Contains c || Char.IsControl c then written.Append($"%%{int c:X2}") |> ignore
            else written.Append c |> ignore
        let text = written.ToString()
        if text = "" then "%"
        elif text |> Seq.forall ((=) '.') then text.Replace(".", "%2E")
        else text

    /// The directory the traces of `traced` are kept in.
    let functionDirectory (root: string) (traced: TracedFunction) =
        Path.Combine(directoryIn root, escaped traced.Module, escaped traced.Name)

    /// Whether the trace at `path` is pinned.
    let isPinned (path: string) = Path.GetFileName(path).EndsWith(pinnedSuffix, StringComparison.Ordinal)

    /// The trace files in `directory`, oldest first.
    let private filesIn (directory: string) =
        if Directory.Exists directory then
            Directory.GetFiles(directory, "*" + TraceFile.extension) |> Array.sortWith (fun a b -> String.CompareOrdinal(Path.GetFileName a, Path.GetFileName b)) |> List.ofArray
        else []

    /// Deletes the traces in `directory` that aren't pinned beyond the newest `keep`.
    let private prune (directory: string) =
        let unpinned = filesIn directory |> List.filter (isPinned >> not)
        for path in unpinned |> List.take (max 0 (unpinned.Length - keep)) do
            File.Delete path

    /// Makes the store of the project with root `root`, if it has none: its directory, and the `.gitignore` in it.
    /// Traces of several functions may be saved at once only once it is made.
    let make (root: string) =
        let store = directoryIn root
        Directory.CreateDirectory store |> ignore
        let gitignore = Path.Combine(store, ".gitignore")
        if not (File.Exists gitignore) then File.WriteAllText(gitignore, "# Traces of this project's functions (nanyx traces), kept out of git.\n*\n")

    /// Saves the trace of `header` and `entries` in the store of the project with root `root`, pruning its function's
    /// traces to the newest `keep` and those pinned, and gives its path.
    let save (root: string) (header: TraceHeader) (entries: Entry list) : string =
        make root
        let directory = functionDirectory root header.Function
        Directory.CreateDirectory directory |> ignore
        let stamp = header.MadeAt.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff", Globalization.CultureInfo.InvariantCulture)
        let taken (name: string) = File.Exists(Path.Combine(directory, name + TraceFile.extension)) || File.Exists(Path.Combine(directory, name + pinnedSuffix))
        let name = Seq.initInfinite (fun index -> if index = 0 then stamp else $"{stamp}-{index}") |> Seq.find (taken >> not)
        let path = Path.Combine(directory, name + TraceFile.extension)
        using (File.Create path) (fun stream -> TraceFile.write stream header entries)
        prune directory
        path

    /// The traces of the project with root `root`, each function's oldest first, of `traced` alone if it is given. A
    /// file that can't be read as a trace is left out.
    let list (root: string) (traced: TracedFunction option) : StoredTrace list =
        let directories =
            match traced with
            | Some traced -> [ functionDirectory root traced ]
            | None ->
                let store = directoryIn root
                if Directory.Exists store then
                    Directory.GetDirectories store |> Seq.collect Directory.GetDirectories |> Seq.sortWith (fun a b -> String.CompareOrdinal(a, b)) |> List.ofSeq
                else []
        [ for directory in directories do
              for path in filesIn directory do
                  match TraceFile.readHeader (File.ReadAllBytes path) with
                  | Ok header -> yield { Path = path; Header = header; Pinned = isPinned path }
                  | Error _ -> () ]

    /// Pins the trace at `path`, so that it is never pruned, and gives its new path.
    let pin (path: string) : string =
        if isPinned path then path
        else
            let pinned = path.Substring(0, path.Length - TraceFile.extension.Length) + pinnedSuffix
            File.Move(path, pinned)
            pinned

    /// Unpins the trace at `path`, pruning its function's traces, and gives its new path, if it is still kept.
    let unpin (path: string) : string option =
        if not (isPinned path) then Some path
        else
            let unpinned = path.Substring(0, path.Length - pinnedSuffix.Length) + TraceFile.extension
            File.Move(path, unpinned)
            prune (Path.GetDirectoryName unpinned)
            if File.Exists unpinned then Some unpinned else None
