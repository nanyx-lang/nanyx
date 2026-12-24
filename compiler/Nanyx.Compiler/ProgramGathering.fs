namespace NyxCompiler

open Parser.Program

/// The program a module is the root of, gathered from the modules it reaches (see Stages 1 and 2, in steps, in The
/// compiler's architecture): what each module says of itself, put together, in place of what each import carried of
/// the modules behind it.
module internal ProgramGathering =

    /// The definitions of the modules reached through `imports`, the modules a module merged (see
    /// `CheckedModule.Imports`), as a program holds them (see `ModuleLinking.ownProgramItems`): each module's after
    /// those of the modules it imports, in the order it imports them, and each module's once. So their order is the
    /// program's alone to say, whatever was checked first: the prelude's come first, since every module imports it
    /// first. `checkedAt` gives a module by its `originKey`, and `key` is the module that asks, which is not among them.
    let items (checkedAt: string -> CheckedModule option) (key: string) (imports: string list) : TopLevelItem list =
        let visited = System.Collections.Generic.HashSet<string>([ key ])
        let gathered = ResizeArray<TopLevelItem>()
        let rec visit (imported: string) =
            if visited.Add imported then
                match checkedAt imported with
                | Some checkedModule ->
                    for further in checkedModule.Imports do visit further
                    gathered.AddRange(ModuleLinking.ownProgramItems checkedModule)
                | None -> ()
        for imported in imports do visit imported
        List.ofSeq gathered