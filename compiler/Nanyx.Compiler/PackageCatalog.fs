/// The packages an editor's library browser lists beside the standard library (see `LibraryCatalog`): those the build of
/// the file being edited depends on, and the libraries the compiler ships, which any build can depend on. Each with its
/// public modules, and each module with what it exports, as the standard library's are listed.
module NyxCompiler.PackageCatalog

open System
open System.Collections.Concurrent
open System.IO
open Parser.Program
open NyxCompiler.LibraryCatalog

/// Why a package is listed.
type PackageSource =
    /// The build depends on it directly: a package's dependency, at the version its lockfile locks, or a package a
    /// script's `::install` names.
    | Dependency
    /// The compiler ships it, and the build doesn't depend on it, but could (see `StandardLibraryDocs.shippedLibraries`).
    | Shipped

/// A package the browser lists: its name, its version as its manifest gives it, why it is listed, and its modules.
type LibraryPackage =
    { Name: string
      Version: string option
      Source: PackageSource
      Modules: PackageModules }

/// The build of the file at `filePath`, whose text is `source`: a script's, if its directives make one, or the package's
/// it is a source file of. None for a file in neither, or under a manifest that does not read.
let buildOf (store: PackageStore) (filePath: string) (source: string) : PackageModules option =
    match (Script.readFromWithoutIndex store filePath source).Build with
    | Some build -> Some build
    | None -> Package.modulesFor store filePath |> Result.toOption |> Option.flatten

/// The packages the browser lists for `build`, the build of the file being edited, if there is one: the packages it
/// depends on directly, in the order its manifest or its directives name them, then the libraries the compiler ships
/// that it doesn't depend on, by name. Only the packages a build depends on directly are listed, since only their
/// modules are what its files can import.
let packages (build: PackageModules option) : LibraryPackage list =
    let versionOf (modules: PackageModules) = Manifest.tryReadIn modules.Root |> Option.map _.Version
    let dependencies =
        build
        |> Option.map _.Dependencies
        |> Option.defaultValue []
        |> List.map (fun modules -> { Name = modules.Package; Version = versionOf modules; Source = Dependency; Modules = modules })
    let dependedOn = dependencies |> List.map _.Name |> Set.ofList
    let shipped =
        StandardLibraryDocs.shippedLibraries ()
        |> List.filter (fun modules -> not (dependedOn.Contains modules.Package))
        |> List.map (fun modules -> { Name = modules.Package; Version = versionOf modules; Source = Shipped; Modules = modules })
    dependencies @ shipped

/// The import path of the public module `moduleName` of `package`: `nanyx.fs/path`.
let private importPathOf (package: LibraryPackage) (moduleName: string) = $"{package.Name}/{moduleName}"

/// The file the public module `moduleName` of `package` is compiled from: the first of its files.
let private moduleFileOf (package: LibraryPackage) (moduleName: string) =
    package.Modules.Modules |> Map.tryFind moduleName |> Option.bind List.tryHead

/// The public modules of `package`, in alphabetical order, each by its import path, with its doc comment, whose links
/// lead where `linkTo` says.
let modules (linkTo: Func<SourceSpan, string>) (package: LibraryPackage) : LibraryModule list =
    package.Modules.PublicModules
    |> List.sort
    |> List.map (fun moduleName ->
        { Name = importPathOf package moduleName
          Doc = moduleFileOf package moduleName |> Option.bind (fun file -> Documentation.ofModule file linkTo) })

/// The compile of each file of a package's module, by its full path, with the time the file was written when it was
/// compiled: a package in the cache never changes, but one a path dependency names can.
let private compiled = ConcurrentDictionary<string, DateTime * Lazy<CompileResult>>()

/// The compile of `file`, a module of the package `modules`, as a program that imports it checks it.
let private compileOf (modules: PackageModules) (file: string) : CompileResult =
    let written = File.GetLastWriteTimeUtc file
    match compiled.TryGetValue file with
    | true, (stamp, result) when stamp = written -> result.Value
    | _ ->
        let result = lazy (Compiler.compileSourceIn modules Linters.none file (SharedFiles.readText file))
        compiled[file] <- (written, result)
        result.Value

/// A public module of a package, compiled: what it exports, each with its symbol and the import that brings it in but
/// without its doc comment, and the compile its doc comments are read from, as of `File`, the module's first file.
type internal PackageModuleExports = { Exports: ModuleExports; File: string; Result: CompileResult }

/// The public module `moduleName` of `package`, compiled (see `PackageModuleExports`). `None` when it doesn't check.
let internal moduleExportsOf (package: LibraryPackage) (moduleName: string) : PackageModuleExports option =
    moduleFileOf package moduleName
    |> Option.bind (fun file ->
        let result = compileOf package.Modules file
        result.Typed
        |> Option.map (fun typed ->
            let files = package.Modules.Modules |> Map.find moduleName
            let byFile = StandardLibraryDocs.exportsIn files typed (fun _ -> None)
            let import = Some $"import {importPathOf package moduleName}"
            let exports =
                files
                |> List.collect (fun file -> byFile |> Map.tryFind file |> Option.defaultValue [])
                |> List.map (fun export -> exportOf typed import export, export.Symbol)
            { Exports = { ModuleName = importPathOf package moduleName; Typed = typed; Exports = exports }; File = file; Result = result }))

/// What the module at `importPath` (`nanyx.fs/path`) of one of `packages` exports, in the order its files declare them,
/// each with the import that brings it in and its doc comment, whose links lead where `linkTo` says. `None` when none
/// of `packages` has a public module of that path.
let exports (linkTo: Func<SourceSpan, string>) (packages: LibraryPackage list) (importPath: string) : LibraryExport list option =
    match importPath.IndexOf '/' with
    | -1 -> None
    | slash ->
        let packageName, moduleName = importPath.Substring(0, slash), importPath.Substring(slash + 1)
        packages
        |> List.tryFind (fun package -> package.Name = packageName && List.contains moduleName package.Modules.PublicModules)
        |> Option.bind (fun package -> moduleExportsOf package moduleName)
        |> Option.map (fun compiled ->
            let reader = Documentation.Reader(compiled.File, compiled.Result, 0, linkTo)
            compiled.Exports.Exports |> List.map (fun (export, symbol) -> { export with Doc = reader.ForSymbol symbol }))
