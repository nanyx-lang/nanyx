namespace NyxCompiler

open System.IO

/// The standard library's tests: the examples in its doc comments fenced ```` ```nanyx test ```` (see `DocTests`), which
/// `nanyx test --stdlib` runs. The library has no manifest, and its modules are the compiler's embedded ones, so its
/// doc tests run in a test package made for them: one with no files of its own, whose sources are the modules made up
/// from the doc comments of each of the library's files, each importing its module as a program does.
module StandardLibraryTests =
    /// The name of the package the library's tests run in, as `nanyx test` reports it.
    let packageName = "stdlib"

    /// The directory of the package the library's tests run in, made for this version of the compiler: its manifest is
    /// the only file in it. The library's files are named in it by their resource names, `nanyx/list.nyx`, as a crash in
    /// the library names them.
    let directory = Path.Combine(Path.GetTempPath(), "nanyx-stdlib-tests", Toolchain.version)

    /// The module the doc tests of the library's module `moduleName` document, as they see it: the prelude, which every
    /// module imports, with no import and its names shown with no module before them; a public module, imported as a
    /// program imports it; and one of the library's own, through the public module that re-exports it. None for a
    /// module no program can import.
    let private documented (moduleName: string) : DocTests.Documented option =
        if moduleName = StandardLibrary.preludeModuleName then Some { Shown = ""; Imports = [] }
        else
            StandardLibrary.publicModuleOf moduleName
            |> Option.map (fun imported ->
                { Shown = moduleName
                  Imports =
                    [ $"import {StandardLibrary.importPrefix}{imported}"
                      $"import {StandardLibrary.importPrefix}{imported} as {imported.Substring(imported.LastIndexOf '.' + 1)}" ] })

    /// The made-up files of the library's doc tests, each module's in the order of its files, the modules in
    /// alphabetical order after the prelude. With `checkout`, the directory of a checkout of the library's source
    /// (`stdlib` in the repository), the examples are read from its files, where a place in them is shown; without it,
    /// from the compiler's own, named in `directory`. Either way, the code they call is the compiler's.
    let private docTests (checkout: string option) : DocTests.File list =
        StandardLibrary.preludeModuleName :: StandardLibrary.moduleNames
        |> List.collect (fun moduleName ->
            match documented moduleName with
            | None -> []
            | Some shown ->
                StandardLibrary.moduleSources moduleName
                |> List.fold (fun (made: DocTests.File list) (resource, source) ->
                    let madeUp = DocTests.moduleNameOf moduleName made.Length
                    let file, source =
                        match checkout |> Option.map (fun root -> Path.GetFullPath(Path.Combine(root, resource))) with
                        | Some file when File.Exists file -> file, SharedFiles.readText file
                        | _ -> Path.Combine(directory, resource), source
                    match DocTests.ofSource file shown madeUp source with
                    | Some docs -> made @ [ docs ]
                    | None -> made) [])

    /// The package the library's doc tests run in, with packages found in `store`: a test package, so its tests run under
    /// the test host, whose sources are the library's doc tests' made-up modules, read from `checkout` if it is given
    /// (see `docTests`), which is then its root; or why it can't be made.
    let package (store: PackageStore) (checkout: string option) : Result<Package, string> =
        try
            Directory.CreateDirectory directory |> ignore
            let manifest = Path.Combine(directory, packageName + Manifest.extension)
            let text = $"package = (name = \"{packageName}\", version = \"0.1.0\", tests = [\"tests/**/*.nyx\"])\n"
            if not (File.Exists manifest) || File.ReadAllText manifest <> text then File.WriteAllText(manifest, text)
            Package.findIn store manifest
            |> Result.mapError (String.concat "; ")
            |> Result.map (fun package ->
                { package with
                    Sources = docTests checkout |> List.map _.Path
                    // A file is named from the checkout, as `nanyx/list.nyx`, as the library names its own without one.
                    Manifest =
                        match checkout with
                        | Some root -> { package.Manifest with Root = Path.GetFullPath root }
                        | None -> package.Manifest })
        with :? IOException as error ->
            Result.Error $"the standard library's tests can't be set up in '{directory}': {error.Message}"
