namespace NyxCompiler

/// The compile of a module kept with its check (see `Compiler.compileChecked`): the module typed, its types resolved,
/// and what the linters said of it. A build that reuses a file's check, as a compile server's does for each file an edit
/// didn't reach, is given the compile it made of it before, rather than resolving the types of every node of every file
/// of the package again. A check is reused only while every file it read is as it was, and the compile is given back
/// only to a compilation that has the same checks of the modules it imports, so what it takes from them is as it was.
module internal KeptCompiles =
    /// What is kept of a compile: what it was made with, and what it gave.
    type private Kept =
        { Options: LinterOptions
          Source: string
          File: string
          Imported: obj list
          /// The linters' runs the compile put off, in a build that puts them off (see `Linters.puttingOff`): what it gave
          /// has none of their reports, and each build given it puts them off again.
          PutOff: Linters.Later list option
          Result: CompileResult }

    /// The compiles kept, by the check each was of, for as long as that check is kept.
    let private kept = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, Kept>()

    /// The checks a compilation has of the modules it imports, in the order it met them; none for one not asked for yet.
    let private checksOf (imported: (string * Lazy<Result<CheckedModule, 'error>>) list) : obj list =
        imported
        |> List.map (fun (_, check) ->
            match check with
            | check when not check.IsValueCreated -> null
            | check -> (match check.Value with Ok checkedModule -> box checkedModule | Error _ -> null))

    let private sameChecks (one: obj list) (other: obj list) =
        one.Length = other.Length && List.forall2 (fun a b -> obj.ReferenceEquals(a, b)) one other

    /// The compile `afresh` makes of the module whose check is `checked`, compiled as `file` from `source` with the linters
    /// of `options` by a compilation that has `imported`; or the one kept of the same check, made with the same. Only a module with no errors of its own or of
    /// its imports is kept: an error's fixes name what the package's other files export, which are not the check's to
    /// know. A linter found by a path is made again for each build, so a compile with one is always made afresh.
    let orAfresh (options: LinterOptions) (source: string) (file: string) imported (checked: Result<CheckedModule, 'error>) (afresh: unit -> CompileResult) : CompileResult =
        match checked with
        | Ok checkedModule when checkedModule.Errors.IsEmpty && checkedModule.ImportedErrors.IsEmpty ->
            let checks = checksOf imported
            let puttingOff = Linters.puttingOffNow ()
            let same (earlier: Kept) =
                earlier.PutOff.IsSome = puttingOff
                && Linters.sameOptions earlier.Options options
                && earlier.File = file
                && System.String.Equals(earlier.Source, source)
                && sameChecks earlier.Imported checks
            match kept.TryGetValue checkedModule with
            | true, earlier when same earlier ->
                earlier.PutOff |> Option.iter Linters.putOffToo
                earlier.Result
            | _ ->
                let result, putOff = Linters.puttingOffIn afresh
                // The checks the compile read, which it asks for as it goes: a module that a check offered and nothing
                // had asked for yet is asked for now, and a later build, which finds it asked for, has the same.
                kept.AddOrUpdate(
                    checkedModule,
                    { Options = options
                      Source = source
                      File = file
                      Imported = checksOf imported
                      PutOff = (if puttingOff then Some putOff else None)
                      Result = result })
                result
        | _ -> afresh ()
