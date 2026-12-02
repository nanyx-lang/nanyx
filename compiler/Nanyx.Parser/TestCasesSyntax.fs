namespace Parser.Program

/// The names of the defs that run a test marked `@test(#cases(rows))` with one of its rows (see
/// `NyxCompiler.TestCases.helper`): `__cases0`, `__cases1` and so on, which no source can write. A crash's stack leaves
/// them out, as it leaves out the frames that run any test.
module TestCasesSyntax =
    let private prefix = "__cases"

    /// The name of the def that runs the module's test at `position`, among its tests, with one of its rows.
    let helper (position: int) = $"{prefix}{position}"

    /// Whether `name` is the name of such a def, or of the def the backend made of it, as a test build's root names
    /// it, `__test0___cases1` (see `TestRootSyntax`).
    let isHelper (name: string) =
        match name with
        | TestRootSyntax.Aliased inner -> inner.StartsWith prefix
        | _ -> name.StartsWith prefix
