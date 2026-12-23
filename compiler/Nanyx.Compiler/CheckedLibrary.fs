namespace NyxCompiler

open System
open System.IO
open System.Security.Cryptography
open System.Text

/// What checking a module gave: the module, or the phase it stopped at and why.
type internal CheckedResult = Result<CheckedModule, CompilationPhase * Diagnostic list>

/// Which checked file each module read from one came from: the checked library, or a package's checked file in the
/// package cache (see `CheckedPackages`), each named by a token of its own. A module read from a file refers to the ids
/// of the modules it imports as that file has them, so a module from one file can be used only with the very modules
/// its file was written against: those read from the files it names.
module internal CheckedFileOrigins =
    let private origins = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, string>()

    /// `result`, read from the file `token` names, recording that the module it holds came from that file when it is read.
    let record (token: string) (result: Lazy<CheckedResult>) : Lazy<CheckedResult> =
        lazy
            (match result.Value with
             | Ok checkedModule -> origins.AddOrUpdate(checkedModule, token)
             | Error _ -> ()
             result.Value)

    /// The token of the file the module `checkedModule` was read from; none for a module this process checked itself.
    let tryFind (checkedModule: CheckedModule) : string option =
        match origins.TryGetValue checkedModule with
        | true, token -> Some token
        | false, _ -> None

/// A standard-library module as an import of it checks it, with the modules it imports, all the way down, each by its
/// `originKey` and read only when it is first asked for: what `Compiler.typecheckImport` keeps of it for the rest of the
/// process.
type internal CheckedLibraryModule = CheckedResult * (string * Lazy<CheckedResult>) list

/// One module in the checked library: its `originKey`, the hash of the source it was checked from, and the keys of the
/// modules it imports, all the way down.
type internal CheckedLibraryEntry =
    { Key: string
      SourceHash: string
      Imports: string list }

/// A module of a package the compiler ships, as an import of it checks it: what `checkedSourceFiles` in `Compiler`
/// keeps of a source file's module.
type internal CheckedShippedModule =
    { /// Its `originKey`: its file's full path.
      Key: string
      /// Every source file its check read, with the text it read: its own and those of the modules it imports.
      Read: (string * string) list
      Module: CheckedModule
      /// The modules it imports, all the way down, each read only when it is first asked for.
      Imports: (string * Lazy<CheckedResult>) list }

/// A module of a shipped package as the file has it: its key, the files its check read, and the keys of the modules it
/// imports, all the way down.
type internal CheckedShippedEntry =
    { Key: string
      Read: (string * string) list
      Imports: string list }

/// A source file of a package the compiler ships, as the file has it: its full path, its text, and what it declares,
/// the module, if it declares one, with whether it exports it, and the defs it marks as entry points. It is what
/// `PackageModules` reads of the file to know the package's modules, which a compile of a loose script needs before it
/// imports anything, and whether the package has an entry, which a build of a package under the host reads (#2308).
type internal CheckedShippedFile =
    { Path: string
      Text: string
      Declares: FileDeclaration }

/// What the checked library says of a module without reading it, by the module's key: the ids of the syntax nodes it
/// has types for, from `FirstNode` to `LastNode`, and the contexts its types have, each with the module that declares
/// it. A compile asks a module only for the nodes of the definitions it inlines and for the contexts the program gives
/// another's name to (see `CheckedLibrary.mayHold`, `CheckedLibrary.mayRename`), so it reads the module only if a
/// node could be its, or a context is one of those.
type internal CheckedModulePlace =
    { Key: string
      FirstNode: int64
      LastNode: int64
      Contexts: (string * ModuleOrigin) list }

/// The checked library as it is written: its modules and the modules of the packages the compiler ships, each with the
/// keys of what it imports, and what checking each of them and of their imports gave, by key, each read only when it is
/// first asked for; with the standard-library modules that export each name, and the module each source file of the
/// shipped packages declares, which every compile needs and would otherwise parse every library file for; and where
/// each module's nodes and contexts are, which a compile would otherwise read every module to learn.
type internal CheckedLibraryFile =
    { Modules: CheckedLibraryEntry list
      Shipped: CheckedShippedEntry list
      Checked: Map<string, Lazy<CheckedResult>>
      /// The standard-library modules that export each name, as `ImportFixes.standardLibraryExports` has them.
      Exports: Map<string, string list>
      Files: CheckedShippedFile list
      /// A place for each module that was checked (see `CheckedModulePlace`).
      Places: CheckedModulePlace list }

/// The standard library checked once, when the compiler is built, so that a compile does not check the prelude and the
/// modules it imports again (#837), with the modules of the packages the compiler ships, which a loose script imports
/// through the console host (#1637), and a program under another shipped host, as the browser's, through that host. The
/// build of `Nanyx.Compiler.CheckedLibrary` checks every module of the library
/// and of the shipped packages and writes them to `checked-library.bin`, which every project that uses the compiler has
/// beside it, and the published `nanyx` too (see `compiler/CheckedLibrary.targets`). A process reads it the first time
/// it imports a library module.
///
/// The file is used only where it is what checking the module would give: it is read only by the build of the compiler
/// that wrote it (`build`, which the library's files are embedded in, so they read as they did then), a library module
/// only for the source it was checked from, and a shipped package's module only while every file its check read reads
/// the same. Any other source, as the editor's unsaved prelude, is checked as before.
///
/// Each module is written once, in a part of its own (see `BinaryData`): a process reads the list of modules, and then
/// only the modules it imports, the first time it does (#1852). A module that refers to another module's types holds a
/// copy of them, since no part refers into another.
///
/// A shipped package's files are where the compiler is (`ShippedPackages.directory`), which is not where the writer
/// was, so the file names a path in that directory relative to it, and a path read back is in this compiler's.
///
/// Its syntax nodes and symbols have ids from `firstId` on, which no process gets to, so they never meet the ids of the
/// modules a process checks itself.
module internal CheckedLibrary =
    /// The first id of a syntax node or a symbol of the checked library.
    let firstId = 1L <<< 56

    let fileName = "checked-library.bin"

    let private magic = "nanyx checked library"

    /// Whether the process reads the checked library: not the one that writes it, which must check every module itself.
    let mutable reading = true

    let private hash (text: string) = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes text))

    /// This build of the compiler: the id of its assembly, which changes when any of its code or the library files it
    /// embeds does.
    let build = typeof<CheckedLibraryFile>.Assembly.ManifestModule.ModuleVersionId.ToString()

    /// What a path in the shipped packages' directory starts with in the file, in place of the directory.
    let private shippedMark = "\u0000packages/"

    let private shippedPrefix = ShippedPackages.directory + string Path.DirectorySeparatorChar

    /// A string as the file has it: a path in the shipped packages' directory relative to it, with forward slashes.
    let private relative (text: string) =
        if text.StartsWith(shippedPrefix, StringComparison.Ordinal) then
            shippedMark + text.Substring(shippedPrefix.Length).Replace(Path.DirectorySeparatorChar, '/')
        else
            text

    /// A string the file has, as this compiler has it: a path relative to the shipped packages' directory in it.
    let private absolute (text: string) =
        if text.StartsWith(shippedMark, StringComparison.Ordinal) then
            shippedPrefix + text.Substring(shippedMark.Length).Replace('/', Path.DirectorySeparatorChar)
        else
            text

    /// What the file says of the module `key` without its being read (see `CheckedModulePlace`). A module with no node
    /// is placed where no node is.
    let private placeOf (key: string) (checkedModule: CheckedModule) : CheckedModulePlace =
        let nodes = Seq.append checkedModule.RawExprTypes.Keys checkedModule.RawCalleeTypes.Keys
        { Key = key
          FirstNode = if Seq.isEmpty nodes then 0L else Seq.min nodes
          LastNode = if Seq.isEmpty nodes then -1L else Seq.max nodes
          Contexts = checkedModule.Typed.TypeDefs |> Map.toList |> List.filter (fun (_, info) -> info.IsContext) |> List.map (fun (name, info) -> name, info.Home) }

    /// Writes the library's `modules`, the shipped packages' `shipped`, the library's `exports` and the shipped packages'
    /// source `files` to the file at `path`.
    let write
        (path: string)
        (modules: (string * string * CheckedLibraryModule) list)
        (shipped: CheckedShippedModule list)
        (exports: Map<string, string list>)
        (files: CheckedShippedFile list)
        =
        let checkedResults =
            [ for _, _, (_, imports) in modules do
                  yield! imports
              for key, _, (own, _) in modules do
                  yield key, lazy own
              for entry in shipped do
                  yield! entry.Imports
                  yield entry.Key, lazy (Ok entry.Module) ]
            |> List.fold (fun checkedResults (key, result) -> if Map.containsKey key checkedResults then checkedResults else checkedResults |> Map.add key result) Map.empty
        let file =
            { Modules =
                modules
                |> List.sortBy (fun (key, _, _) -> key)
                |> List.map (fun (key, source, (_, imports)) -> { CheckedLibraryEntry.Key = key; SourceHash = hash source; Imports = List.map fst imports })
              Shipped =
                shipped
                |> List.sortBy _.Key
                |> List.map (fun entry -> { CheckedShippedEntry.Key = entry.Key; Read = entry.Read; Imports = List.map fst entry.Imports })
              Checked = checkedResults
              Exports = exports
              Files = files |> List.sortBy _.Path
              Places =
                checkedResults
                |> Map.toList
                |> List.choose (fun (key, result) -> match result.Value with Ok checkedModule -> Some (placeOf key checkedModule) | Error _ -> None) }
        use stream = File.Create path
        use writer = new BinaryWriter(stream)
        writer.Write magic
        writer.Write build
        BinaryData.write writer relative typeof<CheckedLibraryFile> file

    /// Where the compiler finds the checked library: beside it.
    let path = Path.Combine(AppContext.BaseDirectory, fileName)

    /// The checked library at `path`, if it is there and the build of the compiler `writtenBy` wrote it. Its modules are
    /// read from the file's bytes when they are first asked for.
    let read (path: string) (writtenBy: string) : CheckedLibraryFile option =
        Nanyx.Phases.time Nanyx.Phases.Library <| fun () ->
        if not (File.Exists path) then
            None
        else
            let bytes = File.ReadAllBytes path
            use reader = new BinaryReader(new MemoryStream(bytes, false))
            if reader.ReadString() <> magic || reader.ReadString() <> writtenBy then
                None
            else
                Some (BinaryData.read bytes (int reader.BaseStream.Position) absolute typeof<CheckedLibraryFile> :?> CheckedLibraryFile)

    /// Whether the file at `path` is there but isn't a checked library the build of the compiler `writtenBy` wrote, so
    /// that `read` won't read it. Only the start of the file is read.
    let isOfAnotherBuild (path: string) (writtenBy: string) : bool =
        if not (File.Exists path) then
            false
        else
            use reader = new BinaryReader(File.OpenRead path)
            try
                reader.ReadString() <> magic || reader.ReadString() <> writtenBy
            with :? EndOfStreamException ->
                true

    /// The warning (`NYX0313`) that the checked library beside the compiler is another build's, so that every compile
    /// checks the standard library from its source; none when it is this build's, when there is none, and in the process
    /// that writes it. A compiler published with its own assembly trimmed has another build's: trimming rewrites the
    /// assembly, and with it the id `build` is, after the library was written.
    let anotherBuildsWarnings : Lazy<Diagnostic list> =
        lazy
            (if reading && isOfAnotherBuild path build then
                 [ Diagnostics.general
                       DiagnosticCodes.CheckedLibraryOfAnotherBuild
                       $"The checked standard library beside the compiler, '{path}', was written by another build of it, so it isn't read and every compile checks the standard library from its source, which takes seconds. A compiler published with its own assembly trimmed has one, since trimming rewrites the assembly after the library is written: publish it as a release is, with -p:TrimMode=partial, which trims only the framework"
                   |> Diagnostics.about fileName ]
             else
                 [])

    let private file = lazy (if reading then read path build else None)

    let private modules =
        lazy (file.Value |> Option.map (fun file -> file.Modules |> List.map (fun entry -> entry.Key, entry) |> Map.ofList) |> Option.defaultValue Map.empty)

    let private shipped =
        lazy (file.Value |> Option.map (fun file -> file.Shipped |> List.map (fun entry -> entry.Key, entry) |> Map.ofList) |> Option.defaultValue Map.empty)

    /// The standard-library modules that export each name, by their import paths (see
    /// `ImportFixes.standardLibraryExportPaths`): as the file has them, or from the library's sources if there is no file.
    let standardLibraryExportPaths : Lazy<Map<string, string list>> =
        lazy
            (match file.Value with
             | Some file -> ImportFixes.exportPaths file.Exports
             | None -> ImportFixes.standardLibraryExportPaths.Value)

    /// `standardLibraryExportPaths` with each module named by the public module a program imports it through (see
    /// `StandardLibrary.publicImportPaths`): the imports an error or a fix for a name that is not in scope suggests.
    let standardLibraryImportPaths : Lazy<Map<string, string list>> =
        lazy (StandardLibrary.publicImportPaths standardLibraryExportPaths.Value)

    /// Tells `PackageModules` the module each source file of the shipped packages declares, as the file has it, so that
    /// a compile does not parse the files to learn their modules' names (see `PackageModules.knowDeclaration`).
    let knowShippedDeclarations : Lazy<unit> =
        lazy
            (match file.Value with
             | Some file ->
                 for shippedFile in file.Files do
                     PackageModules.knowDeclaration shippedFile.Path shippedFile.Text shippedFile.Declares
             | None -> ())

    /// What checking each module gave, as the file has it, each read when it is first asked for and recorded as the
    /// checked library's (see `CheckedFileOrigins`), by key.
    let private checkedResults =
        lazy (file.Value.Value.Checked |> Map.map (fun _ result -> CheckedFileOrigins.record build result))

    let private places =
        lazy
            (let places = System.Collections.Generic.Dictionary<string, CheckedModulePlace>()
             match file.Value with
             | Some file -> for place in file.Places do places[place.Key] <- place
             | None -> ()
             places)

    /// Whether the module `key`, not read yet, could have a type for the node `id`: not when `id` is one of the
    /// checked library's and the file places the module's nodes elsewhere. A module the file doesn't place could.
    let mayHold (key: string) (id: int64) : bool =
        id < firstId
        || match places.Value.TryGetValue key with
           | true, place -> place.FirstNode <= id && id <= place.LastNode
           | false, _ -> true

    /// Whether the module `key`, not read yet, could have a context the program gives another's name to, as
    /// `ShadowedContexts.renamesOf` finds them: one of a name `program` gives a home that is not the context's. A
    /// module the file doesn't place could.
    let mayRename (key: string) (program: string -> ModuleOrigin option) : bool =
        match places.Value.TryGetValue key with
        | true, place -> place.Contexts |> List.exists (fun (name, home) -> program name |> Option.exists (fun given -> given <> home))
        | false, _ -> true

    /// What checking the module `key` gave, as the file has it, read when it is first asked for.
    let private checkedResult (key: string) = checkedResults.Value[key]

    /// The library module `key` (its `originKey`) as the checked library has it, if the library was checked from
    /// `source`.
    let tryFind (key: string) (source: string) : CheckedLibraryModule option =
        if reading then
            modules.Value
            |> Map.tryFind key
            |> Option.filter (fun entry -> entry.SourceHash = hash source)
            |> Option.map (fun entry -> (checkedResult key).Value, entry.Imports |> List.map (fun import -> import, checkedResult import))
        else
            None

    /// The module of the shipped package's file `key` (its `originKey`) as the checked library has it, if every file its
    /// check read reads the same through `readFile`.
    let tryFindShipped (key: string) (readFile: string -> string) : CheckedShippedModule option =
        let readsTheSame (file: string, text: string) =
            try readFile file = text with _ -> false
        if reading then
            shipped.Value
            |> Map.tryFind key
            |> Option.filter (fun entry -> List.forall readsTheSame entry.Read)
            |> Option.bind (fun entry ->
                match (checkedResult key).Value with
                | Ok checkedModule ->
                    Some { CheckedShippedModule.Key = key; Read = entry.Read; Module = checkedModule; Imports = entry.Imports |> List.map (fun import -> import, checkedResult import) }
                | Error _ -> None)
        else
            None
