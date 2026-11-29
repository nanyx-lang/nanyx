namespace Parser.Program

/// How a table literal is written: a list whose `[` is followed by the `|` of its header row, straight after it or on
/// a later line (see `DescentExpressions.table`). No list's item starts with `|`, so that says it is a table. The
/// parser, the formatter and the refactoring between a table and a list of records all read it here.
module TableSyntax =
    /// Whether the `[` at `bracket` in `source` starts a table: the first character after it that isn't whitespace is
    /// a `|`.
    let startsAt (source: string) (bracket: int) : bool =
        let mutable i = bracket + 1
        while i < source.Length && System.Char.IsWhiteSpace source[i] do
            i <- i + 1
        bracket < source.Length && source[bracket] = '[' && i < source.Length && source[i] = '|'
