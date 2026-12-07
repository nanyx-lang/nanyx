namespace NyxCompiler

open System.Text.RegularExpressions

/// The tests of a package or a script as an editor lists them without running them: what `nanyx test --list` lists,
/// read from a check of the test build, with no WebAssembly made. A check reuses the modules this process has checked
/// already (see `Library.checkedSourceFiles`), so listing again after a save checks only what the save changed.
module TestListing =
    /// The tests of a package or a script, and whether its test build checked well enough for them to run: with an
    /// error that can't be deferred, there are none.
    type Listing = { Built: bool; Tests: Test list }

    let private plainIdentifier = Regex "^[A-Za-z_][A-Za-z0-9_]*$"

    /// A test's full name as the runner shows it and `--test` takes it: its module's name, then its own, in backticks
    /// unless it is a plain name, as geometry.`adds points`.
    let fullName (moduleName: string) (name: string) =
        let written =
            if plainIdentifier.IsMatch name && not (Parser.Program.Keywords.reserved.Contains name) then name
            else $"`{name}`"
        $"{moduleName}.{written}"

    /// The full name of a row of a test marked `@test(#cases(rows))`, `number` from 1, as the runner shows it and
    /// `--test` takes it: the test's, then the number in brackets, as geometry.`polish notation` [2].
    let rowName (moduleName: string) (name: string) (number: int) = $"{fullName moduleName name} [{number}]"

    /// The tests of the package `path` names (see `Package.findIn`), its test files' among them (see
    /// `Package.testBuild`), with the packages it depends on found in `store`, each module's in the order they are
    /// written, the modules in the order a test build counts them; or why the package or its test host can't be read.
    let ofPackage (store: PackageStore) (path: string) : Result<Listing, string> =
        Package.findIn store path
        |> Result.mapError (String.concat "; ")
        |> Result.bind (Package.testBuild store false)
        |> Result.map (fun build ->
            if build.Diagnostics |> List.exists Diagnostics.isError && not build.ErrorsDeferred then
                { Built = false; Tests = [] }
            else
                let tests =
                    build.Results
                    |> List.collect (fun (_, result) ->
                        match result.ModuleName, result.Typed with
                        | Some name, Some typed -> typed.Tests |> List.filter (fun test -> test.Module = name)
                        | _ -> [])
                    |> List.distinctBy (fun test -> test.Module, test.Name, test.Row)
                    |> List.map DocTests.shown
                { Built = true; Tests = tests })

    /// The tests of the script whose compile is `result` and whose full path is `file`: those it marks itself, not
    /// those of what it imports.
    let ofScript (file: string) (result: CompileResult) : Listing =
        match result.Typed with
        | Some typed when result.TypeChecked || result.ErrorsDeferred ->
            { Built = true
              Tests = typed.Tests |> List.filter (fun test -> PackageModules.samePath test.Span.File file) }
        | _ -> { Built = false; Tests = [] }

    /// The tests of the script at `file`, whose text is `source`, as `nanyx test --list` lists them, with packages its
    /// directives name found in `store`. One with tests in its doc comments is listed from its test build (see
    /// `Script.testBuild`), which makes it up with them, in memory; any other as `ofScript` lists `compiled ()`, its
    /// compile, since its test build reads it from disk, where an editor's buffer isn't yet.
    let ofScriptBuild (store: PackageStore) (file: string) (source: string) (compiled: unit -> CompileResult) : Listing =
        if not (source.Contains "```nanyx test") then ofScript file (compiled ())
        else
            match Script.testBuild store CompileListener.none false file source with
            | Result.Ok (_, Some root) ->
                match root.Typed with
                | Some typed when root.TypeChecked || root.ErrorsDeferred -> { Built = true; Tests = typed.Tests }
                | _ -> { Built = false; Tests = [] }
            | Result.Ok (script, None) -> ofScript file script
            | Result.Error _ -> { Built = false; Tests = [] }
