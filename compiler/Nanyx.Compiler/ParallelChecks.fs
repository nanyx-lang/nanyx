namespace NyxCompiler

open System
open System.Collections.Generic
open System.IO
open System.Threading
open Parser.Program
open NyxCompiler.ModuleOrigins

/// Checking a package's source files several at once, ahead of the build that compiles them one after another (see
/// `Package.compileAll`).
///
/// A file is checked once every file of the package it imports has been, so its check finds them checked, as a build
/// that reached them in that order would: the files are read for their imports first, and a file is given to a thread
/// when the last of those it waits for is done. What a check gives is taken only if it agrees with what was taken
/// before it: each module it has is the very one the build has already, or one the build has none of. A check that
/// doesn't, because two threads checked the same module at once, is dropped, and the build checks the file itself, as
/// it does every file this leaves alone:
///
/// - a file that doesn't parse, or whose imports aren't all of the standard library or of the package's own files,
///   since a module of another package is checked where it is first needed, and two files may need it at once;
/// - a file that imports one of those, or that is in an import cycle;
/// - every file of a package with a module split across files (`@partial`), and of a build of fewer than three files.
module internal ParallelChecks =
    /// A listener that keeps what one file's check told it, to tell the build's listener when the build reaches the
    /// file: a listener hears one check at a time (see `CompileTimings`).
    type private Recorded() =
        let events = ResizeArray<CompileListener -> unit>()
        member _.Replay(listener: CompileListener) = for event in events do event listener
        interface CompileListener with
            member _.FileStarted file = events.Add(fun listener -> listener.FileStarted file)
            member _.ModuleStarted name = events.Add(fun listener -> listener.ModuleStarted name)
            member _.ModuleFinished(name, elapsed) = events.Add(fun listener -> listener.ModuleFinished(name, elapsed))
            member _.ModuleReused name = events.Add(fun listener -> listener.ModuleReused name)

    /// A file's check made ahead of the build: what it told its listener, for the build to tell its own in the file's
    /// turn, and every module the check had, each read only when it is asked for, which compiling the file needs as
    /// checking it left them: one the check never read is read then, from where the check would have read it.
    type Ahead =
        { Tell: CompileListener -> unit
          Imports: (string * Lazy<CheckedResult>) list }

    /// How many files are checked at once: the machine's processors, or `NANYX_CHECK_THREADS`; 1 checks none ahead.
    let private threads () =
        match Int32.TryParse(Environment.GetEnvironmentVariable "NANYX_CHECK_THREADS") with
        | true, count when count > 0 -> count
        | _ -> Environment.ProcessorCount

    /// The imports `items` write at their top level and in their module blocks.
    let rec private importsOf (items: TopLevelItem list) : ImportItem list =
        items
        |> List.collect (fun item ->
            match item.Kind with
            | Import imports -> imports
            | ReExport import -> [ import ]
            | ModuleBlock(_, inner) -> importsOf inner
            | _ -> [])

    /// Runs `job` on each of `count` threads with a large stack, and waits for them all.
    let private onThreads (count: int) (job: unit -> unit) =
        [ for _ in 1 .. count -> Nanyx.LargeStack.start job ] |> List.iter _.Join()

    /// The files of `sources` each file imports, by key, for the files this checks ahead; a file it leaves alone has
    /// none.
    let private importGraph (count: int) (modules: PackageModules) (sources: Dictionary<string, string * string>) : Dictionary<string, string list> =
        let keys = Collections.Concurrent.ConcurrentQueue<string>(sources.Keys)
        let read = Collections.Concurrent.ConcurrentDictionary<string, string list option>(sources.Comparer)
        onThreads count (fun () ->
            let mutable key = null
            while keys.TryDequeue &key do
                let _, source = sources[key]
                let imports =
                    try
                        match parseModuleFileWithNames key source with
                        | Result.Error _ -> None
                        | Result.Ok(syntax, _, _) ->
                            importsOf syntax
                            |> List.filter (fun item -> (StandardLibrary.tryModuleName item).IsNone)
                            |> List.map (fun item ->
                                match PackageModules.resolveImport (Some modules) key item with
                                | Result.Ok path when sources.ContainsKey(Path.GetFullPath path) -> Some (Path.GetFullPath path)
                                | _ -> None)
                            |> fun resolved -> if List.forall Option.isSome resolved then Some (resolved |> List.choose id |> List.distinct) else None
                    with _ -> None
                read[key] <- imports)
        // A file that imports one left alone is left alone too.
        let graph = Dictionary<string, string list>(sources.Comparer)
        for KeyValue(key, imports) in read do
            match imports with
            | Some imports -> graph[key] <- imports
            | None -> ()
        let mutable settled = false
        while not settled do
            let dropped = [ for KeyValue(key, imports) in graph do if imports |> List.exists (fun import -> not (graph.ContainsKey import)) then key ]
            for key in dropped do graph.Remove key |> ignore
            settled <- dropped.IsEmpty
        graph

    /// Checks the files of `files`, each a source file of the package `modules` with its text, that can be checked ahead
    /// of the build, several at once, and adds each module those checks gave to `checkedOnce`, by its key. Gives each
    /// file's check, by key, for the build to compile the file from. A file read by a check is read by `readFile`.
    let precheck (readFile: string -> string) (modules: PackageModules) (files: (string * string) list) (checkedOnce: Dictionary<string, CheckedModule>) : Dictionary<string, Ahead> =
        let replays = Dictionary<string, Ahead>()
        let count = min (threads ()) files.Length
        let split = modules.Modules |> Map.exists (fun _ declaring -> declaring.Length > 1)
        if count < 2 || files.Length < 3 || split || OperatingSystem.IsBrowser() then replays
        else
        let comparer = if OperatingSystem.IsLinux() then StringComparer.Ordinal else StringComparer.OrdinalIgnoreCase
        let sources = Dictionary<string, string * string>(comparer)
        for file, source in files do
            sources[Path.GetFullPath file] <- (file, source)
        // Reading the files for their imports is parsing them, and the rest is checking: this thread waits for both.
        let graph = Nanyx.Phases.time Nanyx.Phases.Parsing (fun () -> importGraph count modules sources)
        Nanyx.Phases.time Nanyx.Phases.Checking <| fun () ->
        // Each file with how many of its imports it still waits for, and the files that wait for each.
        let waiting = Dictionary<string, int>(comparer)
        let dependents = Dictionary<string, ResizeArray<string>>(comparer)
        for KeyValue(key, imports) in graph do
            waiting[key] <- imports.Length
            for import in imports do
                match dependents.TryGetValue import with
                | true, found -> found.Add key
                | false, _ -> dependents[import] <- ResizeArray [ key ]
        let gate = obj ()
        // In the build's order, so that the files are checked in the same order from one build to the next where they can be.
        let ready = Queue<string>(files |> List.map (fst >> Path.GetFullPath) |> List.filter (fun key -> graph.ContainsKey key && waiting[key] = 0))
        let mutable running = 0

        // The file `key`'s check is done, and the files that waited for it alone can start.
        let release (key: string) =
            match dependents.TryGetValue key with
            | true, found ->
                for dependent in found do
                    waiting[dependent] <- waiting[dependent] - 1
                    if waiting[dependent] = 0 then ready.Enqueue dependent
            | false, _ -> ()

        let checkOne (key: string) (seeds: KeyValuePair<string, CheckedModule>[]) =
            let _, source = sources[key]
            let recorded = Recorded()
            let checkedModules = Compiler.CheckedModules(Some modules, None, recorded, readFile)
            for KeyValue(seedKey, seed) in seeds do
                checkedModules[seedKey] <- Result.Ok seed
            let result =
                try Some (Compiler.typecheckPackageFile checkedModules (SourceFile key) source)
                with _ -> None
            lock gate (fun () ->
                running <- running - 1
                let made =
                    [ for KeyValue(madeKey, made) in checkedModules do
                          match made with
                          | Result.Ok checkedModule when not (comparer.Equals(madeKey, key)) -> madeKey, checkedModule
                          | _ -> ()
                      match result with
                      | Some (Result.Ok checkedModule) -> key, checkedModule
                      | _ -> () ]
                let agrees (madeKey: string, checkedModule: CheckedModule) =
                    match checkedOnce.TryGetValue madeKey with
                    | true, taken -> obj.ReferenceEquals(taken, checkedModule)
                    | false, _ -> true
                match result with
                | Some (Result.Ok _) when List.forall agrees made ->
                    let own = not (checkedOnce.ContainsKey key)
                    for madeKey, checkedModule in made do
                        checkedOnce.TryAdd(madeKey, checkedModule) |> ignore
                    if own then replays[key] <- { Tell = recorded.Replay; Imports = checkedModules.Imported }
                    release key
                | _ ->
                    for madeKey, checkedModule in made do
                        if not (agrees (madeKey, checkedModule)) || comparer.Equals(madeKey, key) then Compiler.forgetCheck madeKey checkedModule
                    // Another file's check gave this file's module first, and the build took that one.
                    if checkedOnce.ContainsKey key then release key
                Monitor.PulseAll gate)

        let next () =
            lock gate (fun () ->
                while ready.Count = 0 && running > 0 do
                    Monitor.Wait gate |> ignore
                if ready.Count = 0 then None
                else
                    running <- running + 1
                    Some (ready.Dequeue(), Seq.toArray checkedOnce))

        // The first file alone: its check reads the modules every file imports without saying so, once for them all.
        match next () with
        | Some (key, seeds) -> checkOne key seeds
        | None -> ()
        onThreads count (fun () ->
            let mutable more = true
            while more do
                match next () with
                | Some (key, seeds) -> checkOne key seeds
                | None ->
                    more <- false
                    lock gate (fun () -> Monitor.PulseAll gate))
        replays
