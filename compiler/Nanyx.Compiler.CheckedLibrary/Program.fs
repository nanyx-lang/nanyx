open System.IO
open NyxCompiler

/// The lint build of the official linter, `nanyx.lint`, written to `directory`, which the compiler loads rather than
/// building it (see `LintBuilds`); or why it can't be.
let private writeLintBuilds (directory: string) =
    // The packages the compiler ships, read from its own copies, with no package cache to seed.
    let cache = Path.Combine(Path.GetTempPath(), $"nanyx-checked-library-{System.Guid.NewGuid():N}")
    let store = SeededPackages.inMemory cache "" GitHub.unsupported
    // It only assembles the lint build: loading it is the runtime's, when a program is linted.
    let runner = Transpiler.Wasm.LintBuild.runner (fun _ _ -> Error "the checked library's writer loads no lint build")
    match Package.scriptLinters store Parser.Program.SourceSpan.none [ LintBuilds.officialEntry ] with
    | [ linter ], [] ->
        let runnerBuild = typeof<Transpiler.Wasm.CodeGen.WasmOptions>.Assembly.ManifestModule.ModuleVersionId.ToString()
        LintBuilds.writeShipped directory store runnerBuild runner linter
    | _, errors -> Error $"%A{errors}"

/// Writes the checked standard library to the file the one argument names, or fails with the library's errors; or, with `--lint-builds`, the official
/// linter's lint build to the directory after it. They are written apart, so that a change that can't change the lint
/// build, as the formatter's, doesn't build it again; and a lint build whose inputs are as they were is kept.
[<EntryPoint>]
let main argv =
    match argv with
    | [| "--lint-builds"; directory |] ->
        match writeLintBuilds directory with
        | Ok() -> 0
        | Error reason ->
            eprintfn $"The official linter's lint build can't be written: {reason}"
            1
    | [| path |] ->
        // Each module's check gives the errors of the modules it imports too, so each is written once.
        let errors = Compiler.writeCheckedLibrary path |> List.distinct
        for error in errors do
            printfn $"{Compiler.checkedLibraryError error}"
        if errors.IsEmpty then 0 else 1
    | _ ->
        eprintfn "usage: Nanyx.Compiler.CheckedLibrary <path> | Nanyx.Compiler.CheckedLibrary --lint-builds <directory>"
        2
