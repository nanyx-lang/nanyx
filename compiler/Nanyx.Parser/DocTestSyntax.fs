namespace Parser.Program

/// The names of the defs a test build makes of the tests in doc comments (see `NyxCompiler.DocTests`): `__doc0`,
/// `__doc1` and so on, which no source can write. A crash's stack names such a frame as its test is named, `example 1`.
module DocTestSyntax =
    let private prefix = "__doc"

    /// The name of the def that runs the doc test at `position`, from 0, among those of its file.
    let definition (position: int) = $"{prefix}{position}"

    /// Whether `name` is the name of such a def, as its module writes it or as the backend knows it,
    /// `tested/shapes:__doc1` (see `Nanyx.Name`).
    let isDefinition (name: string) =
        let own = Nanyx.Name.definitionIn name
        own.StartsWith prefix && own.Length > prefix.Length && Seq.forall System.Char.IsDigit (own.Substring prefix.Length)
