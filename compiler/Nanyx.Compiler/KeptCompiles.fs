namespace NyxCompiler

/// The compile of a module kept with its check (see `Compiler.compileChecked`): the module typed, its types resolved,
/// and what the linters said of it. A build that reuses a file's check, as a compile server's does for each file an edit
/// didn't reach, is given the compile it made of it before, rather than resolving the types of every node of every file
/// of the package again. A check is reused only while every file it read is as it was, and the compile is given back
/// only to a compilation that has the same checks of the modules it inlines definitions from, and the same contexts in
/// every other, so what it takes from them is as it was.
module internal KeptCompiles =
    /// What is kept of a compile: what it was made with, and what it gave.
    type private Kept =
        { Options: LinterOptions
          Source: string
          File: string
          Imported: (string * obj) list
          /// Those of `Imported` its inlined definitions are from (see `inlinedFrom`).
          InlinedFrom: obj list
          /// The linters' runs the compile put off, in a build that puts them off (see `Linters.puttingOff`): what it gave
          /// has none of their reports, and each build given it puts them off again.
          PutOff: Linters.Later list option
          Result: CompileResult }

    /// The compiles kept, by the check each was of, for as long as that check is kept.
    let private kept = System.Runtime.CompilerServices.ConditionalWeakTable<CheckedModule, Kept>()

    /// The checks a compilation has of the modules it imports, by key, in the order it met them; null for one not asked for
    /// yet.
    let private checksOf (imported: (string * Lazy<Result<CheckedModule, 'error>>) list) : (string * obj) list =
        imported
        |> List.map (fun (key, check) ->
            match check with
            | check when not check.IsValueCreated -> key, null
            | check -> (match check.Value with Ok checkedModule -> key, box checkedModule | Error _ -> key, null))

    /// The modules among `checks` that an inlined definition of `checkedModule` is from, which its compile reads the
    /// types of that definition's nodes from.
    let private inlinedFrom (checkedModule: CheckedModule) (checks: (string * obj) list) : obj list =
        let modules = checks |> List.choose (function _, (:? CheckedModule as imported) -> Some imported | _ -> None)
        let from = System.Collections.Generic.HashSet<obj>(HashIdentity.Reference)
        for item in checkedModule.Inlined do
            match item.Kind with
            | Parser.Program.Def (Parser.Program.ValueDef(_, _, _, value)) ->
                modules |> List.tryFind (fun imported -> imported.RawExprTypes.ContainsKey value.Id) |> Option.iter (fun imported -> from.Add imported |> ignore)
            | _ -> ()
        List.ofSeq from

    /// The contexts a module's types have, which a compile that inlines a definition of the module reads (`InlinedTypeDefs`).
    let private contextsOf (check: obj) : (string * TypeDefInfo) list =
        match check with
        | :? CheckedModule as imported -> imported.Typed.TypeDefs |> Map.toList |> List.filter (fun (_, info) -> info.IsContext)
        | _ -> []

    /// Whether a compilation whose checks are `now` gives a compile what one whose checks were `earlier` gave it: each
    /// module is the same check, or is one the compile inlined nothing from, none of `inlined`, whose contexts are as they
    /// were. A file an edit didn't reach, in a package another of whose files was checked again, keeps its compile so. One
    /// that nothing had asked for once the compile was made is one it didn't read, so it is no matter that another program's
    /// compile has asked for it since: the checks of the library's modules are the process's. That moves the module in the
    /// order they are met, too, so where the order has changed they are compared by key.
    let private sameChecks (inlined: obj list) (earlier: (string * obj) list) (now: (string * obj) list) =
        let same (before: obj) (after: obj) =
            isNull before
            || obj.ReferenceEquals(before, after)
            || (not (inlined |> List.exists (fun from -> obj.ReferenceEquals(from, before))) && contextsOf before = contextsOf after)
        earlier.Length = now.Length
        && (if List.forall2 (fun (before, _) (after, _) -> before = after) earlier now then
                List.forall2 (fun (_, before) (_, after) -> same before after) earlier now
            else
                let byKey = dict now
                earlier
                |> List.forall (fun (key, before) ->
                    match byKey.TryGetValue key with
                    | true, after -> same before after
                    | _ -> false))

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
                && sameChecks earlier.InlinedFrom earlier.Imported checks
            match kept.TryGetValue checkedModule with
            | true, earlier when Nanyx.Phases.step "finding a file's kept compile" (fun () -> same earlier) ->
                earlier.PutOff |> Option.iter Linters.putOffToo
                earlier.Result
            | _ ->
                let result, putOff = Nanyx.Phases.step "compiling a checked file" (fun () -> Linters.puttingOffIn afresh)
                // The checks the compile read, which it asks for as it goes: a module that a check offered and nothing
                // had asked for yet is asked for now, and a later build, which finds it asked for, has the same.
                let read = checksOf imported
                kept.AddOrUpdate(
                    checkedModule,
                    { Options = options
                      Source = source
                      File = file
                      Imported = read
                      InlinedFrom = inlinedFrom checkedModule read
                      PutOff = (if puttingOff then Some putOff else None)
                      Result = result })
                result
        | _ -> afresh ()
