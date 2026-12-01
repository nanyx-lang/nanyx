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

    /// The names of the header row of the table whose `[` is at `bracket` in `source`, as they are written. A row's
    /// record has only the fields its cells give (a blank cell leaves its field out), so the header is read here.
    let headerAt (source: string) (bracket: int) : string list =
        let mutable i = bracket + 1
        while i < source.Length && System.Char.IsWhiteSpace source[i] do
            i <- i + 1
        let names = ResizeArray()
        let mutable cellStart = i + 1
        i <- i + 1
        while i < source.Length && source[i] <> '\n' && source[i] <> '\r' do
            match source[i] with
            | '`' ->
                i <- i + 1
                while i < source.Length && source[i] <> '`' && source[i] <> '\n' do
                    i <- i + 1
                i <- i + 1
            | '|' ->
                names.Add(source.Substring(cellStart, i - cellStart).Trim())
                cellStart <- i + 1
                i <- i + 1
            | _ -> i <- i + 1
        List.ofSeq names
