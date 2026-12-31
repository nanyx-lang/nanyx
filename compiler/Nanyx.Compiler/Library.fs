namespace NyxCompiler

open System
open System.IO
open System.Text.RegularExpressions
open Parser.Program
open NyxCompiler.ExpressionRewrites
open NyxCompiler.ModuleOrigins
open NyxCompiler.ImportMerging
open NyxCompiler.TypedItems

module Compiler =
    let private normalizeSource (source: string) =
        source.Replace("\r\n", "\n").Replace("\r", "\n")

    /// The diagnostic for a failed parse.
    let syntaxError (error: ParseError) = Diagnostics.ofParseError error

    /// The diagnostics for the parse of `source`, the file `filePath`, failing with `error`: each character that looks
    /// like one Nanyx reads and isn't that it fails at, and then the syntax error it fails with next, if any (see
    /// `LookAlikes`).
    let private syntaxErrors (filePath: string) (source: string) (error: ParseError) =
        let lookAlikes, rest = LookAlikes.diagnose filePath source error
        lookAlikes @ (rest |> Option.map syntaxError |> Option.toList)

    /// Whether `diagnostic` reports a mistake in the syntax: a parse error or a look-alike character.
    let private isSyntaxError (diagnostic: Diagnostic) =
        List.contains diagnostic.Code Diagnostics.parseErrorCodes || diagnostic.Code = DiagnosticCodes.LookAlikeCharacter.Code

    /// Whether the text `result` is the compile of has mistakes in its syntax, so the items they are in were left out
    /// of what was typed.
    let hasSyntaxErrors (result: CompileResult) = result.Diagnostics |> List.exists isSyntaxError

    /// The source of the file at `filePath` parsed past its mistakes, with its doc comments and the diagnostics for the
    /// syntax errors found, which may be none (see `parseModuleFileWithDocsRecovering`), or the errors for contexts
    /// joined with `&` or `+` rather than separated by `,` (see `ContextSeparators`) and keywords written in an old
    /// order (see `KeywordOrder`), after the syntax errors. It is as the build parsed it to read what it declares and
    /// imports, if it did (see `World`), unless it is to be parsed `afresh`.
    let private parseWithDocs (afresh: bool) (filePath: string) (source: string) =
        let (items, _, _) as parsedModule, docComments, errors =
            if afresh then World.ParsedAfresh(filePath, source) else World.disk.Parsed(filePath, source)
        let parsed = parsedModule, docComments
        // An error at a character an earlier look-alike's fix rewrites, as the second of a pair of curly quotes
        // is, is that diagnostic's.
        let fixedBy (diagnostic: Diagnostic) (error: ParseError) =
            diagnostic.Fixes |> List.exists (fun fix -> fix.Edits |> List.exists (fun edit -> edit.Span.Start <= error.Span.Start && error.Span.Start < edit.Span.End))
        let syntax =
            errors
            |> List.fold
                (fun (found: Diagnostic list) error ->
                    if found |> List.exists (fun diagnostic -> fixedBy diagnostic error) then found
                    else found @ syntaxErrors filePath source error)
                []
            |> List.distinctBy (fun diagnostic -> diagnostic.Code, diagnostic.Span)
        match ContextSeparators.check (normalizeSource source) items @ KeywordOrder.check (normalizeSource source) items with
        | [] -> Ok (parsed, syntax)
        | oldForms -> Error (syntax @ oldForms)

    /// The modules one compilation has checked, by `originKey`, so that a module imported along several paths is
    /// checked once and every importer sees the same symbols; with the package whose files' imports are resolved
    /// through its module table, if the compilation is of a package's file; with the standard-library file open in
    /// the editor, if the compilation is of one (see `compileStandardLibraryFile`); and the listener each module's check
    /// is reported to; and how the compilation reads the text of a source file other than the one it compiles, given its
    /// full path (from disk, or an editor's unsaved buffer).
    type internal CheckedModules(package: PackageModules option, edited: EditedLibraryFile option, listener: CompileListener, readFile: string -> string) =
        inherit System.Collections.Generic.Dictionary<string, Result<CheckedModule, CompilationPhase * Diagnostic list>>()
        /// The modules an import brought in with it that have not been needed yet: those read from the checked library are
        /// read only when something needs them (see `CheckedLibrary`).
        let pending = System.Collections.Generic.Dictionary<string, Lazy<Result<CheckedModule, CompilationPhase * Diagnostic list>>>()
        new(package, edited, listener) = CheckedModules(package, edited, listener, SharedFiles.readText)
        new(package) = CheckedModules(package, None, CompileListener.none)
        member _.Package = package

        /// Adds the module `key`, which an import brought in with it, unless the compilation has it already.
        member this.AddImported(key: string, imported: Lazy<Result<CheckedModule, CompilationPhase * Diagnostic list>>) =
            if not (this.ContainsKey key) then
                if imported.IsValueCreated then this.TryAdd(key, imported.Value) |> ignore
                else pending.TryAdd(key, imported) |> ignore

        /// The module `key`, if the compilation has it, read now if an import brought it in and nothing needed it before.
        member this.TryGetChecked(key: string, [<System.Runtime.InteropServices.Out>] checkedModule: byref<Result<CheckedModule, CompilationPhase * Diagnostic list>>) =
            match pending.TryGetValue key with
            | true, imported when not (this.ContainsKey key) ->
                this.[key] <- imported.Value
                pending.Remove key |> ignore
            | _ -> ()
            this.TryGetValue(key, &checkedModule)

        /// Every module the compilation has, each read only when it is asked for: those it checked or needed, and those
        /// imports brought in that nothing has needed yet.
        member this.Imported : (string * Lazy<Result<CheckedModule, CompilationPhase * Diagnostic list>>) list =
            // A forced `lazy`: F#'s `Lazy.CreateFromValue` says its value is not created.
            let ready checkedModule = let read = lazy checkedModule in read.Force() |> ignore; read
            [ for KeyValue(key, checkedModule) in this -> key, ready checkedModule
              for KeyValue(key, imported) in pending do
                  if not (this.ContainsKey key) then yield key, imported ]
        member _.Listener = listener
        member _.Edited = edited
        /// The checked file of the package this compilation checks to write it (see `CheckedPackages`), if it is one:
        /// that package's own files are checked from their source.
        member val Writing: string option = None with get, set
        member _.ReadFile(path: string) = readFile path

        /// The file the syntax nodes of the module from `origin` are reported in: the editor's, for the file it has open.
        member _.FileName(origin: ModuleOrigin) =
            match edited with
            | Some edited when origin = StandardLibraryModule edited.Module -> edited.Path
            | _ -> sourceFileName origin

    /// The standard-library modules this process has checked, by `originKey` and source, each with the modules it
    /// imports, which a compilation that imports it needs too (`compileFrom` resolves inlined definitions' types by
    /// them). A checked module is never changed, and sharing one is safe: its type variables are numbered by the module
    /// itself, as they would be if it were checked again, and its syntax nodes and symbols keep ids no other module has.
    let private checkedStandardLibrary =
        System.Collections.Concurrent.ConcurrentDictionary<string * string, Lazy<Result<CheckedModule, CompilationPhase * Diagnostic list> * (string * Lazy<Result<CheckedModule, CompilationPhase * Diagnostic list>>) list>>()

    /// What a module is checked for.
    type private CheckedFor =
        /// For a module that imports it: it holds what is its own.
        | ForImport
        /// As the root of a program, which it gathers (see `ProgramGathering`).
        | ForProgram
        /// As a file of a package a build compiles: the root of a program if it has an entry point, or is the root
        /// the build makes up, and as for an import if not.
        | ForPackageFile
        /// As the root a build makes up, in two parts: as for an import, which is kept while what it imports shows
        /// what it did, with the way to gather its program onto it kept beside it (see `programsOf`).
        | ForKeptRoot

    /// The way to gather a program onto the check of its root, for a root checked `ForKeptRoot`, kept with that
    /// check: given the checks of the modules the build has now, by `originKey`, the root as `ForProgram` checks it.
    /// What it gathers reads each module's check, where the root's own check reads only what its imports show.

    let private programsOf =
        System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, (string -> CheckedModule option) -> Result<CheckedModule, CompilationPhase * Diagnostic list>>()

    /// What a check stood on (see `CheckedSourceFile.StoodOn`).
    type private Standing =
        { /// The module's own files, its other fragments' among them, each with the text the check read.
          Own: (string * string) list
          /// What each module the check merged showed it (see `ModuleShows`), by `originKey`, but for the standard
          /// library's, which are the same for as long as the process runs.
          Shown: (string * Shown) list }

    /// A source file's module as a compilation that imported it checked it (see `checkedSourceFiles`).
    type private CheckedSourceFile =
        { /// The package whose module table its imports were resolved through.
          Package: PackageModules option
          /// Every source file its check read, with the text it read: its own, its other fragments', and those of the
          /// modules it imports, all the way down.
          Read: (string * string) list
          Module: CheckedModule
          /// The modules it imports, all the way down, as `checkedStandardLibrary` keeps them.
          Imports: (string * Lazy<Result<CheckedModule, CompilationPhase * Diagnostic list>>) list
          /// What the check stood on, where that is known: while the module's own files read the same and each module
          /// it merged shows the same, the check stands, though a file one of those modules read has changed (see
          /// `keptCheck`).
          StoodOn: Standing option }

    /// The source files' modules this process has checked as imports, by `originKey`, each kept while it stands (see
    /// `keptCheck`), so the language server does not check a large module again each time a file that imports it
    /// changes. Only a module that checked without errors is kept: an error can depend on which file the compilation
    /// started from (an import cycle is reported where that file enters it).
    let private checkedSourceFiles = System.Collections.Concurrent.ConcurrentDictionary<string, CheckedSourceFile>()

    /// What the check `checked` of the file at `path` stood on, in the compilation that made it, whose reads are `read`;
    /// none if a file of its own was not read through `read`, or the compilation lacks a module it merged. None for the
    /// root of a program, which holds the bodies of what it reaches.
    let private standingOf (compilation: CheckedModules) (path: string) (read: (string * string) seq) (checked: CheckedModule) : Standing option =
        if checked.IsProgram then None else
        let own = path :: checked.Fragments |> List.map (fun file -> read |> Seq.tryFind (fun (readFile, _) -> readFile = file))
        let shown =
            checked.Imports
            |> List.filter (fun importKey -> not (importKey.StartsWith(StandardLibrary.importPrefix, StringComparison.Ordinal)))
            |> List.map (fun importKey ->
                match compilation.TryGetChecked importKey with
                | true, Ok imported -> Some (importKey, ModuleShows.ofChecked imported)
                | _ -> None)
        if List.forall Option.isSome own && List.forall Option.isSome shown then Some { Own = List.choose id own; Shown = List.choose id shown }
        else None

    /// The check `checkedSourceFiles` keeps of the module `key`, if it was kept for the package `checkedModules` compiles
    /// and it stands: every file it read reads the same now; or its own files do, and each module it merged, as
    /// `current` gives it now, by `originKey`, has no errors and shows what it showed the check. So an edit to a body
    /// checks its module again and no module that imports it, and an edit to a type, an export or an import checks
    /// those that import it too. A module with an error is checked again by its importers, which report it through
    /// their imports. A package checked to write its checked file reuses none: its ids move.
    let private keptCheck (checkedModules: CheckedModules) (key: string) (current: string -> Result<CheckedModule, CompilationPhase * Diagnostic list>) : CheckedSourceFile option =
        let readsTheSame (file: string, text: string) =
            try checkedModules.ReadFile file = text with _ -> false
        // A program's root changes no other module's check, so one checked without it is that module's with it.
        let withoutRoot (package: PackageModules option) = package |> Option.map (fun package -> { package with EntryRoot = None })
        let showsTheSame (importKey: string, before: Shown) =
            match current importKey with
            | Ok imported when imported.Errors.IsEmpty && imported.ImportedErrors.IsEmpty ->
                let now = ModuleShows.ofChecked imported
                obj.ReferenceEquals(now, before) || ModuleShows.fingerprint now = ModuleShows.fingerprint before
            | _ -> false
        match checkedSourceFiles.TryGetValue key with
        | true, kept when checkedModules.Writing.IsNone && withoutRoot kept.Package = withoutRoot checkedModules.Package ->
            if List.forall readsTheSame kept.Read then Some kept
            else

                match kept.StoodOn with
                | Some stoodOn when kept.Module.ImportedErrors.IsEmpty && List.forall readsTheSame stoodOn.Own && List.forall showsTheSame stoodOn.Shown ->
                    // The check now stands on its modules as they are, and has read what their checks read, where the
                    // process keeps those: the next compilation finds nothing changed. A module the process keeps no
                    // check of, as one read from a package's checked file, read what this check said it read.
                    let parts =
                        stoodOn.Shown
                        |> List.choose (fun (importKey, _) ->
                            match checkedSourceFiles.TryGetValue importKey, checkedModules.TryGetChecked importKey with
                            | (true, part), (true, Ok imported) when obj.ReferenceEquals(part.Module, imported) -> Some (importKey, part)
                            | _ -> None)
                    let ready (checkedModule: Result<CheckedModule, CompilationPhase * Diagnostic list>) =
                        let read = lazy checkedModule
                        read.Force() |> ignore
                        read
                    let readNow = stoodOn.Own @ (parts |> List.collect (fun (_, part) -> part.Read))
                    let filesNow = readNow |> List.map fst |> Set.ofList
                    let importsNow = parts |> List.collect (fun (importKey, part) -> (importKey, ready (Ok part.Module)) :: part.Imports)
                    let keysNow = importsNow |> List.map fst |> Set.ofList
                    let importsBefore =
                        kept.Imports
                        |> List.filter (fun (importKey, _) -> not (keysNow.Contains importKey))
                        |> List.map (fun (importKey, imported) ->
                            // One the compilation has is as it is now, not as it was when this check was made.
                            if importKey.StartsWith(StandardLibrary.importPrefix, StringComparison.Ordinal) then importKey, imported
                            else
                                match checkedModules.TryGetChecked importKey with
                                | true, now -> importKey, ready now
                                | false, _ -> importKey, imported)
                    let again =
                        { kept with
                            Read = readNow @ (kept.Read |> List.filter (fun (file, _) -> not (filesNow.Contains file))) |> List.distinct
                            Imports = importsNow @ importsBefore |> List.distinctBy fst
                            StoodOn = standingOf checkedModules key stoodOn.Own kept.Module }
                    checkedSourceFiles.[key] <- again
                    Some again
                | _ -> None
        | _ -> None

    /// Has the check `checked` of the module `key`, made from source by `compilation`, written to its file (see
    /// `CheckedModuleFiles`), with what it stood on, `standing`, and the keys of the modules it imported, `imports`.
    /// A check whose standing isn't known is not written, nor one that an import's errors may have changed.
    let private writeModuleFile (compilation: CheckedModules) (key: string) (checked: CheckedModule) (standing: Standing option) (imports: string list) =
        match compilation.Package, standing with
        | Some package, Some standing when CheckedModuleFiles.writes.Value && compilation.Writing.IsNone && checked.ImportedErrors.IsEmpty ->
            CheckedModuleFiles.write package key checked standing.Own standing.Shown imports
        | _ -> ()

    /// `kept`, the kept check of the module `key`, reused by `checkedModules`: reported as reused, with its imports.
    let private reuseKept (checkedModules: CheckedModules) (key: string) (kept: CheckedSourceFile) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        checkedModules.Listener.ModuleReused key
        for importKey, imported in kept.Imports do
            checkedModules.AddImported(importKey, imported)
        Ok kept.Module

    /// The checked files of the packages in the package cache this process has read, or written, by path; none for one
    /// it can't use (see `CheckedPackages`).
    let private checkedPackages = System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<CheckedPackage option>>()

    /// Forgets the checked files of packages this process has read, and the checks it keeps of source files under
    /// `directory`, so that the next compilation of a package there reads them again, as a new process does.
    let internal forgetCheckedPackages (directory: string) =
        checkedPackages.Clear()
        for key in checkedSourceFiles.Keys do
            if key.StartsWith(directory, StringComparison.Ordinal) then checkedSourceFiles.TryRemove key |> ignore

    /// The build's host: the package's (see `PackageModules.Host`), none for a library, the one a script's `::host`
    /// names, or the console host for a loose script or source; with its package's modules, where the import of the
    /// host, and the host's own imports, resolve.
    let private buildHostOf (checkedModules: CheckedModules) : Host option * PackageModules option =
        match checkedModules.Package with
        | Some package -> package.Host, package.HostPackage
        | None ->
            CheckedLibrary.knowShippedDeclarations.Force()
            Some HostPackages.console.Value, ShippedPackages.tryModules Hosts.consolePackage

    /// The test host's package's modules, in a test build (see `PackageModules.TestHost`).
    let private testHostModulesOf (checkedModules: CheckedModules) : PackageModules option =
        checkedModules.Package |> Option.bind _.TestHost |> Option.map snd

    /// In a test build, the application the program depends on, directly or through others, that the file at `path` is
    /// a source file of, or a file of whose host's package: a test package's tests import an application's modules, which
    /// keep its host and see its prelude, as they do in its own test build, and so in an editor's check of a test file
    /// (see `Package.modulesFor`). None in any other build, where a package the program depends on is a library.
    let private applicationOf (checkedModules: CheckedModules) (path: string) : PackageModules option =
        let rec applications (modules: PackageModules) =
            modules.Dependencies |> List.collect (fun dependency -> (if dependency.Host.IsSome then [ dependency ] else []) @ applications dependency)
        let owns (application: PackageModules) =
            PackageModules.contains application path
            || application.HostPackage |> Option.exists (fun hostModules -> (PackageModules.ownerOf hostModules path).IsSome)
        match checkedModules.Package with
        | Some ({ TestHost = Some _ } as package) when not (PackageModules.isProgramFile package path) -> applications package |> List.tryFind owns
        | _ -> None

    /// The host of the module from `origin`, with its package's modules: the build's (see `buildHostOf`), but in a test
    /// build for its root, and for a module of the test host's own package, which run under the test host; and for a
    /// module of an application the program depends on, or of its host's package, which keep its host (see
    /// `applicationOf`).
    let private hostOf (checkedModules: CheckedModules) (origin: ModuleOrigin) : Host option * PackageModules option =
        match origin, checkedModules.Package with
        | SourceFile path, Some ({ TestHost = Some(testHost, testModules) } as package)
            when package.TestRoot |> Option.exists (PackageModules.samePath path) || (PackageModules.ownerOf testModules path).IsSome ->
            Some testHost, Some testModules
        | SourceFile path, _ ->
            match applicationOf checkedModules path with
            | Some application -> application.Host, application.HostPackage
            | None -> buildHostOf checkedModules
        | _ -> buildHostOf checkedModules

    /// The name of the package the module from `origin` is a file of, among the packages of the build: the program's,
    /// those it depends on, and their hosts'. None for a script's own file, the standard library's and source in no
    /// file.
    let private packageNameOf (checkedModules: CheckedModules) (origin: ModuleOrigin) : string option =
        let rec ownerIn (modules: PackageModules) (path: string) : PackageModules option =
            let hostOwner (modules: PackageModules) =
                modules.HostPackage
                |> Option.bind (fun host -> ownerIn host path)
                |> Option.orElseWith (fun () -> modules.TestHost |> Option.bind (fun (_, host) -> ownerIn host path))
            PackageModules.ownerOf modules path
            |> Option.orElseWith (fun () -> hostOwner modules)
            |> Option.orElseWith (fun () -> modules.Dependencies |> List.tryPick hostOwner)
        match origin with
        | SourceFile path ->
            [ checkedModules.Package; snd (buildHostOf checkedModules) ]
            |> List.choose id
            |> List.tryPick (fun modules -> ownerIn modules path)
            |> Option.map _.Package
        | StandardLibraryModule _
        | InMemory -> None

    /// Parses, desugars and type-checks one module, resolving and checking the modules it imports first. An
    /// error says which phase it came from. The check is reported to the listener of `checkedModules` as it starts
    /// and ends, by the module's `originKey`, with the imports' checks inside it.
    let rec internal typecheckModule (checkedModules: CheckedModules) (origin: ModuleOrigin) (source: string) (visited: Set<string>) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        typecheckModuleAs ForProgram checkedModules origin source visited

    /// `typecheckModule`, of a module checked for `checkedFor`.
    and private typecheckModuleAs (checkedFor: CheckedFor) (checkedModules: CheckedModules) (origin: ModuleOrigin) (source: string) (visited: Set<string>) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        let key = originKey origin
        checkedModules.Listener.ModuleStarted key
        let stopwatch = System.Diagnostics.Stopwatch.StartNew()
        let checkedModule = checkModule checkedFor checkedModules origin source visited
        checkedModules.Listener.ModuleFinished(key, stopwatch.Elapsed)
        checkedModule

    /// `typecheckModuleAs`, unreported.
    and private checkModule (checkedFor: CheckedFor) (checkedModules: CheckedModules) (origin: ModuleOrigin) (source: string) (visited: Set<string>) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        Nanyx.Phases.time Nanyx.Phases.Checking <| fun () ->
        Nanyx.Phases.step "a module's host and source" <| fun () ->
        let key = originKey origin
        let buildHost, hostModules = hostOf checkedModules origin
        // A file of the host's package, or of a package it depends on, such as the interface package it implements.
        let inHostPackage (path: string) = hostModules |> Option.exists (fun modules -> (PackageModules.ownerOf modules path).IsSome)
        // A file that may require `HostRuntime`: one of a host's own package, its roots and the modules they share, or of
        // a host library the host's package depends on (see `HostLibraries.field`). The host is the build's, and the
        // package being built when it is a host itself, as when it is checked or packed on its own; so is a host library
        // being built on its own.
        let hostPackages =
            Option.toList hostModules
            @ (checkedModules.Package |> Option.filter _.DeclaresHost |> Option.toList)
        let isHost (path: string) =
            hostPackages
            |> List.exists (fun modules ->
                modules.Files |> List.exists (PackageModules.samePath path)
                || PackageModules.ownerOf modules path |> Option.exists _.HostLibrary)
            || checkedModules.Package
               |> Option.exists (fun package -> package.HostLibrary && package.Files |> List.exists (PackageModules.samePath path))
        // The module's own host: the build's, for a module of the program itself, which sees the host's prelude and may
        // declare its `@entry`, and in a test build an application's, for one of its modules (see `applicationOf`). A file
        // of another package the program depends on, or of the host's package or one it depends on, is a library's, and a
        // module of the standard library is the standard library's: none.
        let application = match origin with SourceFile path -> applicationOf checkedModules path | _ -> None
        let host =
            match origin with
            | StandardLibraryModule _ -> None
            | SourceFile path when inHostPackage path -> None
            | SourceFile _ when application.IsSome -> buildHost
            | SourceFile path when checkedModules.Package |> Option.exists (fun package -> not (PackageModules.isProgramFile package path)) -> None
            | SourceFile _
            | InMemory -> buildHost
        let preludeKey = originKey (StandardLibraryModule StandardLibrary.preludeModuleName)
        // The imports of `module'`, whose `module name =` blocks are `moduleBlocks`. Every module but the prelude imports
        // it first, so that anything it imports or defines itself wins. An import of a `module name =` block of this file
        // is not of another file: inference resolves it.
        // Then the host's prelude, in a module of the program (see `Host.Prelude`).
        let hostPrelude =
            host
            |> Option.bind _.PreludeImport
            |> Option.map (fun prelude -> ImportItem.synthetic (ModuleImport prelude) None)
        let importsOf moduleBlocks (module': Module) =
            let blockImported = NyxCompiler.Infer.blockImports moduleBlocks module' |> List.map _.Import
            let fileImports = SyntaxTree.collectImports module' |> List.filter (fun item -> not (List.contains item blockImported))
            // Those in expressions' blocks come first, so as not to replace the module's own (see `LocalImport`).
            let localImports = SyntaxTree.blockStatementImports module' |> List.map fst
            if key = preludeKey then
                localImports @ fileImports
            else
                ImportItem.synthetic (ModuleImport (StandardLibrary.importPrefix + StandardLibrary.preludeModuleName)) None
                :: Option.toList hostPrelude
                @ localImports
                @ fileImports
        // The module an import brings in, checked, with where it is from; each import is checked once.
        let importedModules = System.Collections.Generic.Dictionary<ImportItem, Result<ModuleOrigin * CheckedModule, Diagnostic list>>(HashIdentity.Structural)
        let importModule (item: ImportItem) : Result<ModuleOrigin * CheckedModule, Diagnostic list> =
            match importedModules.TryGetValue item with
            | true, imported -> imported
            | false, _ ->
                let imported = checkImportItem checkedModules origin key hostModules inHostPackage visited item
                importedModules.[item] <- imported
                imported
        // The kinds of the workflow keywords the modules `imports` bring in declare (see `CheckedModule.KeywordKinds`).
        let importedKeywordKinds (imports: ImportItem list) =
            imports
            |> List.choose (fun item -> match importModule item with Ok (_, imported) -> Some (ModuleShows.ofChecked imported).KeywordKinds | Error _ -> None)
            |> List.fold (fun kinds imported -> Attributes.withKeywordKinds imported kinds) Map.empty
        // The doc comments of the module's other files, if it is split across files, by the file, noted as each file is
        // parsed, or the errors it has (see `parseWithDocs`).
        let fragmentDocs = ResizeArray<string * Lazy<FileDocComments>>()
        // The module's other files, as each is read.
        let fragments = ResizeArray<string>()
        let readFragment (file: string) =
            fragments.Add file
            checkedModules.ReadFile file
        let parseFragment (path: string) (text: string) : Result<ParsedFile, Diagnostic list> =
            match parseWithDocs checkedModules.Writing.IsSome path text with
            | Ok ((parsed, docs), []) ->
                fragmentDocs.Add((path, docs))
                Ok parsed
            | Ok (_, errors)
            | Error errors -> Error errors
        let resolved =
            // A module with syntax errors is checked with the items that read, for the editor's features, and the errors
            // are its own: it cannot be run or imported.
            parseWithDocs checkedModules.Writing.IsSome (checkedModules.FileName origin) source
            // A module split across files is checked as one: its other files' items join this one's.
            |> Result.bind (fun ((parsed, docComments), syntaxDiagnostics) ->
                let packages = Option.toList checkedModules.Package @ Option.toList hostModules
                PartialModules.assemble parseFragment (PartialModules.otherFragments readFragment packages checkedModules.Edited origin) parsed
                |> Result.map (fun assembled -> (let ast, _, _ = parsed in ast), docComments, assembled, syntaxDiagnostics)
                |> Result.mapError (fun diagnostics -> syntaxDiagnostics @ diagnostics))
            |> Result.mapError (fun diagnostics -> Parsed, diagnostics)
            // A record that names a field twice is reported before anything is inferred from it (see `DuplicateFields`).
            |> Result.bind (fun ((_, _, (items, declared, _), syntaxDiagnostics) as parsed) ->
                match DuplicateFields.check declared items with
                | [] -> Ok parsed
                | errors -> Error (Parsed, syntaxDiagnostics @ errors))
            |> Result.bind (fun (ast, docComments, (items, declared, moduleBlocks), syntaxDiagnostics) ->
                match WorkflowDesugaring.desugarWithDiagnostics (importedKeywordKinds (importsOf moduleBlocks items)) items with
                | _, (_ :: _ as errors), _, _, _ -> Error (Desugared, syntaxDiagnostics @ errors)
                | desugaredAst, [], memberPlaces, lowered, delayCalls ->
                    // A test build's program files, but its root, run their tests through the dispatcher it gives
                    // them, and have no entry point; nor has an application's the program depends on.
                    let testBuild =
                        match origin, checkedModules.Package with
                        | SourceFile path, Some ({ TestRoot = Some root } as package) when PackageModules.isProgramFile package path ->
                            not (PackageModules.samePath path root)
                        | SourceFile path, _ -> application |> Option.exists (fun application -> PackageModules.contains application path)
                        | _ -> false
                    // The root of a program made of parts passes their record to the host, as an `@entry` def is.
                    let entryRoot = checkedModules.Package |> Option.bind _.EntryRoot
                    let isEntryRoot = match origin, checkedModules.Package with SourceFile path, Some package -> PackageModules.isEntryRoot package path | _ -> false
                    // A script's module passes them itself, if it has them all.
                    let isScript = match origin with InMemory | SourceFile _ -> checkedModules.Package |> Option.forall _.Script | StandardLibraryModule _ -> false
                    let partErrors =
                        match host with
                        | Some host when host.TakesParts && isScript && not testBuild ->
                            EntryRoots.problemsOfScript host (ModuleOrigins.originKey origin) items
                        | _ -> []
                    let partsPassed =
                        if not isScript then Attributes.FromRoot
                        elif partErrors.IsEmpty then Attributes.FromHere
                        else Attributes.Nowhere
                    Attributes.applyAttributes (if isEntryRoot then host |> Option.map EntryRoots.hostOfRoot else host) testBuild partsPassed desugaredAst
                    |> Result.map (fun (desugared, entries, components) ->
                        let entries = if isEntryRoot then entries |> List.map (fun entry -> { entry with Parts = entryRoot.Value.Attributes |> List.map (fun attribute -> { Attribute = attribute; Name = Attributes.partName attribute }) }) else entries
                        // A module's statements run as an entry point of their own (see `Scripts`), but in a test build,
                        // which runs its tests and nothing else.
                        let desugared, script =
                            match origin, entries with
                            | (SourceFile _ | InMemory), _ when testBuild ->
                                desugared |> List.filter (function Kind (Expr _) -> false | _ -> true), None
                            | (SourceFile _ | InMemory), _ when host.IsSome -> Scripts.asEntry host.Value (fun span -> (NyxCompiler.InferState.blockAround moduleBlocks span).IsSome) entries desugared
                            | _ -> desugared, None
                        let declared = Attributes.withMadeUpDeclared declared desugared
                        // Each module-level def that starts a task is a scope for its tasks (see `TaskScopes`).
                        let desugared, declared =
                            match origin with
                            | StandardLibraryModule _ -> desugared, declared
                            | SourceFile _
                            | InMemory -> TaskScopes.wrap declared (fun call -> script |> Option.exists (fun (entry, _) -> entry.Call |> List.contains call.Id)) desugared
                        // A string pattern is a custom pattern declared for it (see `StringPatterns`), whose types are
                        // named as any others are.
                        let desugared, templateErrors = StringPatterns.rewrite desugared
                        // Each default on a field of a type is a function declared for it (see `FieldDefaults`).
                        let desugared, defaultErrors = FieldDefaults.declare (normalizeSource source) declared desugared
                        let desugared, nameErrors = BuiltinTypeNames.replace declared desugared
                        let nameErrors = TypeNames.definitionErrors declared @ templateErrors @ defaultErrors @ nameErrors
                        let lowered = entries |> List.fold (fun acc entry -> Map.add entry.Attribute entry.Call acc) lowered
                        // The keywords it declares, read before `applyAttributes` takes a def's attribute away.
                        let ownKeywordKinds = Attributes.keywordKinds items
                        (ast, docComments), declared, moduleBlocks, desugared, (memberPlaces, delayCalls), lowered, entries, components, script, syntaxDiagnostics @ partErrors @ nameErrors, ownKeywordKinds)
                    |> Result.mapError (fun diagnostics -> Desugared, syntaxDiagnostics @ diagnostics))
        match resolved with
        | Result.Error failure -> Error failure
        | Result.Ok ((ast, docComments), declared, moduleBlocks, desugared, (memberPlaces, delayCalls), lowered, entries, components, script, nameErrors, ownKeywordKinds) ->
            let imports = importsOf moduleBlocks desugared
            // The defaults a def's lambda writes are its symbol's, and the lambda is checked without them (see `FieldDefaults`).
            let defaultTexts = FieldDefaults.defaultTexts (normalizeSource source) desugared
            let parameterDefaults = FieldDefaults.parameterDefaultsOf defaultTexts desugared
            let defaultSpans = FieldDefaults.defaultSpans desugared
            let desugared, lambdaDefaults = FieldDefaults.withoutLambdaDefaults desugared
            // A definition's symbol is its name's, so that it is the same symbol each time its module is checked. Two
            // files of one name that declare no module are the same module by name, as `a/util.nyx` and `b/util.nyx`
            // of a script, so such a file's path is part of what its symbols are known by too.
            let declaredModule = FileImports.declaredName moduleBlocks desugared
            let definitionNames = DefinitionNames.ofFile (packageNameOf checkedModules origin) origin declaredModule ast
            let undeclaredFile =
                match origin, declaredModule with
                | SourceFile path, None -> path
                | _ -> ""
            let symbolOf (kind: SymbolKind) (name: string) (place: int) =
                Definition { Kind = kind; Name = DefinitionNames.nameOf definitionNames name; File = undeclaredFile; Place = place }
            let initial =
                { Env =
                    match origin with
                    | StandardLibraryModule _ -> Intrinsics.typeEnv
                    | SourceFile _
                    | InMemory -> TypeEnv.empty
                  State =
                    { NyxCompiler.Infer.emptyState with
                        Declared = declared
                        DeclaredParameterDefaults = parameterDefaults
                        DeclaredKeepDimension = set components.KeepDimension
                        DefaultTexts = defaultTexts
                        SourceText = normalizeSource source
                        LambdaDefaults = lambdaDefaults
                        ModuleBlocks = moduleBlocks
                        WorkflowMemberPlaces = memberPlaces
                        DelayCalls = delayCalls
                        Home = origin
                        TopLevelSymbols = Some symbolOf
                        ScriptEntry = script |> Option.map snd
                        StandardLibraryExports = CheckedLibrary.standardLibraryExportPaths
                        StandardLibraryImports = CheckedLibrary.standardLibraryImportPaths }
                  Errors = []
                  DeferredImportErrors = []
                  MergedInOrder = []
                  HostModules = Set.empty
                  PreludeTypeNames = Set.empty


                  ImportedContextTypes = Map.empty

                  ContextHomes = Map.empty
                  ProvidesContexts = providesContexts host hostModules
                  HostImport = host |> Option.map _.Import
                  CarriedAmbientMembers = []
                  UnqualifiedSources = Map.empty
                  ImportedFiles = Map.empty
                  ReExports = []
                  ShownNow =
                    fun shownOrigin ->
                        match checkedModules.TryGetChecked(originKey shownOrigin) with
                        | true, Ok shown -> Some (ModuleShows.ofChecked shown)
                        | _ -> None
                  Merged = Set.empty }
            // A re-export written in a block counts for the block's exports, not the file's (see `Visibility.blockExports`).
            let reExportItems =
                ModuleLinking.reExportsOf desugared |> List.filter (fun item -> (NyxCompiler.InferState.blockAround moduleBlocks item.Span).IsNone)
            let localScopes = SyntaxTree.blockStatementImports desugared |> List.map (fun (item, scope) -> item.Span, scope) |> Map.ofList
            Nanyx.Phases.nextStep "merging a module's imports"
            let merged =
                imports
                |> List.fold (fun (merged: MergedImports) item ->
                    match importModule item with
                    | Error diagnostics -> { merged with Errors = merged.Errors @ diagnostics }
                    | Ok (importOrigin, imported) ->
                        // A module whose errors are all deferred is imported, its errors with it, through this import.
                        let deferred =
                            imported.Errors @ imported.ImportedErrors |> List.map (fun diagnostic -> { diagnostic with Import = Some item.Span })
                        let merged = { merged with DeferredImportErrors = merged.DeferredImportErrors @ deferred }
                        let merged =
                            match localScopes |> Map.tryFind item.Span with
                            | Some scope -> mergeLocal preludeKey scope importOrigin item imported merged
                            | None -> mergeWritten preludeKey reExportItems importOrigin item imported merged
                        // The types the host's prelude brings in, `Clock` say, are the prelude's too, which an import
                        // of a type of the same name replaces (#3290).
                        if Some item = hostPrelude then
                            { merged with PreludeTypeNames = Set.union merged.PreludeTypeNames (Set.ofSeq merged.State.TypeDefs.Keys) }
                        else merged) initial
            // Then the definitions owned by the types the imports bring in, from their modules (see `OwnedDefinitions`).
            // The standard library imports what it uses itself.
            let merged =
                match origin with
                | StandardLibraryModule _ -> merged
                | SourceFile _
                | InMemory when not merged.Errors.IsEmpty -> merged
                | SourceFile _
                | InMemory ->
                    OwnedDefinitions.owners originKey (merged.Merged.Add key) merged.Env merged.State
                    |> List.filter (fun owner -> not (visited.Contains (originKey owner)))
                    |> List.fold (fun (merged: MergedImports) owner ->
                        let readSource () =
                            match owner with
                            | StandardLibraryModule name -> StandardLibrary.tryLoadSource name |> Option.defaultValue ""
                            | SourceFile path -> checkedModules.ReadFile path
                            | InMemory -> ""
                        match typecheckImport checkedModules owner readSource (visited.Add key) with
                        | Ok ownerModule when ownerModule.Undeferred.IsEmpty ->
                            match OwnedDefinitions.selection owner ownerModule.Typed.TypeDefs merged.Env merged.State ownerModule.Exports.Keys with
                            | [] -> merged
                            | names ->
                                let source =
                                    match owner with
                                    | StandardLibraryModule name -> ModuleImport (StandardLibrary.importPrefix + name)
                                    | SourceFile _
                                    | InMemory -> PathImport (originKey owner)
                                let item = { Source = source; Alias = None; Selection = Some (names |> List.map (fun name -> name, SourceSpan.none)); Span = SourceSpan.none }
                                mergeWritten preludeKey [] owner item ownerModule merged
                        | _ -> merged) merged
            let merged = { merged with Errors = merged.Errors @ ModuleLinking.reExportClashes desugared merged.ReExports }
            // A context the imported definitions' types name that the module gives the name of to another context, one
            // of its own or one it imports, is renamed in them: the host's `Clock` beside the module's own (#3415).
            let merged =
                let own =
                    SyntaxTree.typeDefinitions desugared
                    |> List.choose (function TypeDef(name, _, _, _) when not (name.Contains '.') -> Some name | _ -> None)
                    |> Set.ofList
                let env, state, importedContextTypes =
                    ShadowedContexts.ofImports merged.ContextHomes origin own merged.Env merged.State merged.ImportedContextTypes
                { merged with Env = env; State = state; ImportedContextTypes = importedContextTypes }
            let env = merged.Env
            // A name two imports bring in is an error only where it is used, and only if nothing nearer binds it.
            let ambiguousImports =
                merged.UnqualifiedSources
                |> Map.toSeq
                |> Seq.choose (fun (name, sources) ->
                    match sources, TypeEnv.tryFind name env |> Option.bind (fun scheme -> scheme.Symbol) with
                    | _ :: _ :: _, Some symbol -> Some (name, (symbol, sources |> List.map (fun (_, moduleName) -> $"{moduleName}.{name}")))
                    | _ -> None)
                |> Map.ofSeq
            let state =
                { merged.State with
                    AmbiguousImports = ambiguousImports
                    PreludeContexts = OperatorContexts.inModule (key = preludeKey) desugared merged.State.PreludeContexts
                    EntryRuns =
                        match TypeEnv.tryFind $"{Hosts.importAlias}.{Hosts.runFunction}" env with
                        | Some run -> entries |> List.map (fun entry -> entry.Name, run) |> Map.ofList
                        | None -> Map.empty }
            if not merged.Errors.IsEmpty then
                // A module imported along several paths fails each importer with the same diagnostics, each through
                // the first import that brings it in.
                Error (Typed, List.distinctBy Diagnostics.inItsModule merged.Errors)
            else
                // An export that requires contexts runs under the host's `provide`: under a host whose root has none, it
                // can't, and its def that calls `provide` is left out (see `Attributes.applyAttributes`).
                let desugared, provided, unprovidedErrors =
                    match components.Provided, host with
                    | _ :: _, Some host when (TypeEnv.tryFind $"{Hosts.importAlias}.{Hosts.provideFunction}" env).IsNone ->
                        let wrappers = components.Provided |> List.map (_.Name >> Hosts.providedExportName) |> Set.ofList
                        let kept = desugared |> List.filter (function Kind (Def (ValueDef(_, name, _, _))) -> not (wrappers.Contains name) | _ -> true)
                        kept, [], components.Provided |> List.map (Hosts.unprovidedExport host)
                    | provided, _ -> desugared, provided, []
                // A capitalised tag is a custom pattern's, and a match on one runs the pattern (see `CustomPatterns`).
                let patternScope = CustomPatterns.scopeOf env ambiguousImports state.ModuleBlocks desugared
                let desugared, rewriteErrors = CustomPatterns.rewrite (normalizeSource source) patternScope desugared
                let patternErrors = CustomPatterns.check patternScope desugared @ rewriteErrors
                // A parameter that takes a type is written as one of type `Type(a)` (see `TypeArguments`), and a
                // context's associated types as its last parameters (see `AssociatedTypes`).
                // A signature that names a dimension is read with the storages it leaves out, each of which requires `Num`
                // (see `DimensionSignatures`).
                let desugared, signatureErrors = DimensionSignatures.ofModule state.TypeDefs desugared
                // A signature that names a bounded type requires its bound, and a type that holds one has it (see
                // `BoundSignatures`).
                let desugared = BoundSignatures.ofModule state.TypeDefs desugared
                let desugared, typeArgumentErrors = TypeArguments.rewrite desugared
                let desugared, associatedErrors = AssociatedTypes.rewrite state.TypeDefs desugared
                let associatedErrors = signatureErrors @ typeArgumentErrors @ associatedErrors
                Nanyx.Phases.nextStep "inferring types"
                let types, items, (state: NyxCompiler.Infer.InferState), inferErrors = NyxCompiler.InferModule.inferModuleWithEnv env state desugared
                Nanyx.Phases.nextStep "solving the module's constraints"
                let subst, mismatches = Solving.solveLeavingUnknown state.Constraints |> fun (subst, mismatches) -> Unifier.keepWrittenNames (Seq.append types.Values (state.AssociatedVariables |> Seq.map TyVar)) subst, mismatches
                Nanyx.Phases.nextStep "checks after inference"
                // A `???` says what goes in its place (see `TypedHoles`), where it is reported and where a debug build defers it.
                let withHoleTypes =
                    TypedHoles.withExpectedTypes (Unifier.typeText state.TypeDefs) (TypedHoles.holes (TypedHoles.ofInferState state subst env) desugared)
                let state = { state with FailedExprs = state.FailedExprs |> List.map (fun (node, diagnostics) -> node, withHoleTypes diagnostics) }
                let inferErrors = withHoleTypes inferErrors
                // Every error in the module is reported: the items that failed to check, and each conflict among the
                // constraints of those that did, in the order they are in the source rather than the order solving
                // found them. The module is typed all the same, with what did check.
                // The module's own top-level defs.
                let ownTopLevel =
                    state.Scopes
                    |> Map.keys
                    |> Seq.map (fun id -> state.Symbols.[id])
                    |> Seq.filter (fun symbol -> symbol.Kind = TopLevelValue)
                    |> List.ofSeq
                let contextTypes = RequiredContexts.ofDefs state subst ownTopLevel
                // A mismatch where an entry point is passed to its host's `run` is the entry point not fitting the host.
                let entryExpected =
                    TypeEnv.tryFind $"{Hosts.importAlias}.{Hosts.runFunction}" env
                    |> Option.bind (fun scheme -> match Unifier.unalias scheme.Type with TyFunc(parameter, _, _) -> Some parameter | _ -> None)
                let entryFound (entry: EntryPoint) = types |> Map.tryFind entry.Name |> Option.map (Unifier.apply subst)
                let requiredBy (entry: EntryPoint) =
                    ownTopLevel
                    |> List.tryFind (fun symbol -> symbol.Name = entry.Name)
                    |> Option.bind (fun symbol -> contextTypes |> Map.tryFind symbol.Id)
                    |> Option.defaultValue []
                let entryMismatch (entry: EntryPoint) = Hosts.entryMismatch entry (entryFound entry) (requiredBy entry) entryExpected
                // A mismatch where an export is passed to its host's `provide` is a context it requires that the host
                // doesn't provide.
                let exportMismatch (export: EntryPoint) =
                    let provides =
                        TypeEnv.tryFind $"{Hosts.importAlias}.{Hosts.provideFunction}" env
                        |> Option.bind (fun scheme -> match Unifier.unalias scheme.Type with TyFunc(parameter, _, _) -> Some parameter | _ -> None)
                    Hosts.exportMismatch export (requiredBy export) provides
                // As is a context missing where an export is called through `provide`, which is at the attribute.
                let inferErrors =
                    inferErrors
                    |> List.map (fun diagnostic ->
                        match provided |> List.tryFind (fun export -> diagnostic.Span = Some export.Argument) with
                        | Some export when diagnostic.Code = DiagnosticCodes.MissingContextMembers.Code || diagnostic.Code = DiagnosticCodes.UndeclaredContext.Code ->
                            exportMismatch export
                        | _ -> diagnostic)
                    // A missing `Num` where a def divides two values of a dimension says how to write it (see
                    // `DimensionDivisions`).
                    |> List.map (
                        DimensionDivisions.withoutNum
                            desugared
                            (normalizeSource source)
                            (fun node -> state.ExprTypes |> Map.tryFind node |> Option.map (Unifier.apply subst))
                            (Unifier.typeText state.TypeDefs)
                    )
                    |> List.distinct
                let dividedDimensions =
                    DimensionDivisions.diagnostic
                        state
                        desugared
                        (normalizeSource source)
                        (fun node -> state.ExprTypes |> Map.tryFind node |> Option.map (Unifier.apply subst))
                        (Unifier.typeText state.TypeDefs)
                // A field of an entry point that is a record is checked where it is written (see `EntryRecords`): one
                // that doesn't fit is reported there, and the entry point as a whole then isn't.
                let misfitEntries =
                    mismatches
                    |> List.choose (fun (_, span, _) -> state.EntryFields |> Map.tryFind span |> Option.map _.Entry)
                    |> Set.ofList
                let mismatches =
                    mismatches
                    |> List.filter (fun (_, span, _) ->
                        not (entries |> List.exists (fun entry -> entry.Argument = span && misfitEntries.Contains entry.Name)))
                let mismatchErrors =
                    mismatches
                    // A mismatch of a call's arguments is reported at the one that doesn't fit (see `ArgumentSpans`).
                    |> List.map (fun (text, span, kind) ->
                        let annotation = InferState.annotationsAt span state
                        match state.ArgumentSpans |> Map.tryFind span with
                        | Some reported ->
                            let notes = state.ArgumentNotes |> Map.tryFind reported.Value |> Option.defaultValue []
                            (if reported.Value = span then text else text >> MismatchPaths.atArgument), reported.Value, kind, annotation @ notes
                        | None -> text, span, kind, annotation)
                    // So is a mismatch of a construct's branches, at the one that doesn't fit, with the branches before it
                    // as related locations (see `BranchSpans`).
                    // A mismatch against a type written for it points back at where it is written (see `AnnotationSpans`).
                    |> List.map (fun (text, span, kind, annotation) ->
                        let written = annotation |> List.map (fun (at, label) -> at, (fun _ -> label) : SourceSpan * MismatchText)
                        match state.BranchSpans |> Map.tryFind span |> Option.bind _.Value with
                        | Some (branch, said, related) -> Option.defaultValue text said, branch, kind, related @ written
                        | None -> text, span, kind, written)
                    |> List.sortBy (fun (_, span, _, _) -> span.Start)
                    |> List.map (fun (text, span, kind, related) ->
                        let withRelated (diagnostic: Diagnostic) =
                            related |> List.fold (fun diagnostic (at, label) -> Diagnostics.withRelated at (Unifier.messageText state.TypeDefs label) diagnostic) diagnostic
                        withRelated <|
                        let message = Unifier.messageText state.TypeDefs text |> CharLiterals.withHint kind
                        match entries |> List.tryFind (fun entry -> entry.Argument = span), provided |> List.tryFind (fun export -> export.Argument = span) with
                        // A keyword's call that calls a local in the keyword's def's place says so (see `HiddenKeywords`).
                        | _ when state.HiddenKeywords.ContainsKey span ->
                            HiddenKeywords.diagnostic (Unifier.apply subst >> Unifier.typeText state.TypeDefs) state.HiddenKeywords.[span]
                        | Some entry, _ -> entryMismatch entry
                        | None, Some export -> exportMismatch export
                        // A field of a record entry point that is no literal doesn't fit its host: a literal's mismatch is
                        // reported as any literal's is.
                        | None, None when (state.EntryFields |> Map.tryFind span |> Option.exists (fun field -> not field.IsLiteral)) ->
                            let field = state.EntryFields.[span]
                            match entries |> List.tryFind (fun entry -> entry.Name = field.Entry) with
                            | Some entry ->
                                // A variable of the host's type that only this field would have settled is shown as one.
                                let settled = subst |> Map.filter (fun _ ty -> not (Unifier.isError ty))
                                Hosts.fieldMismatch entry span field.Field (EntryRecords.conflicts (Unifier.apply subst) span state) (Unifier.apply subst field.Found) (Unifier.apply settled field.Expected)
                            | None -> Diagnostics.at (MemoryCells.mismatchCode state span) span message
                        // Two dimensions given to a def that divides them with its parameters' types unwritten say how
                        // to write them (see `DimensionDivisions`).
                        | None, None when (dividedDimensions span).IsSome -> (dividedDimensions span).Value
                        | None, None ->
                            let measured found = MeasuredMismatches.diagnose state desugared (SourceSpan.textIn (normalizeSource source)) (Unifier.apply subst >> Unifier.typeText state.TypeDefs) span found message
                            match kind with
                            // Outside a nominal type's home module, a value of its shape is no value of it: the error says
                            // why, and how to make one.
                            | NominalShape(nominal, _, shape, given, path) when MeasuredMismatches.isDimension state nominal -> measured (path, given, TyMeasure(Dimension.ofBase nominal, shape))
                            | NominalShape(nominal, isPrivate, shape, _, _) when not (Visibility.inNominalHome state nominal span) ->
                                let names = (Map.toList env.Names) @ (types |> Map.toList |> List.map (fun (name, ty) -> name, TypeEnv.mono (Unifier.apply subst ty)))
                                ProtectedShapes.shapeError state names (normalizeSource source) desugared nominal isPrivate shape span
                            // So does a value of another type, which no value written here could be, in a second line.
                            | NominalExpected(nominal, isPrivate, given) when not (Visibility.inNominalHome state nominal span) ->
                                let names = (Map.toList env.Names) @ (types |> Map.toList |> List.map (fun (name, ty) -> name, TypeEnv.mono (Unifier.apply subst ty)))
                                let note =
                                    match given with
                                    | Seqs.IntervalType when nominal = Seqs.nominal -> Seqs.intervalForSequence
                                    | _ -> ProtectedShapes.homeNote state names nominal isPrivate
                                { Diagnostics.at (MemoryCells.mismatchCode state span) span message with Suggestions = [ note ] }
                            | ContextsNotAllowed -> Diagnostics.at DiagnosticCodes.ContextsNotAllowed span message
                            | MisspelledField(onlyLeft, rightRecord, onlyRight, leftRecord) -> MisspelledFields.diagnose state desugared span (onlyLeft, rightRecord, onlyRight, leftRecord) |> Option.defaultWith (fun () -> Diagnostics.at (MemoryCells.mismatchCode state span) span message)
                            | FieldsDiffer(onlyLeft, onlyRight) ->
                                MisspelledFields.callFieldsDiffer state desugared span (onlyLeft, onlyRight)
                                |> Option.defaultWith (fun () -> Diagnostics.at (MemoryCells.mismatchCode state span) (MisspelledFields.writtenField state desugared span (onlyLeft, onlyRight)) message)
                            | SharedVariable(firstAt, first, second, named) -> MisspelledFields.sharedVariable state desugared span (firstAt, first, second, named) (Unifier.messageText state.TypeDefs) message
                            | MeasureMismatch(path, given, expected) -> measured (path, given, expected)
                            | TypesDiffer | NominalExpected _ | CharAndString | NominalShape _ -> Diagnostics.at (MemoryCells.mismatchCode state span) span message)
                    |> List.distinct
                // What each call requires of the def it calls, by the call's node: `HostRuntime`, which has no members,
                // is found by it.
                // A function that is not a lambda, as a foreign function is, has the contexts it requires in its type.
                let calleeContexts (call: NodeId) =
                    let ofDef =
                        match state.References |> Map.tryFind call with
                        | Some symbol ->
                            match merged.ImportedContextTypes |> Map.tryFind symbol, contextTypes |> Map.tryFind symbol with
                            | Some (_, contexts), _
                            | None, Some contexts -> contexts
                            | None, None -> []
                        | None -> []
                    let ofType =
                        match state.CalleeTypes |> Map.tryFind call |> Option.map (Unifier.apply subst >> Unifier.unalias) with
                        | Some (TyFunc(_, _, contexts)) -> contexts
                        | _ -> []
                    ofDef @ ofType
                // A task holds nothing of a `memory` block (see `TaskCaptures`).
                let taskErrors =
                    TaskCaptures.captureErrors state.TaskWork (Unifier.apply subst) desugared
                    @ TaskCaptures.escapeErrors
                        (fun name ->
                            match types |> Map.tryFind name |> Option.map (Unifier.apply subst >> Unifier.unalias) with
                            | Some (TyFunc(_, result, _)) -> Some result
                            | _ -> None)
                        desugared
                    @ TaskCaptures.unscopedErrors
                        (fun name -> types |> Map.tryFind name |> Option.map (Unifier.apply subst))
                        (fun call -> state.CalleeTypes |> Map.tryFind call |> Option.map (Unifier.apply subst))
                        desugared
                let runtimeErrors =
                    Hosts.runtimeErrors isHost origin (entries @ provided @ (script |> Option.map fst |> Option.toList)) (provided |> List.map (_.Name >> Hosts.providedExportName) |> Set.ofList) state.Symbols contextTypes state.ContextProviders calleeContexts desugared
                // Each spec written in a hole that its value's type rejects (see `FormatSpecChecks`).
                let formatSpecErrors =
                    FormatSpecChecks.errors state.TypeDefs (Units.seenOf state >> List.map _.Name) (fun node -> state.ExprTypes |> Map.tryFind node |> Option.map (Unifier.apply subst)) desugared
                // What the module exports whose type names a nominal type or context it keeps to itself.
                let exposedErrors =
                    ExposedTypes.errors origin (fun name -> types |> Map.tryFind name |> Option.map (Unifier.apply subst)) desugared
                // A script whose statements need `HostRuntime` is told so where they need it, one whose statements use
                // what escaped a scoped call is told of the escape (NYX0233), and one that calls a def that starts a task
                // it can't keep is told where (see `TaskCaptures`): that its entry point, which has no span, then doesn't
                // fit the host's `run` says nothing more.
                let mismatchErrors =
                    match script with
                    | Some _ when not runtimeErrors.IsEmpty || not state.EscapedContexts.IsEmpty || not taskErrors.IsEmpty ->
                        mismatchErrors |> List.filter (fun diagnostic -> not (diagnostic.Code = DiagnosticCodes.ContextsNotAllowed.Code && diagnostic.Span.IsNone))
                    | _ -> mismatchErrors
                let mismatchErrors =
                    mismatchErrors |> Hosts.withUnprovidedAtCalls entries (fun entry -> Hosts.unprovidedAtCalls state entry (entryFound entry) (requiredBy entry) entryExpected)
                // A renamed context is named as a reader knows it (see `ShadowedContexts`).
                let mismatchErrors = mismatchErrors |> List.map ShadowedContexts.writtenIn
                // A literal field of a record entry point that doesn't fit says which field it is (see `EntryRecords`).
                let mismatchErrors =
                    mismatchErrors
                    |> List.map (fun diagnostic ->
                        // A diagnostic names its file as it is reported, which may not be as the field's span does: the
                        // module's fields are told apart by where they are in it.
                        let fieldAt (span: SourceSpan) =
                            state.EntryFields |> Map.tryPick (fun at field -> if at.Start = span.Start && at.End = span.End then Some field else None)
                        match diagnostic.Span |> Option.bind fieldAt with
                        | Some field when field.IsLiteral && diagnostic.Code <> DiagnosticCodes.EntryDoesNotFitHost.Code ->
                            Diagnostics.inField field.Field $"of the entry point '{field.Entry}'" diagnostic
                        | _ -> diagnostic)
                // What the file gives from its own blocks by re-exporting them, and what those blocks re-export of other
                // files' modules, which is a re-export of each of those that selects what the block gives of it.
                let blockReExports = ModuleLinking.blockReExports state desugared
                let blockModuleReExports =
                    blockReExports
                    |> List.collect (fun (blockImport, own) ->
                        let ownNames = own |> List.map fst |> Set.ofList
                        let given = blockImport.Names.Keys |> Seq.filter (ownNames.Contains >> not) |> Set.ofSeq
                        Visibility.moduleReExportsIn moduleBlocks desugared blockImport
                        |> List.choose (fun reExported ->
                            match importModule reExported with
                            | Ok (reExportedOrigin, imported) ->
                                let reExport = { Origin = reExportedOrigin; Item = reExported; Module = imported }
                                match (ModuleLinking.reExportSources reExport).Keys |> Seq.filter given.Contains |> List.ofSeq with
                                | [] -> None
                                | names ->
                                    let selection = names |> List.map (fun name -> name, blockImport.Import.Span)
                                    Some { reExport with Item = { reExported with Selection = Some selection; Span = blockImport.Import.Span } }
                            | Error _ -> None))
                let blockReExportErrors =
                    ModuleLinking.blockReExportClashes desugared merged.ReExports (blockReExports |> List.map (fun (blockImport, own) -> blockImport.Import, own))
                // A host's component root, checked in a component build, provides the contexts its core root does.
                let componentRootErrors =
                    match buildHost, hostModules, origin with
                    | Some buildHost, Some modules, SourceFile path when buildHost.IsComponent && (modules.Modules |> Map.tryFind buildHost.Module |> Option.exists (List.exists (PackageModules.samePath path))) ->
                        let coreRoot = ImportItem.synthetic (ModuleImport $"{buildHost.Package}/{buildHost.Component.Value.CoreRoot}") None
                        let ownRun = ownTopLevel |> List.tryFind (fun symbol -> symbol.Name = Hosts.runFunction)
                        match importModule coreRoot, ownRun, types |> Map.tryFind Hosts.runFunction with
                        | Ok(_, core), Some run, Some runType ->
                            match core.Exports |> Map.tryFind Hosts.runFunction |> Option.bind (fun symbol -> core.RawSymbolTypes |> Map.tryFind symbol.Id) with
                            | Some coreRun -> Hosts.componentRootErrors buildHost run.Declaration (Unifier.apply subst runType) (Unifier.apply core.Subst coreRun)
                            | None -> []
                        | _ -> []
                    | _ -> []
                // A def marked `@component` has a type that can cross a component's boundary.
                // One that requires contexts is run under the host's (see `provided`), so they don't cross it.
                let runUnderHost = components.Provided |> List.map _.Name |> Set.ofList
                let componentErrors =
                    ComponentInterface.errors
                        (fun name ->
                            types |> Map.tryFind name |> Option.map (Unifier.apply subst)
                            |> Option.map (if runUnderHost.Contains name then ComponentInterface.withoutContexts else id))
                        (fun name -> not (runUnderHost.Contains name) && state.ContextRequirements |> Map.tryFind name |> Option.exists (List.isEmpty >> not))
                        desugared
                        components.Exports
                        components.Imports
                    @ unprovidedErrors
                // A test is a test's type, needs only the contexts the test host provides, and only a test refers to it.
                let testErrors =
                    TestChecks.errors
                        components.Tests
                        (fun name -> types |> Map.tryFind name |> Option.map (Unifier.apply subst))
                        (fun name ->
                            ownTopLevel
                            |> List.tryFind (fun symbol -> symbol.Name = name)
                            |> Option.bind (fun symbol -> contextTypes |> Map.tryFind symbol.Id)
                            |> Option.defaultValue [])
                        (ContextNeeds.ofMissing state)
                        state.References
                        state.Symbols
                        desugared
                let moduleDiagnostics = testErrors @ componentRootErrors @ componentErrors @ Hosts.reservedExternErrors isHost origin desugared @ blockReExportErrors @ nameErrors @ patternErrors @ associatedErrors @ CustomPatterns.withoutUnknownNoMatch patternErrors (FieldDefaults.contextErrors defaultSpans (Hosts.withoutUnsettledTyped mismatchErrors inferErrors)) @ mismatchErrors @ runtimeErrors @ formatSpecErrors @ exposedErrors @ taskErrors @ (if key = preludeKey then OperatorContexts.ambiguityErrors state else [])
                let moduleDiagnostics = moduleDiagnostics |> List.map ShadowedContexts.writtenIn |> FieldDefaults.withFillFixes (normalizeSource source) state.MissingFields
                // A warning doesn't stop the module running or being imported (see `CheckedModule.Warnings`).
                let moduleErrors, moduleWarnings = moduleDiagnostics |> List.partition Diagnostics.isError
                // A message the program writes names a file as a crash's place does: from the package's root, or by its
                // name alone in a script (see `PackageModules.shownFile`).
                let sourceRoot = checkedModules.Package |> Option.map _.Root
                // Each error that can be is compiled to a trap where it was found, for a debug build to run.
                let defer =
                    if moduleErrors.IsEmpty then fun expr -> expr, []
                    else DeferredErrors.deferErrors (DeferredErrors.sitesOf state mismatchErrors sourceRoot)
                let resolvedTypes, resolvedTypeDefs, resolvedItems = resolveTypes subst types state.ContextRequirements state.TypeDefs items
                let own, placed = moduleFromTypedItems defer (StructuralInstances.callTargets state) state.OperatorCalls state.OperatorInstances state.ReadAs state.Collected state.OptionalArguments state.FilledDefaults state.FilledArguments state.BuiltInProperties state.WorkflowBlocks resolvedItems
                // A name the module defines itself is its own, whatever an import writes under that name.
                let state =
                    let defined = own |> List.choose (function Kind (Def (ValueDef(_, name, _, _))) when state.ImportedNamesAsWritten.ContainsKey name -> Some name | _ -> None)
                    if defined.IsEmpty then state else { state with ImportedNamesAsWritten = defined |> List.fold (fun names name -> names |> Map.remove name) state.ImportedNamesAsWritten }
                Nanyx.Phases.nextStep "writing out the checked module"
                let own = own |> ModuleLinking.writeBlockAliases state |> ModuleLinking.writeMemberAliases state |> ModuleLinking.writeAttachedNames state |> ModuleLinking.writeMemberCallInstances state |> writeCells state |> writeContextNames state |> nameIgnoredParameters state.ExprTypes subst
                // Each `assert` is written out with its message's source text and values (see `Asserts`). A name with no
                // type, as `list` in `list.length` is, names no value (#3845, #4019).
                let hasNoValue (node: NodeId) =
                    match state.ExprTypes |> Map.tryFind node |> Option.map (Unifier.apply subst >> Unifier.unalias) with
                    | Some (TyFunc _)
                    | None -> true
                    | _ -> false
                let own = Asserts.writeOut (normalizeSource source) sourceRoot state hasNoValue own
                // A script's entry point is a def of its own, with the values that need a context in it (see `Scripts`),
                // which the call of the host's `run` names: typed as the entry point's lambda is.
                let own, resolvedTypes, state =
                    match script with
                    | Some (entry, lambda) ->
                        let entryTy =
                            state.ExprTypes |> Map.tryFind lambda |> Option.map (Unifier.apply subst) |> Option.defaultValue Unifier.errorType
                            |> Scripts.withAmbientContextsOnly (Contexts.ambientContexts state)
                        let own, named = Scripts.asDefinition entry state.ScriptEntryValues entryTy own
                        own, resolvedTypes |> Map.add Scripts.definitionName entryTy, { state with ExprTypes = state.ExprTypes |> Map.add named entryTy }
                    | None -> own, resolvedTypes, state

                // An error is deferred when the diagnostic itself was placed, its place included.
                let placed = Set.ofList placed
                let undeferred = moduleErrors |> List.filter (placed.Contains >> not)
                let exported = SyntaxTree.exportedValueNames own
                // The parts of the program the module defines, by the names the build's root imports them by.
                let withParts (found: string -> 'a option) (byName: Map<string, 'a>) : Map<string, 'a> =
                    components.Parts |> List.fold (fun acc (name, part) -> found part |> Option.fold (fun acc value -> acc |> Map.add name value) acc) byName
                // The module's name, which its component exports' interface and its tests are named by: the name its file
                // declares, or else its file's, or `main` when it has none.
                let moduleName =
                    FileImports.declaredName moduleBlocks desugared
                    |> Option.orElse (Some (System.IO.Path.GetFileNameWithoutExtension(checkedModules.FileName origin)))
                    |> Option.filter (fun name -> ComponentInterface.witName name <> "")
                    |> Option.defaultValue "main"
                // A definition of the module's own named like one of the library's inlined into it is named after the
                // module in the backend, so that the library's code, and the host's, keep calling the library's (#3221).
                // The standard library's modules share one set of names, so one of theirs wins over an import's instead.
                let checkedAt (imported: string) =
                    match checkedModules.TryGetChecked imported with
                    | true, Ok checkedModule -> Some checkedModule
                    | _ -> None
                // A program is its root's: a module checked for an import gathers none, and holds what is its own. Nor
                // does a file of a package that is the root of no program: one with no entry point, that isn't the
                // root the build makes up.
                let asImport =
                    match checkedFor with
                    | ForImport -> true
                    | ForKeptRoot -> true
                    | ForProgram -> false
                    | ForPackageFile ->
                        let isBuildRoot =
                            match origin, checkedModules.Package with
                            | SourceFile path, Some package ->
                                PackageModules.isEntryRoot package path || package.TestRoot |> Option.exists (PackageModules.samePath path)
                            | _ -> false
                        entries.IsEmpty && script.IsNone && not isBuildRoot
                // The module as it is checked: what is its own, and with `asProgram` the program gathered onto it from the
                // modules `checkedAt` gives, which is all of this that reads another module's check and not what it shows.
                let written (asProgram: bool) (checkedAt: string -> CheckedModule option) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
                    let asImport = not asProgram
                    let reachedModules = ProgramGathering.modules checkedAt key merged.MergedInOrder
                    let programModules = if asImport then [] else reachedModules
                    let gathered = if asImport then [] else ProgramGathering.items programModules
                    let gatheredInstances = ProgramGathering.byNode ModuleLinking.ownProgramInstances programModules
                    let gatheredTypes = ProgramGathering.byName ModuleLinking.ownProgramTypes programModules
                    // Its tests and what its component exports are the root's own first, then each module's before those of
                    // the modules it imports.
                    let fromTheRoot = if asImport then [] else ProgramGathering.modulesFromTheRoot checkedAt key merged.MergedInOrder
                    let gatheredComponentExports = fromTheRoot |> List.collect ModuleLinking.ownProgramComponentExports
                    let libraryNames (name: string) = reachedModules |> List.exists (fun reached -> (ModuleLinking.ownProgramNames reached).Contains name)
                    let ownRenames =
                        match origin with
                        | StandardLibraryModule _ -> Map.empty
                        | SourceFile _
                        | InMemory -> ModuleLinking.ownRenames moduleName state.TypeDefs.ContainsKey libraryNames own
                    let backendOwn = ModuleLinking.renameOwn state ownRenames own
                    // In a module of the standard library, its own definitions win over imported ones of the same name, a
                    // script's values that run in its entry point among them; anywhere else, only those attached to a type,
                    // which keep their names (see `ModuleLinking.ownRenames`).
                    let ownNames =
                        let written =
                            exported
                            |> Set.union (own |> List.choose (function Kind (Def (ValueDef(false, name, _, _))) -> Some name | _ -> None) |> Set.ofList)
                        match origin with
                        | StandardLibraryModule _ -> written |> Set.union state.ScriptEntryValues
                        | SourceFile _
                        | InMemory -> written |> Set.filter (ModuleLinking.isAttachedName state.TypeDefs.ContainsKey)
                    // An instance the checker built names its definitions as the module writes them: an imported one by the
                    // name it is inlined under.
                    let inlinedName (name: string) = state.ImportedNamesAsWritten |> Map.tryFind name |> Option.defaultValue name
                    let asInlined (instances: Map<NodeId, ContextInstance option list>) =
                        if state.ImportedNamesAsWritten.IsEmpty then instances else ModuleLinking.renameInstances inlinedName instances
                    let instances = asInlined state.ContextInstances |> ImportMerging.addEntries gatheredInstances
                    // A program with measured values keeps the prelude's functions `dbg` writes one with, and the `toString`
                    // attached to each dimension, which it writes a value of that dimension with. A module checked for an import
                    // keeps none, so that what a program inlines from it is as it was (see `MeasuredText.holdMeasured`).
                    let measured = if not asImport && (ProgramGathering.holdsMeasured checkedAt programModules || MeasuredText.holdMeasured subst state.ExprTypes.Values) then MeasuredText.printerFunctions @ List.map snd (MeasuredText.attachedPrinters gatheredTypes) else []

                    // What each gathered definition reaches is its module's to say, kept with the module's check.
                    let reaches =
                        let homes = System.Collections.Generic.Dictionary<Expression, CheckedModule>(HashIdentity.Reference)
                        for reached in programModules do
                            for item in ModuleLinking.ownProgramItems reached do
                                match item with
                                | Kind (Def (ValueDef(_, _, _, value))) -> homes[value] <- reached
                                | _ -> ()
                        fun (value: Expression) ->
                            match homes.TryGetValue value with
                            | true, home -> Some (ModuleLinking.ownProgramReaches home value)
                            | false, _ -> None
                    let inlined =
                        gathered
                        |> List.filter (function
                            | Kind (Def (ValueDef(_, name, _, _))) -> not (ownNames.Contains name)
                            | _ -> true)
                        |> ModuleLinking.distinctDefinitions
                        |> ModuleLinking.reachedItems instances reaches backendOwn (gatheredComponentExports |> List.map _.Definition) measured
                    // The names the imports and the prelude bring in, as written (`foo`, or `m.foo` under an
                    // alias), each meaning the definition the environment settled on (an explicit import's over
                    // the prelude's), less the names the module declares at the top level itself.
                    let declaredHere = ownTopLevel |> List.map (fun symbol -> symbol.Name) |> Set.ofList
                    let imported =
                        env.Names
                        |> Map.toList
                        |> List.choose (fun (name, scheme) ->
                            match scheme.Symbol with
                            | Some id when state.Symbols.ContainsKey id && not (declaredHere.Contains name) -> Some (name, id, scheme.Type)
                            | _ -> None)
                    // Only the undotted ones are in scope as names: a dotted one is reached through its prefix.
                    let scopes =
                        imported
                        |> List.filter (fun (name, _, _) -> not (name.Contains '.'))
                        |> List.fold (fun acc (_, id, _) -> acc |> Map.add id (Scope.wholeModule (checkedModules.FileName origin))) state.Scopes
                    // A def a `module name =` block does not export can only be named inside the block.
                    let keptToItsBlock (symbol: Symbol) =
                        not symbol.IsExported
                        && state.ModuleBlocks |> List.exists (fun (_, block) -> SourceSpan.contains block symbol.Declaration)
                    let moduleNames =
                        ownTopLevel
                        |> List.filter (keptToItsBlock >> not)
                        |> List.fold (fun acc symbol -> acc |> Map.add symbol.Name symbol.Id) (imported |> List.map (fun (name, id, _) -> name, id) |> Map.ofList)
                    // What the module says of its own nodes, which a program that reaches it gathers.
                    let ownInstances = asInlined (ContextInstances.settledVariableInstances state subst)
                    let ownUseContexts = ContextInstances.settledUseContexts state subst
                    let ownAssociatedArguments = state.AssociatedArguments |> Map.map (fun _ named -> named |> Map.map (fun _ ty -> Unifier.apply subst ty))
                    // What the compiler's own import of the host first brought in is written under the alias it gave it.
                    let gatheredWrittenNames =
                        let hostModules = merged.HostModules |> Seq.choose checkedAt |> List.ofSeq
                        programModules
                        |> List.fold (fun names reached ->
                            let alias = if hostModules |> List.exists (fun host -> obj.ReferenceEquals(host, reached)) then Some Hosts.importAlias else None
                            ModuleLinking.ownProgramWrittenNames alias reached |> Map.fold (fun names inlined written -> names |> Map.add inlined written) names) Map.empty
                    let ownComponentExports: ComponentExport list =
                        let calledThroughProvide = provided |> List.map _.Name |> Set.ofList
                        components.Exports
                        |> List.map (fun (name, _) ->
                            { Module = moduleName
                              Name = name
                              Definition =
                                if calledThroughProvide.Contains name then Hosts.providedExportName name
                                else ownRenames |> Map.tryFind name |> Option.defaultValue name
                              Waits =
                                calledThroughProvide.Contains name
                                && ownTopLevel
                                   |> List.tryFind (fun symbol -> symbol.Name = name)
                                   |> Option.bind (fun symbol -> contextTypes |> Map.tryFind symbol.Id)
                                   |> Option.exists ComponentInterface.requiresAsync })
                    let ownTests: Test list =
                        components.Tests
                        |> List.collect (fun test ->
                            let run row =
                                { Module = moduleName
                                  Name = test.Name
                                  Definition = ownRenames |> Map.tryFind test.Name |> Option.defaultValue test.Name
                                  Span = test.Span
                                  Io = test.Io
                                  Crashes = test.Crashes
                                  Row = row }
                            match test.Cases with
                            | None -> [ run None ]
                            | Some cases ->
                                cases.Rows |> List.mapi (fun index row -> run (Some { Number = index + 1; Values = TestCases.valuesOf (normalizeSource source) row })))
                    Ok { Typed =
                            { Module = inlined @ backendOwn
                              // The types of the imported definitions inlined for the backend, then the module's own, by the
                              // names the backend knows them by.
                              Types =
                                resolvedTypes
                                |> Map.fold
                                    (fun acc name ty -> acc |> Map.add (ownRenames |> Map.tryFind name |> Option.defaultValue name) ty)
                                    gatheredTypes
                              TypeDefs = withDocs origin docComments resolvedTypeDefs
                              Items = lazy resolvedItems
                              // Filled in for the root module only, by `compileChecked`.
                              ExprTypes = Map.empty
                              CalleeTypes = Map.empty
                              SymbolTypes = Map.empty
                              Symbols = state.Symbols
                              AnnotatedSymbols = state.AnnotatedSymbols
                              References = state.References
                              ImportReferences = state.ImportReferences
                              Scopes = scopes
                              ModuleNames = moduleNames
                              ImportedTypes = imported |> List.map (fun (_, id, ty) -> id, ty) |> Map.ofList
                              ParameterDefaults = state.ParameterDefaults
                              DefaultHints = state.DefaultHints
                              NamedLiterals = state.NamedLiterals
                              MissingFields = state.MissingFields
                              ContextInstances = gatheredInstances |> ImportMerging.addEntries ownInstances
                              ContextProviders = state.ContextProviders
                              UseContexts = ProgramGathering.byNode _.OwnUseContexts programModules |> ImportMerging.addEntries ownUseContexts
                              AssociatedArguments = ProgramGathering.byNode _.OwnAssociatedArguments programModules |> ImportMerging.addEntries ownAssociatedArguments
                              // Resolved for the root module only, by `compileChecked`.
                              InferredContextTypes = state.InferredContextTypes
                              ContextTypes = contextTypes
                              LocalContexts = state.LocalContextRequirements
                              ImportedContextTypes = merged.ImportedContextTypes
                              DeclaredContexts =
                                RequiredContexts.declared subst contextTypes ownTopLevel
                                |> List.fold (fun acc (name, contexts) -> acc |> Map.add (ownRenames |> Map.tryFind name |> Option.defaultValue name) contexts) (ProgramGathering.byName ModuleLinking.ownProgramContexts programModules)
                              AmbientContexts = Contexts.ambientContexts state |> Set.toList
                              AmbientMembers = ambientMembers state merged.CarriedAmbientMembers
                              Parts = components.Parts |> List.map snd
                              ComponentExports = ownComponentExports @ gatheredComponentExports |> List.distinctBy (fun export -> export.Module, export.Name)
                              Tests = ownTests @ (fromTheRoot |> List.collect ModuleLinking.ownProgramTests) |> List.distinctBy (fun test -> test.Module, test.Name, test.Row)
                              ImportedFiles = merged.ImportedFiles
                              // Filled in for the root module only, by `compileChecked`.
                              InlinedExprTypes = lazy Map.empty
                              InlinedCalleeTypes = lazy Map.empty
                              InlinedTypeDefs = lazy Map.empty
                              ScriptEntryValues = state.ScriptEntryValues
                              Units = state.Units
                              Declared = state.Declared
                              Docs =
                                lazy
                                    (let files = (checkedModules.FileName origin, docComments.Value) :: [ for file, docs in fragmentDocs -> file, docs.Value ]
                                     DocTables.ofModule files desugared state.Declared state.Symbols)
                              ParameterNames = lazy (ParameterNames.ofModule desugared state.Symbols)
                              WrittenNames =
                                own
                                |> List.fold (fun acc item ->
                                    match item.Kind with
                                    | Def (ValueDef(_, name, _, _)) ->
                                        let backend = ownRenames |> Map.tryFind name |> Option.defaultValue name
                                        let written = ModuleLinking.nameAsWritten (FileImports.declaredName moduleBlocks desugared) name
                                        if backend = written then acc else acc |> Map.add backend written
                                    | _ -> acc) gatheredWrittenNames
                              Root = None
                              Sources = if asImport then [] else ProgramGathering.sources checkedAt key merged.MergedInOrder }
                         Errors = moduleErrors
                         Undeferred = undeferred
                         ImportedErrors = merged.DeferredImportErrors |> List.distinctBy Diagnostics.inItsModule
                         Warnings = moduleWarnings
                         Own = own
                         Inlined = inlined
                         OwnRenames = ownRenames
                         Names = DefinitionNames.ofFile (packageNameOf checkedModules origin) origin (FileImports.declaredName moduleBlocks desugared) ast
                         Name = FileImports.declaredName moduleBlocks desugared
                         Imports = merged.MergedInOrder
                         InLibrary = (match origin with StandardLibraryModule _ -> true | SourceFile _ | InMemory -> false)
                         OwnInstances = ownInstances
                         OwnTests = ownTests
                         OwnComponentExports = ownComponentExports
                         OwnUseContexts = ownUseContexts
                         OwnAssociatedArguments = ownAssociatedArguments
                         Syntax = ast
                         Fragments = List.ofSeq fragments
                         IsProgram = not asImport
                         DocComments = docComments
                         Lowered = lowered
                         Subst = subst
                         RawExprTypes = state.ExprTypes
                         RedundantTypeNames = state.RedundantTypeNames
                         Collected = state.Collected |> Map.keys |> Set.ofSeq
                         RawCalleeTypes = state.CalleeTypes
                         RawSymbolTypes = state.SymbolTypes
                         // Only declarations the module made itself are in `DeclarationSymbols`.
                         Exports =
                            state.DeclarationSymbols
                            |> Map.values
                            |> Seq.map (fun id -> state.Symbols.[id])
                            |> Seq.filter (fun symbol -> symbol.Kind = TopLevelValue && symbol.IsExported)
                            |> Seq.map (fun symbol -> symbol.Name, symbol)
                            |> Map.ofSeq
                            |> withParts (fun name -> ownTopLevel |> List.tryFind (fun symbol -> symbol.Name = name))
                         ContextRequirements = state.ContextRequirements |> Map.filter (fun name _ -> exported.Contains name) |> withParts state.ContextRequirements.TryFind
                         ContextSignatures = state.ContextSignatures |> Map.filter (fun name _ -> exported.Contains name) |> withParts state.ContextSignatures.TryFind
                         CheckedRests = state.CheckedRests
                         ParameterTypes = state.ParameterTypes
                         ParameterDefaults = state.ParameterDefaults
                         KeepsDimension = state.KeepsDimension
                         AmbientContexts =
                            Contexts.ambientContexts state
                            |> Set.union state.CarriedAmbientContexts
                            |> Seq.choose (fun name -> state.TypeDefs |> Map.tryFind name |> Option.map (fun info -> name, info))
                            |> Map.ofSeq
                         ReExports = merged.ReExports @ blockModuleReExports
                         BlockReExports = (blockReExports |> List.collect snd) @ components.Parts
                         KeywordKinds =
                            merged.ReExports @ blockModuleReExports
                            |> List.fold (fun kinds reExported -> Attributes.withKeywordKinds reExported.Module.KeywordKinds kinds) Map.empty
                            |> Attributes.withKeywordKinds ownKeywordKinds }
                match checkedFor with
                | ForKeptRoot ->
                    // Its own check, which stands while what its imports show does, with the way to gather its program onto it.
                    let own = written false checkedAt
                    own |> Result.iter (fun checkedModule -> programsOf.AddOrUpdate(checkedModule, written true))
                    own
                | ForImport
                | ForProgram
                | ForPackageFile -> written (not asImport) checkedAt

    /// The module `item` imports into the module `origin` (whose `originKey` is `key`), checked, with where it is from;
    /// or why it cannot be imported. `hostModules` are the build's host package's modules, and `inHostPackage` says
    /// whether a file is of that package or one it depends on.
    and private checkImportItem (checkedModules: CheckedModules) (origin: ModuleOrigin) (key: string) (hostModules: PackageModules option) (inHostPackage: string -> bool) (visited: Set<string>) (item: ImportItem) : Result<ModuleOrigin * CheckedModule, Diagnostic list> =
        // An import of a module that is still being checked, because it imports this one, is a cycle.
        let checkImport (importOrigin: ModuleOrigin) (readSource: unit -> string) =
            let importKey = originKey importOrigin
            if importKey = key || visited.Contains importKey then
                Error [ Diagnostics.at DiagnosticCodes.ImportCycle item.Span $"'{importKey}' imports this module, directly or through others, so the imports make a cycle" |> Diagnostics.about importKey ]
            else
                // The imported module's errors name this import as the one that brings them in, in place
                // of the one in that module that brought them into it.
                let throughThis = List.map (fun (diagnostic: Diagnostic) -> { diagnostic with Import = Some item.Span })
                match typecheckImport checkedModules importOrigin readSource (visited.Add key) with
                // A module with an error that can't be deferred fails each importer with its errors. One whose errors
                // are all compiled to traps is imported, and its errors come with it (see `CheckedModule.ImportedErrors`).
                | Ok imported when not imported.Undeferred.IsEmpty -> Error (throughThis imported.Errors)
                | Error (_, diagnostics) -> Error (throughThis diagnostics)
                | Ok imported -> Ok (importOrigin, imported)
        // The import of the host is of its package's modules, and an import in a file of the host's package, or
        // of a package it depends on, is resolved in that package.
        let inHostPackage =
            match hostModules, item.Source, origin with
            | Some modules, ModuleImport name, _ when name.StartsWith(modules.Package + "/") -> Some (PackageModules.resolveWithin modules item name)
            | Some modules, ModuleImport _, SourceFile path when inHostPackage path && StandardLibrary.tryModuleName item = None ->
                Some (PackageModules.resolveImport (Some modules) path item)
            | _ -> None
        match StandardLibrary.tryModuleName item, inHostPackage with
        | None, Some resolved ->
            match resolved with
            | Error diag -> Error [ diag ]
            | Ok importPath -> checkImport (SourceFile importPath) (fun () -> checkedModules.ReadFile importPath)
        | Some moduleName, _ ->
            match StandardLibrary.tryLoadSource moduleName with
            | None ->
                let available = Diagnostics.listed (StandardLibrary.publicModuleNames |> List.map (fun name -> $"'{StandardLibrary.importPrefix}{name}'"))
                Error [ Diagnostics.at DiagnosticCodes.UnknownStandardLibraryModule item.Span $"The modules are {available}" |> Diagnostics.about $"{StandardLibrary.importPrefix}{moduleName}" ]
            // A module of the library that isn't public is imported only by the library's own modules; anything else
            // imports it through the public module that re-exports it.
            | Some _ when not (StandardLibrary.isImportable moduleName) && (match origin with StandardLibraryModule _ -> false | _ -> true) ->
                let instead =
                    match StandardLibrary.publicModuleOf moduleName with
                    | Some publicModule -> $"import it from '{StandardLibrary.importPrefix}{publicModule}', with `import {StandardLibrary.importPrefix}{publicModule}`"
                    | None -> "its public modules are " + Diagnostics.listed (StandardLibrary.publicModuleNames |> List.map (fun name -> $"'{StandardLibrary.importPrefix}{name}'"))
                Error [ Diagnostics.at DiagnosticCodes.ModuleNotPublic item.Span $"The module '{StandardLibrary.importPrefix}{moduleName}' is internal to the standard library: {instead}" |> Diagnostics.about $"{StandardLibrary.importPrefix}{moduleName}" ]
            | Some moduleSource ->
                match checkImport (StandardLibraryModule moduleName) (fun () -> moduleSource) with
                | Ok (_, imported) when imported.Name <> Some moduleName ->
                    let declared = imported.Name |> Option.defaultValue "(none)"
                    Error [ Diagnostics.at DiagnosticCodes.InvalidStandardLibraryModule item.Span $"It declares the module name '{declared}'" |> Diagnostics.about $"{StandardLibrary.importPrefix}{moduleName}" ]
                | checkedImport -> checkedImport
        | None, None ->
            match origin with
            | SourceFile fullPath ->
                match FileImports.missingAlias item, PackageModules.resolveImport checkedModules.Package fullPath item with
                | Some diag, _
                | None, Error diag -> Error [ diag ]
                | None, Ok importPath ->
                    match checkImport (SourceFile importPath) (fun () -> checkedModules.ReadFile importPath) with
                    | Ok (_, imported) as checkedImport ->
                        // A test build's root imports a script to run its tests, whose statements a test build leaves out,
                        // by its path, though it declares a module: a script has no package to find it by its name.
                        let isTestRoot = checkedModules.Package |> Option.bind _.TestRoot |> Option.exists (PackageModules.samePath fullPath)
                        let allowedInRoot (diag: Diagnostic) =
                            diag.Code = DiagnosticCodes.EntrypointImported.Code || diag.Code = DiagnosticCodes.NamedModuleImportedByPath.Code
                        match (let shown = ModuleShows.ofChecked imported in FileImports.importedFile item shown.Name shown.IsEntrypoint) |> List.filter (fun diag -> not (isTestRoot && allowedInRoot diag)) with
                        | [] -> checkedImport
                        | diags -> Error diags
                    | failed -> failed
            | StandardLibraryModule name ->
                Error [ Diagnostics.at DiagnosticCodes.InvalidStandardLibraryModule item.Span "It imports a module outside the standard library: import only other standard library modules" |> Diagnostics.about name ]
            | InMemory ->
                let shown =
                    match item.Source with
                    | PathImport path -> path
                    | ModuleImport name -> name
                let message =
                    match item.Source with
                    | ModuleImport name -> RenamedPackages.inImport name
                    | PathImport _ -> None
                    |> Option.defaultValue "Source that has no file can import only standard library modules"
                Error [ Diagnostics.at DiagnosticCodes.ImportNotFound item.Span message |> Diagnostics.about shown ]

    /// An imported module, checked the first time this compilation imports it; its source is only read then. A
    /// standard-library module is checked once per process (see `checkedStandardLibrary`), and a source file's module
    /// again only when a file its check read has changed (see `checkedSourceFiles`); the modules either imports come into
    /// this compilation with it. A module already checked is reported to the listener as reused.
    and private typecheckImport (checkedModules: CheckedModules) (origin: ModuleOrigin) (readSource: unit -> string) (visited: Set<string>) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        let key = originKey origin
        match checkedModules.TryGetChecked key with
        | true, checkedModule ->
            checkedModules.Listener.ModuleReused key
            checkedModule
        | false, _ ->
            let checkedModule =
                match origin with
                | StandardLibraryModule _ ->
                    let source = readSource ()
                    // The checked library has the module, unless its source has changed since (see `CheckedLibrary`): a
                    // module read from it is reused, as one this process checked already is.
                    let check _ =
                        match CheckedLibrary.tryFind key source with
                        | Some checkedModule ->
                            let read = lazy checkedModule
                            read.Force() |> ignore
                            read
                        | None ->
                            lazy
                                (let own = CheckedModules(None, None, checkedModules.Listener)
                                 let checkedModule = typecheckModuleAs ForImport own origin source visited
                                 checkedModule, own.Imported)
                    let checking = checkedStandardLibrary.GetOrAdd((key, source), check)
                    if checking.IsValueCreated then checkedModules.Listener.ModuleReused key
                    let checkedModule, imports = checking.Value
                    for importKey, imported in imports do
                        checkedModules.AddImported(importKey, imported)
                    checkedModule
                | SourceFile path when checkedModules.Edited.IsNone -> typecheckSourceFile checkedModules origin path visited
                | SourceFile _
                | InMemory -> typecheckModuleAs ForImport checkedModules origin (readSource ()) visited
            checkedModules.[key] <- checkedModule
            checkedModule

    /// The module of the source file at `path`, imported from `origin`: as this process last checked it, if every file
    /// that check read reads the same now; else, for a file of the build's host package or a package it depends on, as
    /// the checked library has it (see `CheckedLibrary`), under the same condition, which is how the writer checked it;
    /// and else checked again on its own, recording what it reads.
    and private typecheckSourceFile (checkedModules: CheckedModules) (origin: ModuleOrigin) (path: string) (visited: Set<string>) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        let key = originKey origin
        match fromCheckedPackage checkedModules key path visited with
        | Some checkedModule -> checkedModule
        | None -> typecheckSourceFileAgain checkedModules key path visited

    /// The module of the file at `path`, of a package in the package cache, as the package's checked file has it, written
    /// first if there is none (see `CheckedPackages`), with the package's other modules; none for a file of any other
    /// package, of the package this compilation writes the checked file of, or of one whose checked file can't be used
    /// in this compilation, because a module its checks imported is here as another checked file has it, or as this
    /// process checked it itself.
    and private fromCheckedPackage (checkedModules: CheckedModules) (key: string) (path: string) (visited: Set<string>) : Result<CheckedModule, CompilationPhase * Diagnostic list> option =
        let owner =
            [ checkedModules.Package; snd (buildHostOf checkedModules); testHostModulesOf checkedModules ]
            |> List.choose id
            |> List.tryPick (fun modules -> PackageModules.ownerOf modules path)
        // A test build checks an application's modules as a test build of it does, not as its checked file has them.
        let testedApplication = applicationOf checkedModules path |> Option.exists (fun application -> PackageModules.contains application path)
        match owner with
        | Some({ CheckedFile = Some file } as owner) when checkedModules.Writing <> Some file && not testedApplication ->
            let package =
                checkedPackages.GetOrAdd(file, fun file ->
                    lazy (CheckedPackages.tryRead file owner |> Option.orElseWith (fun () -> writeCheckedPackage checkedModules.Listener owner file)))
            match package.Value with
            | Some package when package.Checked.ContainsKey key && importsMatch checkedModules package visited ->
                checkedModules.Listener.ModuleReused key
                for KeyValue(other, result) in package.Checked do
                    if other <> key then checkedModules.AddImported(other, result)
                Some package.Checked[key].Value
            | _ -> None
        | _ -> None

    /// Whether the modules the checks of `package` imported are here as the checked files it was written against have
    /// them, each imported now if it isn't yet.
    and private importsMatch (checkedModules: CheckedModules) (package: CheckedPackage) (visited: Set<string>) : bool =
        package.File.Imports
        |> List.forall (fun (importKey, token) ->
            let imported =
                if importKey.StartsWith(StandardLibrary.importPrefix, StringComparison.Ordinal) then
                    let name = importKey.Substring StandardLibrary.importPrefix.Length
                    typecheckImport checkedModules (StandardLibraryModule name) (fun () -> StandardLibrary.tryLoadSource name |> Option.defaultValue "") visited
                else
                    typecheckImport checkedModules (SourceFile importKey) (fun () -> checkedModules.ReadFile importKey) visited
            match imported with
            | Ok checkedModule -> CheckedFileOrigins.tryFind checkedModule = Some token
            | Error _ -> false)

    /// Checks every module of `owner`, a package in the package cache, from its source, and writes them to its checked
    /// file, `file`; gives the file as a later compilation reads it, or none if the package has errors or the file can't
    /// be written (see `CheckedPackages.write`). The modules of other packages its modules import are read from their
    /// own checked files, written first if need be, so that this one can name them.
    and private writeCheckedPackage (listener: CompileListener) (owner: PackageModules) (file: string) : CheckedPackage option =
        let own = CheckedModules(Some owner, None, listener, SharedFiles.readText, Writing = Some file)
        let first = CheckedPackages.startIds ()
        let checkedFiles =
            [ for path in owner.Modules |> Map.values |> Seq.choose List.tryHead |> Seq.distinct ->
                  originKey (SourceFile path), typecheckImport own (SourceFile path) (fun () -> own.ReadFile path) Set.empty ]
        let last = CheckedPackages.lastId ()
        let ownKeys = checkedFiles |> List.map fst |> Set.ofList
        let imports =
            [ for importKey, imported in own.Imported do
                  if not (ownKeys.Contains importKey) then
                      importKey, (match imported.Value with Ok checkedModule -> CheckedFileOrigins.tryFind checkedModule | Error _ -> None) ]
        let clean = checkedFiles |> List.forall (fun (_, result) -> match result with Ok checkedModule -> checkedModule.Errors.IsEmpty | Error _ -> false)
        if clean && imports |> List.forall (snd >> Option.isSome) then
            CheckedPackages.write file owner (first, last) checkedFiles (imports |> List.map (fun (importKey, token) -> importKey, token.Value))
        else
            None

    /// The check of the module `key` as its file has it (see `CheckedModuleFiles`), if it stands: its own files, as
    /// `readOwn` reads them, read as they did, and each module it merged, imported through `own` now, has no errors
    /// and shows what it showed the check. Every module it imported is imported through `own`, as a check from
    /// source imports them. None for a build of no package, and where no file is read.
    and private fromModuleFile (own: CheckedModules) (key: string) (readOwn: string -> string) (visited: Set<string>) : CheckedModule option =
        match own.Package with
        | Some package when CheckedModuleFiles.reads.Value && own.Writing.IsNone ->
            let readsTheSame (path: string, hash: string) =
                try CheckedModuleFiles.textHash (readOwn path) = hash with _ -> false
            let imported (importKey: string) =
                if importKey.StartsWith(StandardLibrary.importPrefix, StringComparison.Ordinal) then
                    let name = importKey.Substring StandardLibrary.importPrefix.Length
                    typecheckImport own (StandardLibraryModule name) (fun () -> StandardLibrary.tryLoadSource name |> Option.defaultValue "") visited
                else
                    typecheckImport own (SourceFile importKey) (fun () -> own.ReadFile importKey) visited
            let showsTheSame (importKey: string, fingerprint: string) =
                match imported importKey with
                | Ok checked when checked.Errors.IsEmpty && checked.ImportedErrors.IsEmpty -> CheckedModuleFiles.showsOf checked = fingerprint
                | _ -> false
            match CheckedModuleFiles.tryRead package key with
            | Some file when List.forall readsTheSame file.Own && List.forall showsTheSame file.Shown && file.Imports |> List.forall (imported >> Result.isOk) ->
                match file.Checked.Value with
                | Ok checked ->
                    CheckedModuleFiles.read file checked
                    own.Listener.ModuleReused key
                    Some checked
                | Error _ -> None
            | _ -> None
        | _ -> None

    /// The module of the source file at `path`, as `typecheckSourceFile` finds it when no checked file of a package has
    /// it.
    and private typecheckSourceFileAgain (checkedModules: CheckedModules) (key: string) (path: string) (visited: Set<string>) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        let origin = SourceFile path
        // A package checked to write its checked file is checked from its source, and isn't kept: its ids are moved.
        let writing = checkedModules.Writing.IsSome
        let shipped () =
            match [ snd (buildHostOf checkedModules); testHostModulesOf checkedModules ] |> List.choose id with
            | hostPackages when hostPackages |> List.exists (fun hostModules -> (PackageModules.ownerOf hostModules path).IsSome) ->
                CheckedLibrary.tryFindShipped key checkedModules.ReadFile
                |> Option.map (fun shipped ->
                    let kept = { Package = checkedModules.Package; Read = shipped.Read; Module = shipped.Module; Imports = shipped.Imports; StoodOn = None }
                    checkedSourceFiles.[key] <- kept
                    kept)
            | _ -> None
        let current (importKey: string) = typecheckImport checkedModules (SourceFile importKey) (fun () -> checkedModules.ReadFile importKey) (visited.Add key)
        match keptCheck checkedModules key current |> Option.orElseWith (fun () -> if writing then None else shipped ()) with
        | Some kept -> reuseKept checkedModules key kept
        | None ->
            let read = ResizeArray<string * string>()
            let reading (file: string) =
                let text = checkedModules.ReadFile file
                read.Add((file, text))
                text
            // A package checked to write its checked file is checked in one compilation, so that each of its modules is
            // checked once, however many of the others import it: what one inlines from another then has the types the file
            // keeps for that one, not those of a second check of it, which the file doesn't keep.
            let own =
                if writing then checkedModules
                else CheckedModules(checkedModules.Package, None, checkedModules.Listener, reading, Writing = checkedModules.Writing)
            let fromFile = fromModuleFile own key reading (visited.Add key)
            let checkedModule =
                match fromFile with
                | Some checked -> Ok checked
                | None -> typecheckModuleAs ForImport own origin (reading path) visited
            let imports = own.Imported
            for importKey, imported in imports do
                checkedModules.AddImported(importKey, imported)
            match checkedModule with
            | _ when writing -> ()
            | Ok checked when checked.Errors.IsEmpty ->
                let standing = standingOf own path read checked
                checkedSourceFiles.[key] <- { Package = checkedModules.Package; Read = List.ofSeq read; Module = checked; Imports = imports; StoodOn = standing }
                if fromFile.IsNone then writeModuleFile checkedModules key checked standing (imports |> List.map fst)
            | _ -> checkedSourceFiles.TryRemove key |> ignore
            checkedModule

    /// The module of `source`, the text of the file at `origin` of the package `checkedModules` compiles, checked as a
    /// program's own is (see `typecheckModule`), for a build of each of the package's files (see `compileAll`). It is
    /// kept as an import's check is (see `checkedSourceFiles`), so that a later file that imports it, however deep, does
    /// not check it again (#3326). The modules of source files `checkedModules` has already, the package's and those of
    /// the packages it depends on, are offered to the check, so that it doesn't check them again either: each one it needs
    /// adds the files its own check read, as `checkedSourceFiles` keeps them. One whose reads aren't known, because it
    /// has errors, or because another compilation has since kept its own check of it, keeps this module from being kept.
    /// A dependency's module is offered too, not left to `checkedSourceFiles`, which keeps one check of each file for the
    /// whole process: a build of another package meanwhile would leave this build two checks of it (#3834). A module kept
    /// so, or as an import, whose reads all read the same is not checked again: a warm build checks only what changed.
    and internal typecheckPackageFile (checkedModules: CheckedModules) (origin: ModuleOrigin) (source: string) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        typecheckPackageFileAs ForPackageFile checkedModules origin source

    /// The root a build makes up, whose text is `source` and which `checkedModules` reads as the file at `origin`,
    /// checked in two parts. Its own check is made and kept as a package file's is (see `typecheckPackageFile`): it
    /// stands while what the modules it imports show does, so an edit to a body in any of them merges no scope and
    /// infers nothing for the root. Its program is then gathered onto it from the modules the build has now (see
    /// `programsOf`), which is the root as `typecheckModule` checks it.
    and internal typecheckKeptRoot (checkedModules: CheckedModules) (origin: ModuleOrigin) (source: string) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        match typecheckPackageFileAs ForKeptRoot checkedModules origin source with
        | Ok own ->
            match programsOf.TryGetValue own with
            | true, gathered ->
                Nanyx.Phases.time Nanyx.Phases.Checking <| fun () ->
                    gathered (fun imported ->
                        match checkedModules.TryGetChecked imported with
                        | true, Ok checkedModule -> Some checkedModule
                        | _ -> None)
            // A check kept of the file as something other than a root.
            | false, _ -> typecheckModule checkedModules origin source Set.empty
        | Error _ as failed -> failed

    /// `typecheckPackageFile`, of a file checked for `checkedFor`.
    and private typecheckPackageFileAs (checkedFor: CheckedFor) (checkedModules: CheckedModules) (origin: ModuleOrigin) (source: string) : Result<CheckedModule, CompilationPhase * Diagnostic list> =
        let key = originKey origin
        let current (importKey: string) = typecheckImport checkedModules (SourceFile importKey) (fun () -> checkedModules.ReadFile importKey) (Set.singleton key)
        match keptCheck checkedModules key current with
        | Some kept -> reuseKept checkedModules key kept
        | None ->
        let read = ResizeArray<string * string>([ key, source ])
        let reading (file: string) =
            let text = checkedModules.ReadFile file
            read.Add((file, text))
            text
        let own = CheckedModules(checkedModules.Package, None, checkedModules.Listener, reading, Writing = checkedModules.Writing)
        let mutable readsKnown = true
        let offered =
            match checkedModules.Package with
            | None -> []
            | Some _ ->
                [ for KeyValue(offeredKey, result) in Seq.toList checkedModules do
                      // A standard-library module is the one check the process keeps of it (`checkedStandardLibrary`).
                      if not (offeredKey.StartsWith(StandardLibrary.importPrefix, System.StringComparison.Ordinal)) then
                          let offer =
                              lazy
                                  (match checkedSourceFiles.TryGetValue offeredKey, result with
                                   // The same check read the same files, whichever package's build kept it: a shipped
                                   // module, which every build of a console program offers, is kept by each of them.
                                   | (true, kept), Ok checked when obj.ReferenceEquals(kept.Module, checked) ->
                                       read.AddRange kept.Read
                                       for importKey, imported in kept.Imports do
                                           own.AddImported(importKey, imported)
                                   | _ -> readsKnown <- false
                                   result)
                          own.AddImported(offeredKey, offer)
                          yield offer ]
        // The root a build makes up has its program gathered onto its check, which no file holds.
        let fromFile =
            if checkedFor = ForKeptRoot then None
            else fromModuleFile own key (fun path -> if path = key then source else reading path) (Set.singleton key)
        let checkedModule =
            match fromFile with
            | Some checked -> Ok checked
            | None -> typecheckModuleAs checkedFor own origin source Set.empty
        let unused = System.Collections.Generic.HashSet(offered |> List.filter (fun offer -> not offer.IsValueCreated), HashIdentity.Reference)
        let imports = own.Imported |> List.filter (fun (_, imported) -> not (unused.Contains imported))
        for importKey, imported in imports do
            checkedModules.AddImported(importKey, imported)
        match checkedModule with
        | Ok checked when checked.Errors.IsEmpty && readsKnown && checkedModules.Writing.IsNone ->
            let standing = standingOf own key read checked
            checkedSourceFiles.[key] <- { Package = checkedModules.Package; Read = read |> Seq.distinct |> List.ofSeq; Module = checked; Imports = imports; StoodOn = standing }
            if fromFile.IsNone && checkedFor <> ForKeptRoot then writeModuleFile checkedModules key checked standing (imports |> List.map fst)
        | _ -> ()
        checkedModule

    /// Forgets the check `checkedSourceFiles` keeps of the module `key`, if it is `checkedModule`: a check made ahead of
    /// a build that the build did not take (see `ParallelChecks`), which a later compilation must not reuse.
    let internal forgetCheck (key: string) (checkedModule: CheckedModule) =
        match checkedSourceFiles.TryGetValue key with
        | true, kept when obj.ReferenceEquals(kept.Module, checkedModule) -> checkedSourceFiles.TryRemove key |> ignore
        | _ -> ()

    /// Checks every module of the standard library, and of the console host's package and the packages it depends on,
    /// as an import of it from a loose script does, and of each other host's the compiler ships and the packages it
    /// depends on, as a build under that host does (see `ShippedHostChecks`), and writes them to the file at `path` (see `CheckedLibrary`), with the
    /// library's exports and the module each file of those packages declares. Only the
    /// build of the compiler does, in a process of its own, before it checks anything else: the ids of what it checks
    /// start at `CheckedLibrary.firstId`. A library with errors is not written: the errors are given back, for the build
    /// to report and fail on (#3659), rather than a library whose broken module every program would then import.
    let writeCheckedLibrary (path: string) : Diagnostic list =
        CheckedLibrary.reading <- false
        NodeId.startAt CheckedLibrary.firstId
        SymbolId.startAt CheckedLibrary.firstId
        World.disk.Forget()
        Nanyx.LargeStack.run (fun () ->
            let checkedModules = CheckedModules(None)
            let libraryErrors =
                [ for name in StandardLibrary.preludeModuleName :: StandardLibrary.moduleNames do
                      let source = StandardLibrary.tryLoadSource name |> Option.defaultValue ""
                      match typecheckImport checkedModules (StandardLibraryModule name) (fun () -> source) Set.empty with
                      | Ok checked -> yield! checked.Errors
                      | Error(_, errors) -> yield! errors ]
            if not libraryErrors.IsEmpty then libraryErrors
            else
                let consolePackages = buildHostOf checkedModules |> snd |> Option.map ShippedHostChecks.packages |> Option.defaultValue []
                let shippedPackages, written =
                    ShippedHostChecks.checkEach
                        (fun file -> originKey (SourceFile file))
                        (fun key -> match checkedSourceFiles.TryGetValue key with | true, kept -> Some kept | false, _ -> None)
                        (fun under key kept -> checkedSourceFiles[key] <- { kept with Package = Some under })
                        (fun under files ->
                            let checks = match under with Some _ -> CheckedModules under | None -> checkedModules
                            for file in files do
                                typecheckImport checks (SourceFile file) (fun () -> checks.ReadFile file) Set.empty |> ignore)
                        consolePackages
                let shipped =
                    [ for KeyValue(key, kept) in written -> { CheckedShippedModule.Key = key; Read = kept.Read; Module = kept.Module; Imports = kept.Imports } ]
                let declarations =
                    [ for file in shippedPackages |> List.collect _.Files |> List.distinct do
                          match PackageModules.declaration file with
                          | Some declares -> { CheckedShippedFile.Path = file; Text = SharedFiles.readText file; Declares = declares }
                          | None -> () ]
                CheckedLibrary.write
                    path
                    [ for KeyValue((key, source), checking) in checkedStandardLibrary -> key, source, checking.Value ]
                    shipped
                    ImportFixes.standardLibraryExports.Value
                    declarations
                [])

    /// `error`, one of the standard library's that `writeCheckedLibrary` gives back, as the line the compiler's build writes
    /// for it: as MSBuild writes an error, `file(line,column): error NYX0113: message`, which the build's `Exec` reports as
    /// one of its own, at its place; and the places it relates to, such as the first definition of a name defined again,
    /// after its message.
    let checkedLibraryError (error: Diagnostic) : string =
        let place (span: SourceSpan) = $"{span.File}({span.StartLine + 1},{span.StartColumn + 1})"
        let related = error.Related |> List.map (fun (span, message) -> $" ({message}: {place span})") |> String.concat ""
        let at = error.Span |> Option.map (fun span -> place span + ": ") |> Option.defaultValue ""
        $"{at}error {error.Code}: {error.Message}{related}"

    /// The warning (`NYX0313`) that the checked library beside the compiler was written by another build of it, for a
    /// command to give before it compiles; none when the library is this build's (see `CheckedLibrary.anotherBuildsWarnings`).
    let checkedLibraryWarnings () : Diagnostic list = CheckedLibrary.anotherBuildsWarnings.Value

    let parse (source: string) : Result<Module, Diagnostic list> =
        match parseModuleFileWithNames "" source with
        | Result.Ok (ast, _, _) -> Ok ast
        | Result.Error err -> Error (syntaxErrors "" source err)

    /// The compile of the module from `origin`, which `typecheckModule` gave as `checked` with `checkedModules`, the linters
    /// `options` names run over it if it type-checked, or the one kept of the same check (see `KeptCompiles`). A module
    /// with type or name errors is typed all the same, with what did check, beside its errors. Only the module being
    /// compiled is analyzed: an import when it is compiled itself, and the standard library never (but by tests).
    let internal compileChecked (checkedModules: CheckedModules) (options: LinterOptions) (origin: ModuleOrigin) (source: string) checked : CompileResult =
        Nanyx.Phases.time Nanyx.Phases.Checking <| fun () ->
        KeptCompiles.orAfresh options source (checkedModules.FileName origin) checkedModules.Imported checked <| fun () ->
        match checked with
        | Result.Error (phase, diagnostics) ->
            { Phase = phase
              Diagnostics = diagnostics
              Typed = None
              TypeChecked = false
              ErrorsDeferred = false
              Syntax = None
              ModuleName = None
              Lowered = Map.empty
              DocComments = lazy DocComments.none }
        | Result.Ok checkedModule ->
            // Types by node are only read for the root module, so only its are resolved: not those of every
            // imported module (the standard library included) on every compile.
            let resolve (types: Map<'key, Ty>) = types |> Map.map (fun _ ty -> Unifier.applySolved checkedModule.Subst ty)
            // Nor are an imported module's resolved but for the nodes of its definitions that are inlined here, each by the
            // substitution of the module it came from, and those only when the backend asks: a check, and the compile
            // of a file that is not a build's root, never do. Each module the compilation has is then read only if a
            // node inlined here could be its and is not in those before it.
            let offered = checkedModules.Imported
            let inlined =
                lazy
                    (Nanyx.Phases.step "the types of inlined definitions" (fun () ->
                        // The nodes of a definition, each node once: those `met` has are left out.
                        let nodesOf (met: System.Collections.Generic.HashSet<NodeId>) (item: TopLevelItem) : NodeId seq =
                            match item.Kind with
                            | Def (ValueDef(_, _, _, expr)) ->
                                let ofDefinition = ResizeArray<NodeId>()
                                let add (id: NodeId) = if met.Add id then ofDefinition.Add id
                                expr
                                |> mapExpressionKinds (fun node kind ->
                                    add node.Id
                                    // An arm of a match on a `Type` has the type it narrows `a` to at its pattern (see `TypeMatches`).
                                    match kind with
                                    | Match(_, arms) -> for patterns, _ in arms do for pattern in patterns do add pattern.Id
                                    | _ -> ()
                                    kind)
                                |> ignore
                                ofDefinition
                            | _ -> Seq.empty
                        InlinedTypes.ofProgram (checkedModules.FileName origin) offered checkedModule.Inlined nodesOf))
            let renaming = InlinedTypes.renaming offered (fun name -> checkedModule.Typed.TypeDefs |> Map.tryFind name |> Option.map _.Home)
            let imported = offered |> List.map snd
            let typed =
                { checkedModule.Typed with
                    ExprTypes = resolve checkedModule.RawExprTypes
                    CalleeTypes = resolve checkedModule.RawCalleeTypes
                    SymbolTypes = resolve checkedModule.RawSymbolTypes
                    InferredContextTypes =
                        checkedModule.Typed.InferredContextTypes |> Map.map (fun _ tys -> tys |> List.map (Unifier.applySolved checkedModule.Subst))
                    ContextTypes = checkedModule.Typed.ContextTypes |> Map.map (fun _ tys -> tys |> List.map (Unifier.applySolved checkedModule.Subst))
                    InlinedExprTypes = lazy inlined.Value.ExprTypes
                    InlinedCalleeTypes = lazy inlined.Value.CalleeTypes
                    InlinedTypeDefs =
                        lazy
                            (inlined.Value.From
                             |> List.collect (fun m -> m.Typed.TypeDefs |> Map.toList |> List.filter (fun (_, info) -> info.IsContext))
                             |> List.filter (fun (name, _) -> not (checkedModule.Typed.TypeDefs.ContainsKey name))
                             |> List.distinctBy fst
                             |> Map.ofList)
                    // With the doc comments of every module the compile checked, which its names may be declared in.
                    Docs =
                        lazy
                            (imported
                             |> List.fold
                                 (fun table read -> match read.Value with Result.Ok m -> DocTable.union table m.Typed.Docs.Value | Result.Error _ -> table)
                                 checkedModule.Typed.Docs.Value)
                    ParameterNames =
                        lazy
                            (imported
                             |> List.fold
                                 (fun names read ->
                                     match read.Value with
                                     | Result.Ok m -> Map.fold (fun acc id parameters -> if Map.containsKey id acc then acc else Map.add id parameters acc) names m.Typed.ParameterNames.Value
                                     | Result.Error _ -> names)
                                 checkedModule.Typed.ParameterNames.Value) }
                // A context of an inlined definition that the program gives the name of to another is renamed in it (#3415).
                |> ShadowedContexts.ofInlined renaming checkedModule.Own.Length
            let typed = { typed with Root = Some (ModuleLinking.rootNames checkedModule) }
            // Callers that stop at errors (`nanyx run`, say) look at the diagnostics, and the typed module is still
            // there for the editor's features. The linters only look at a module that type-checked; a rule
            // configured as an error fails the compile as a compiler error does.
            { Phase = Typed
              Diagnostics =
                // A module with syntax errors is reported by those alone: what the items left out of it would have
                // declared is missing, and the errors that follow from aren't the user's to fix.
                let syntaxErrors = checkedModule.Errors |> List.filter isSyntaxError
                // An imported module's errors are reported at the import that brings them in, as they are where that
                // module can't be imported, and the linters wait for them as for the module's own; they are deferred
                // (#2967).
                let imported = checkedModule.ImportedErrors
                if not syntaxErrors.IsEmpty then syntaxErrors
                elif checkedModule.Errors.IsEmpty && imported.IsEmpty then
                    checkedModule.Warnings
                    @ Linters.runKeptOrLater checkedModule options source (fun () -> SemanticModel.ofTyped (checkedModules.FileName origin) source checkedModule.Syntax checkedModule.Lowered checkedModule.DocComments checkedModule.RedundantTypeNames checkedModule.Collected typed)
                else
                    // A name another module of the package, or of a package it depends on, exports gets its import too.
                    let packageExports =
                        lazy
                            (match checkedModules.Package, origin with
                             | Some package, SourceFile path when PackageModules.contains package path -> PackageExports.importable package checkedModules.ReadFile path
                             | _ -> [])
                    imported
                    @ (ImportFixes.addFrom packageExports CheckedLibrary.standardLibraryImportPaths.Value (normalizeSource source) checkedModule.Syntax checkedModule.Errors
                       |> MatchArmFixes.place (normalizeSource source) checkedModule.Syntax)
                    @ checkedModule.Warnings
              Typed = Some typed
              TypeChecked = checkedModule.Errors.IsEmpty && checkedModule.ImportedErrors.IsEmpty
              ErrorsDeferred = checkedModule.Undeferred.IsEmpty
              Syntax = Some checkedModule.Syntax
              ModuleName = checkedModule.Name
              Lowered = checkedModule.Lowered
              DocComments = checkedModule.DocComments }

    /// The module from `origin`, in no package, checked and compiled (see `compileChecked`), with each module's check
    /// reported to `listener`, and the other source files it imports read by `readFile`, given each one's full path.
    let compileFromReporting (listener: CompileListener) (readFile: string -> string) (options: LinterOptions) (origin: ModuleOrigin) (source: string) : CompileResult =
        let checkedModules = CheckedModules(None, None, listener, readFile)
        Nanyx.LargeStack.run (fun () -> compileChecked checkedModules options origin source (typecheckModule checkedModules origin source Set.empty))

    /// `compileFromReporting`, telling nobody, with the files it imports read from disk.
    let compileFrom (options: LinterOptions) (origin: ModuleOrigin) (source: string) : CompileResult =
        compileFromReporting CompileListener.none SharedFiles.readText options origin source

    /// The compile of the standard-library module `moduleName` as an import of it checks it (see `typecheckImport`):
    /// from the checked library when its source is the same, else as this process checked it, once. So the tools that
    /// read the library's modules, its reference and its search, check none of them again. Each module's check, or
    /// its reuse, is reported to `listener`.
    let compileStandardLibraryModuleReporting (listener: CompileListener) (moduleName: string) : CompileResult =
        let origin = StandardLibraryModule moduleName
        let source = (StandardLibrary.tryLoadSource moduleName).Value
        let checkedModules = CheckedModules(None, None, listener, SharedFiles.readText)
        Nanyx.LargeStack.run (fun () ->
            compileChecked checkedModules Linters.none origin source (typecheckImport checkedModules origin (fun () -> source) Set.empty))

    /// `compileSourceWith` for a source file of the package `package`, whose imports name its modules, with each
    /// module's check reported to `listener`, and the package's other files it needs read by `readFile`.
    let compileSourceInReporting (listener: CompileListener) (readFile: string -> string) (package: PackageModules) (options: LinterOptions) (filePath: string) (source: string) : CompileResult =
        let origin, checkedModules = SourceFile (Path.GetFullPath filePath), CheckedModules(Some package, None, listener, readFile)
        Nanyx.LargeStack.run (fun () -> compileChecked checkedModules options origin source (typecheckModule checkedModules origin source Set.empty))

    /// `compileSourceInReporting`, telling nobody, with the package's files read from disk.
    let compileSourceIn (package: PackageModules) (options: LinterOptions) (filePath: string) (source: string) : CompileResult =
        compileSourceInReporting CompileListener.none SharedFiles.readText package options filePath source

    /// `compileSourceIn`, of the root a build of `package` makes up, which is no file on disk: its check is kept
    /// between builds while what it imports shows what it did, and its program gathered at each (see
    /// `typecheckKeptRoot`).
    let compileRootIn (package: PackageModules) (options: LinterOptions) (filePath: string) (source: string) : CompileResult =
        let path = Path.GetFullPath filePath
        let reading (file: string) = if PackageModules.samePath file path then source else SharedFiles.readText file
        let origin, checkedModules = SourceFile path, CheckedModules(Some package, None, CompileListener.none, reading)
        Nanyx.LargeStack.run (fun () -> compileChecked checkedModules options origin source (typecheckKeptRoot checkedModules origin source))

    /// `compileFile` with the linters and severities `options` gives.
    let compileFileWith (options: LinterOptions) (filePath: string) : CompileResult =
        if not (File.Exists filePath) then
            { Phase = Parsed
              Diagnostics = [ Diagnostics.general DiagnosticCodes.FileNotFound "There is no file at this path" |> Diagnostics.about filePath ]
              Typed = None
              TypeChecked = false
              ErrorsDeferred = false
              Syntax = None
              ModuleName = None
              Lowered = Map.empty
              DocComments = lazy DocComments.none }
        else
            compileFrom options (SourceFile (Path.GetFullPath filePath)) (SharedFiles.readText filePath)

    /// Compiles the file at `filePath` up to the typed module, resolving its imports (standard-library modules
    /// from the embedded library, and file paths relative to the file). It runs no linters: `compileFileWith` runs those it is given.
    let compileFile (filePath: string) : CompileResult =
        compileFileWith Linters.none filePath

    /// `compileSource` with the linters and severities `options` gives.
    let compileSourceWith (options: LinterOptions) (filePath: string) (source: string) : CompileResult =
        compileFrom options (SourceFile (Path.GetFullPath filePath)) source

    /// Compiles `source`, the editor's text of the standard-library file at `filePath` (`stdlib/nanyx/string.nyx` in a
    /// checkout, or the copy the editor opens a definition in), as the library module it is a file of, as a build of the
    /// library checks it: with the intrinsics in scope, without importing the prelude if it is the prelude, and with the
    /// module's other files if it is split across files. Its syntax nodes are reported in `filePath`. None if the file is
    /// not one of the library's (see `StandardLibrary.isModuleFile`). Each module's check is reported to `listener`.
    let compileStandardLibraryFileReporting (listener: CompileListener) (options: LinterOptions) (filePath: string) (source: string) : CompileResult option =
        let resource = StandardLibrary.importPrefix + Path.GetFileName filePath
        match StandardLibrary.tryModuleOfFile resource with
        | Some moduleName when StandardLibrary.isModuleFile filePath ->
            let origin = StandardLibraryModule moduleName
            let checkedModules = CheckedModules(None, Some { Module = moduleName; Resource = resource; Path = Path.GetFullPath filePath }, listener)
            Some (Nanyx.LargeStack.run (fun () -> compileChecked checkedModules options origin source (typecheckModule checkedModules origin source Set.empty)))
        | _ -> None

    /// `compileStandardLibraryFileReporting`, telling nobody.
    let compileStandardLibraryFile (options: LinterOptions) (filePath: string) (source: string) : CompileResult option =
        compileStandardLibraryFileReporting CompileListener.none options filePath source

    /// Compiles `source` as if it were the contents of the file at `filePath` (which need not exist, or may hold
    /// older text: an editor's unsaved buffer, say). Imports are resolved exactly as `compileFile` resolves them.
    let compileSource (filePath: string) (source: string) : CompileResult =
        compileSourceWith Linters.none filePath source

    /// `compileWith`, with each module's check reported to `listener`.
    let compileReporting (listener: CompileListener) (options: LinterOptions) (source: string) : CompileResult =
        compileFromReporting listener SharedFiles.readText options InMemory source

    /// `compile` with the linters and severities `options` gives.
    let compileWith (options: LinterOptions) (source: string) : CompileResult =
        compileFrom options InMemory source

    /// Compiles source given directly, up to the typed module, without linters. Standard-library
    /// imports are resolved; imports by path cannot be, since there is no file for them to be relative to.
    let compile (source: string) : CompileResult =
        compileWith Linters.none source
