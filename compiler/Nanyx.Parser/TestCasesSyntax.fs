namespace Parser.Program

/// The names of the defs that run a test marked `@test(#cases(rows))` with one of its rows (see
/// `NyxCompiler.TestCases.helper`): `__cases0`, `__cases1` and so on, which no source can write. A crash's stack leaves
/// them out, as it leaves out the frames that run any test.
module TestCasesSyntax =
    let private prefix = "__cases"

    /// The name of the def that runs the module's test at `position`, among its tests, with one of its rows.
    let helper (position: int) = $"{prefix}{position}"

    /// Whether `name` is the name of such a def, as its module writes it or as the backend knows it,
    /// `tested/shapes:__cases1` (see `Nanyx.Name`).
    let isHelper (name: string) = (Nanyx.Name.definitionIn name).StartsWith prefix
