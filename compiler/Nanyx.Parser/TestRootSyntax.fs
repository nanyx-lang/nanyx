namespace Parser.Program

/// The names a test build's root gives the modules it imports (see `NyxCompiler.Package.testRootSource`): `__test0`,
/// `__test1` and so on, which no source can write. The root's own text calls a module's tests by them; the backend
/// knows each def the root imports by its one name, whatever the alias (see `Nanyx.Name`).
module TestRootSyntax =
    let private prefix = "__test"

    /// The alias of the root's import at `index`.
    let alias (index: int) = $"{prefix}{index}"
