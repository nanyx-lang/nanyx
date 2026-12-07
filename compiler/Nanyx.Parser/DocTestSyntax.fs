namespace Parser.Program

/// The names of the defs a test build makes of the tests in doc comments (see `NyxCompiler.DocTests`): `__doc0`,
/// `__doc1` and so on, which no source can write. A crash's stack names such a frame as its test is named, `example 1`.
module DocTestSyntax =
    let private prefix = "__doc"

    /// The name of the def that runs the doc test at `position`, from 0, among those of its file.
    let definition (position: int) = $"{prefix}{position}"

    /// Whether `name` is the name of such a def, or of the def the backend made of it, as a test build's root names
    /// it, `__test0___doc1` (see `TestRootSyntax`).
    let isDefinition (name: string) =
        let isOwn (name: string) =
            name.StartsWith prefix && name.Length > prefix.Length && Seq.forall System.Char.IsDigit (name.Substring prefix.Length)
        match name with
        | TestRootSyntax.Aliased inner -> isOwn inner
        | _ -> isOwn name
