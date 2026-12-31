namespace NyxCompiler

open System
open System.Collections.Concurrent
open System.IO
open System.Runtime.CompilerServices
open System.Security.Cryptography
open System.Text
open System.Threading

/// The check of a module as its file holds it, with what the check stood on.
type internal CheckedModuleFile =
    { /// The module's own files, its other fragments' among them, each with the hash of the text the check read.
      Own: (string * string) list
      /// The fingerprint of what each module the check merged showed it (see `ModuleShows.fingerprint`), by key, but
      /// for the standard library's.
      Shown: (string * string) list
      /// Every module the check imported, all the way down, by key.
      Imports: string list
      /// The fingerprint of what the module shows the modules that import it.
      Shows: string
      /// What the check gave, read when it is first asked for.
      Checked: Lazy<CheckedResult> }

/// The checks of the user's own modules on disk, for a process that has kept nothing to read in place of checking them
/// (see step N2, in The compiler's architecture), in the checked library's format (`BinaryData`). A module's check is
/// written when it is made from source, and stands in another process on what a check kept in one process stands on
/// (see `Compiler.keptCheck`): its own files' text, and what each module it merged shows.
///
/// The files of the package whose root is `root` are in `.nanyx/checked/<build>-<package>`, where `<build>` is the
/// compiler's build (`CheckedLibrary.build`), so that a compiler reads only what it wrote itself, and `<package>` is a
/// hash of the package's modules, as a check is kept for one package: a test build's checks are apart from a build's.
/// A module's file is named by a hash of its key. The directories of other builds are deleted when one is made, and
/// those of other packages beyond the newest few.
///
/// A cached package's checked file names the files of the modules it imports, which never change (see
/// `CheckedPackages`). A module of the user's own changes, so its file names no other: every id in it that is not the
/// standard library's or a cached package's, an imported module's among them, is moved into a range of the module's own
/// as it is written, chosen by its key. A check kept in one process already holds the ids an import had before it was
/// checked again, and nothing reads across them. On disk the same holds by construction: two files can't hold one id
/// for two things, however often either is written.
module internal CheckedModuleFiles =
    let private magic = "nanyx checked module"

    /// Whether a module's check is read from its file where there is one, in the command this thread is running, and
    /// the threads it starts: on in a command of the compiler's own process, and off anywhere else, as in the language
    /// server, which checks an editor's buffers, and in the tests, which run many commands at once.
    let reads = new AsyncLocal<bool>()

    /// Whether a module checked from source has its check written, likewise: on in a process that keeps nothing, and
    /// for the first build of one that keeps its checks in memory, as `--watch` and the compile server do.
    let writes = new AsyncLocal<bool>()

    /// How many ids a module's range holds.
    let private rangeSize = 1L <<< 36

    /// The first id of the ranges modules' files hold their ids in: past every cached package's (see
    /// `CheckedPackages.rangeStart`).
    let private firstRange = (1L <<< 62) + (1L <<< 60)

    /// The first 16 bytes of the SHA-256 of `text`, in hexadecimal.
    let private hashOf (text: string) = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes text), 0, 16)

    /// The hash of a file's text as a module's file holds it.
    let textHash (text: string) = hashOf text

    /// The first id of the range the check of the module `key` holds its ids in: one of 2^24 places chosen by the key.
    let private rangeStart (key: string) =
        let hash = SHA256.HashData(Encoding.UTF8.GetBytes key)
        let place = (int64 hash[0] <<< 16) ||| (int64 hash[1] <<< 8) ||| int64 hash[2]
        firstRange + place * rangeSize

    /// Whether `id` is one a file keeps as it is: no id at all, or one of the standard library's or a cached package's,
    /// which is the same in every process.
    let private stays (id: int64) = id <= 0L || (id >= CheckedLibrary.firstId && id < firstRange)

    /// The hash of each package's modules this process has been asked for, kept while the modules are.
    let private packageHashes = ConditionalWeakTable<PackageModules, string>()

    /// The hash of `package` as a check is kept for it: without the root of a program made of parts, which changes no
    /// other module's check.
    let private packageHash (package: PackageModules) =
        packageHashes.GetValue(package, fun package ->
            use stream = new MemoryStream()
            (
                use writer = new BinaryWriter(stream, Encoding.UTF8, true)
                BinaryData.writeCanonical writer id typeof<PackageModules> (box { package with EntryRoot = None })
            )
            Convert.ToHexString(SHA256.HashData(stream.ToArray()), 0, 8))

    /// How many packages' directories a root keeps, beside the one being written.
    let private packagesKept = 3

    /// The directory the checks of `package` are kept in.
    let private directoryOf (package: PackageModules) =
        Path.Combine(package.Root, ".nanyx", "checked", $"{CheckedLibrary.build}-{packageHash package}")

    /// The file the check of the module `key` of `package` is kept in.
    let private fileOf (package: PackageModules) (key: string) = Path.Combine(directoryOf package, hashOf key + ".bin")

    /// The directories this process has made, each made once, by one thread at a time: the threads that write the
    /// files reach a directory together, and two that wrote its `.gitignore` at once would each stop the other.
    let private made = Collections.Generic.HashSet<string>()

    /// Makes `directory`, one of a package's, with a `.gitignore` above it that keeps the checks out of git, and
    /// deletes the directories beside it that other builds of the compiler wrote, and those of other packages beyond
    /// the `packagesKept` written to last.
    let private make (directory: string) =
        lock made (fun () ->
          if made.Add directory then
            let store = Path.GetDirectoryName directory
            Directory.CreateDirectory directory |> ignore
            let gitignore = Path.Combine(store, ".gitignore")
            if not (File.Exists gitignore) then File.WriteAllText(gitignore, "# The checks of this project's modules, which the compiler reads in place of checking them again.\n*\n")
            let others = Directory.GetDirectories store |> Array.filter (fun other -> other <> directory)
            let ours, theirs = others |> Array.partition (fun other -> Path.GetFileName(other).StartsWith(CheckedLibrary.build, StringComparison.Ordinal))
            let stale = ours |> Array.sortByDescending Directory.GetLastWriteTimeUtc |> Array.skip (min packagesKept ours.Length)
            for other in Array.append theirs stale do
                try Directory.Delete(other, true) with :? IOException | :? UnauthorizedAccessException -> ())

    /// The fingerprint of `shown`, what a module shows the modules that import it, as a file holds it.
    let private written (shown: Shown) : string = string (ModuleShows.fingerprint shown)

    /// The fingerprint of what `checkedModule` shows the modules that import it, as a file holds it.
    let showsOf (checkedModule: CheckedModule) : string = written (ModuleShows.ofChecked checkedModule)

    let private payloadHash (bytes: byte array) (start: int) = Convert.ToHexString(SHA256.HashData(ReadOnlySpan(bytes, start, bytes.Length - start)))

    /// The file of the module `key` of `package`, if the build of the compiler that is running wrote it and its bytes
    /// are as they were written; none if it is missing or can't be read, whatever is wrong with it. Whether it stands is
    /// for the caller to tell, from what it stood on.
    let tryRead (package: PackageModules) (key: string) : CheckedModuleFile option =
        try
            let path = fileOf package key
            if not (File.Exists path) then None
            else
                let bytes = File.ReadAllBytes path
                use reader = new BinaryReader(new MemoryStream(bytes, false))
                if reader.ReadString() <> magic || reader.ReadString() <> CheckedLibrary.build || reader.ReadString() <> key then None
                else
                    let hash = reader.ReadString()
                    let start = int reader.BaseStream.Position
                    if payloadHash bytes start <> hash then None
                    else Some(BinaryData.read bytes start id typeof<CheckedModuleFile> :?> CheckedModuleFile)
        with _ ->
            None

    /// Takes what `checkedModule`, the check `file` gave, shows to have the fingerprint the file has for it: the one
    /// the check it was written from had, which the files of the modules that import it hold. The ids of a check read
    /// from a file are in another order than those of one made from source, and a fingerprint worked out from it
    /// could be another.
    let read (file: CheckedModuleFile) (checkedModule: CheckedModule) =
        let high = UInt64.Parse(file.Shows.AsSpan(0, 16), Globalization.NumberStyles.HexNumber)
        let low = UInt64.Parse(file.Shows.AsSpan(16, 16), Globalization.NumberStyles.HexNumber)
        ModuleShows.known (ModuleShows.ofChecked checkedModule) ({ High = high; Low = low }: Nanyx.Engine.Fingerprint)

    /// `file`, the file of the module `key`, as the bytes of its file: each id that doesn't stay as it is (see `stays`)
    /// is given the next of the module's range, in the order the writing meets them.
    let private bytesOf (key: string) (file: CheckedModuleFile) : byte array =
        let start = rangeStart key
        let given = Collections.Generic.Dictionary<int64, int64>()
        let moved (id: int64) =
            if stays id then id
            else
                match given.TryGetValue id with
                | true, moved -> moved
                | false, _ ->
                    if int64 given.Count >= rangeSize then failwith "a module's check holds more ids than its range"
                    let moved = start + int64 given.Count
                    given[id] <- moved
                    moved
        use payload = new MemoryStream()
        (
            use writer = new BinaryWriter(payload, Encoding.UTF8, true)
            BinaryData.writeWith writer id moved typeof<CheckedModuleFile> (box file)
        )
        use stream = new MemoryStream()
        (
            use writer = new BinaryWriter(stream, Encoding.UTF8, true)
            writer.Write magic
            writer.Write CheckedLibrary.build
            writer.Write key
            writer.Write(payloadHash (payload.ToArray()) 0)
            writer.Write(payload.ToArray())
        )
        stream.ToArray()

    /// The files waiting to be written, each as what writes it.
    let private waiting = new BlockingCollection<unit -> unit>()

    /// How many files are waiting or being written, read and written holding `idle`, which is set while there are none.
    let mutable private pending = 0
    let private idle = new ManualResetEventSlim(true)

    /// The threads that write the files, started when the first is asked for: a check is written as deep as its syntax
    /// nests, so each has the stack a check has.
    let private writers =
        lazy
            (for _ in 1 .. max 1 (Environment.ProcessorCount / 2) do
                Nanyx.LargeStack.start (fun () ->
                    for write in waiting.GetConsumingEnumerable() do
                        try write () with _ -> ()
                        lock idle (fun () ->
                            pending <- pending - 1
                            if pending = 0 then idle.Set()))
                |> ignore)

    /// Writes the check `checkedModule` of the module `key` of `package` to its file, on a thread of the writers', with
    /// what it stood on: `own`, its own files with the text the check read, `merged`, what each module it merged showed
    /// it, by key, and `imports`, the keys of every module it imported. It is written to a file of its own first and then renamed, so
    /// that another build never reads it half written. A check that can't be written isn't: the next build makes it
    /// again.
    let write (package: PackageModules) (key: string) (checkedModule: CheckedModule) (own: (string * string) list) (merged: (string * Shown) list) (imports: string list) =
        if writes.Value then
            writers.Force()
            lock idle (fun () ->
                pending <- pending + 1
                idle.Reset())
            waiting.Add(fun () ->
                let file =
                    { Own = own |> List.map (fun (path, text) -> path, textHash text)
                      Shown = merged |> List.map (fun (importKey, shown) -> importKey, written shown)
                      Imports = imports
                      Shows = showsOf checkedModule
                      Checked = lazy (Ok checkedModule) }
                let bytes = bytesOf key file
                let path = fileOf package key
                make (Path.GetDirectoryName path)
                let partial = $"{path}.partial-{Guid.NewGuid():N}"
                File.WriteAllBytes(partial, bytes)
                File.Move(partial, path, true))

    /// Waits for every file asked for to be written: what a command does before it ends.
    let finish () = idle.Wait()

/// What a command says of the files its modules' checks are kept in (see `CheckedModuleFiles`).
module ModuleChecksOnDisk =
    /// From here on, in the command this thread is running, a module's check is read from its file where one stands,
    /// and a module checked from source has its check written if `written`.
    let start (written: bool) =
        CheckedModuleFiles.reads.Value <- true
        CheckedModuleFiles.writes.Value <- written

    /// Ends what `start` began, and waits for the files asked for to be written.
    let finish () =
        CheckedModuleFiles.reads.Value <- false
        CheckedModuleFiles.writes.Value <- false
        CheckedModuleFiles.finish ()
