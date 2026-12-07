/// The text of the module the formatter prints, and what it reads there that the syntax tree does not keep.
module internal Nanyx.Formatter.SourceText

open System
open System.Text.RegularExpressions
open Parser.Program

/// Queries on `source`, the text of the module being formatted.
type SourceText(source: string) =
    let lines = LineTable(source)

    let valid (span: SourceSpan) =
        not (SourceSpan.isNone span) && span.Start <= span.End && span.End <= source.Length

    let startsWith (span: SourceSpan) (s: string) =
        valid span && span.Start + s.Length <= source.Length && String.CompareOrdinal(source, span.Start, s, 0, s.Length) = 0

    let pipedMatchAt (e: Expression) (value: Expression) =
        if not (valid e.Span && valid value.Span) || startsWith e.Span "match" then
            None
        else
            let mutable i = value.Span.End
            while i < e.Span.End && (Char.IsWhiteSpace source[i] || source[i] = ')') do
                i <- i + 1
            if i + 6 <= source.Length && String.CompareOrdinal(source, i, "\\match", 0, 6) = 0 then Some i else None

    /// The line `offset` is on, counted from 0.
    member _.LineOf offset = lines.LineOf offset

    /// The offset of the end of the line `offset` is on.
    member _.LineEnd offset = lines.End(lines.LineOf offset)

    /// The offset of the start of the line `offset` is on.
    member _.LineStart offset = lines.Start(lines.LineOf offset)

    /// Whether `span` is a span of the source.
    member _.Valid (span: SourceSpan) = valid span

    /// Whether the text at `span` starts with `s`.
    member _.StartsWith (span: SourceSpan) (s: string) = startsWith span s

    /// Whether the list at `span` is written as a table (see `TableSyntax`).
    member _.IsTable (span: SourceSpan) = valid span && TableSyntax.startsAt source span.Start

    /// The field names of the header of the table at `span`, as they are written.
    member _.TableHeader (span: SourceSpan) = TableSyntax.headerAt source span.Start

    /// The character at `offset`, or `'\000'` outside the source.
    member _.CharAt offset = if offset >= 0 && offset < source.Length then source[offset] else '\000'
    /// The offsets between `start` and `finish` where `word` is written as a word of its own, in order.
    member _.WordOffsets (word: string) (start: int) (finish: int) =
        let isWordChar i = i >= 0 && i < source.Length && (Char.IsLetterOrDigit source[i] || source[i] = '_')
        [ let mutable i = max 0 start
          while i >= 0 && i + word.Length <= min finish source.Length do
              let found = source.IndexOf(word, i, min finish source.Length - i, StringComparison.Ordinal)
              if found < 0 then i <- -1
              else
                  if not (isWordChar (found - 1)) && not (isWordChar (found + word.Length)) then yield found
                  i <- found + 1 ]

    /// The first character at or after `offset` that is not whitespace.
    member _.NextChar offset =
        let mutable i = offset
        while i < source.Length && Char.IsWhiteSpace source[i] do
            i <- i + 1
        if i >= 0 && i < source.Length then source[i] else '\000'

    /// Whether a line break comes after `offset` before anything but spaces: whether the bracket before `offset` ends
    /// its line.
    member _.LineBreakAt offset =
        let mutable i = offset
        while i >= 0 && i < source.Length && (source[i] = ' ' || source[i] = '\t') do
            i <- i + 1
        i >= 0 && i < source.Length && (source[i] = '\n' || source[i] = '\r')

    /// The last character before `offset` that is not whitespace.
    member _.PreviousChar offset =
        let mutable i = offset - 1
        while i >= 0 && i < source.Length && Char.IsWhiteSpace source[i] do
            i <- i - 1
        if i >= 0 && i < source.Length then source[i] else '\000'

    /// Whether the only text between the offsets `finish`, where a statement ends, and `start`, where the next one
    /// starts, is a `;` and spaces: whether they were written on one line, separated by `;`.
    member _.SemicolonBetween (finish: int) (start: int) =
        0 <= finish && finish < start && start <= source.Length && source.Substring(finish, start - finish).Trim(' ', '\t') = ";"

    /// The text of a double-quoted string that starts at `start` in the source, as it is written there, escapes and all:
    /// up to the next `"` or `{` that is not escaped. The parser decodes escapes, so where that is not found, or does
    /// not stand for `decoded`, the text is written with escapes of its own.
    member _.WrittenStringText (start: int option) (decoded: string) =
        let written =
            start
            |> Option.bind (fun start ->
                let mutable i = start
                while i < source.Length && source[i] <> '"' && source[i] <> '{' do
                    i <-
                        if source[i] <> '\\' then i + 1
                        // `\u{...}` runs to its `}`.
                        elif String.CompareOrdinal(source, i + 1, "u{", 0, 2) = 0 && source.IndexOf('}', i) > i then source.IndexOf('}', i) + 1
                        else i + 2
                let raw = source.Substring(start, min i source.Length - start)
                if StringEscapes.decode raw = Some decoded then Some raw else None)
        Doc.textOrVerbatim (written |> Option.defaultWith (fun () -> StringEscapes.escape decoded))

    /// Where the text after the interpolation hole `value` starts: past the `}` that closes the hole.
    member _.AfterHole (value: Expression) =
        let mutable i = value.Span.End
        while valid value.Span && i < source.Length && Char.IsWhiteSpace source[i] do
            i <- i + 1
        if valid value.Span && i < source.Length && source[i] = '}' then Some (i + 1) else None

    /// Where the `\match` is, if the match `e` on `value` was written `value \match | ...`, rather than `match value | ...`.
    member _.PipedMatchAt (e: Expression) (value: Expression) = pipedMatchAt e value

    member _.IsPipedMatch (e: Expression) (value: Expression) = (pipedMatchAt e value).IsSome

    /// The pattern of a destructuring def as written, from after `def` to the `=` outside any brackets, with its
    /// spacing made regular. It keeps the form it was written in: `def (x, y) =` or `def x, y =`. A name in backticks
    /// is kept as it is written, spaces, brackets and all.
    member _.WrittenPattern (span: SourceSpan) =
        if not (valid span) then
            None
        else
            let defAt = source.IndexOf("def", span.Start, StringComparison.Ordinal)
            if defAt < 0 || defAt >= span.End then
                None
            else
                let startAt = defAt + 3
                let mutable depth = 0
                let mutable inBackticks = false
                let mutable equalsAt = -1
                let mutable i = startAt
                while equalsAt < 0 && i < span.End do
                    match source[i] with
                    | '`' -> inBackticks <- not inBackticks
                    | _ when inBackticks -> ()
                    | '(' -> depth <- depth + 1
                    | ')' -> depth <- depth - 1
                    | '=' when depth = 0 -> equalsAt <- i
                    | _ -> ()
                    i <- i + 1
                if equalsAt < 0 then
                    None
                else
                    let regular (m: Match) = if m.Value.StartsWith "`" then m.Value elif m.Value = "," then ", " else ""
                    Some(Regex.Replace(source.Substring(startAt, equalsAt - startAt), @"`[^`]*`|\s+|,", MatchEvaluator regular))
