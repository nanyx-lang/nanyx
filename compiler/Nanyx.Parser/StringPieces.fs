namespace Parser.Program

open System
open System.Text

/// The pieces a string is written in, and the text each holds. A string with no holes is one piece; one with holes is a
/// piece up to its first hole, with the `{` that opens it, one between each two holes, from the `}` before to the `{`
/// after, and one from its last hole's `}` to its closing quotes (see `Lexer.TokenKind`).
///
/// A string opened by three or more quotes, `"""` or `'''`, is triple-quoted, as C#'s raw string literals are. As many
/// quotes close it as open it, so `""""` can hold a run of three, and it has no escapes. It is single-line,
/// `"""text"""`, or multi-line: its opening quotes end their line, its closing quotes start one, and the indentation
/// before the closing quotes is trimmed from every line between them. The line break after the opening quotes and the
/// one before the closing quotes aren't part of its text, and its line breaks are `\n`, however the file writes them.
/// A `"""` string has holes, opened by `{`, as a `"` string has; a `'''` string is raw. The lexer reports the mistakes
/// in one (see `ParseErrorKind`).
module StringPieces =
    /// The length of the run of the character at `i` of `text`, if it is a quote, that starts there: 0 if it isn't one.
    let quoteRun (text: string) (i: int) : int =
        if i >= text.Length || (text[i] <> '"' && text[i] <> '\'') then 0
        else
            let mutable j = i
            while j < text.Length && text[j] = text[i] do
                j <- j + 1
            j - i

    /// How many quotes the string written at the start of `written` opens with: three or more for a triple-quoted
    /// string, and one for any other.
    let opening (written: string) : int =
        match quoteRun written 0 with
        | run when run >= 3 -> run
        | _ -> 1

    /// Whether the string written at the start of `written` is triple-quoted.
    let isTripleQuoted (written: string) = opening written >= 3

    /// Whether only spaces and tabs are in `text` from `start` to `finish`.
    let isBlank (text: string) (start: int) (finish: int) =
        seq { start .. finish - 1 } |> Seq.forall (fun i -> text[i] = ' ' || text[i] = '\t')

    /// Where the text of each of `pieces`, a string's pieces as they are written, first to last, starts and ends in it:
    /// after its opening quotes or its `}`, and before its `{` or its closing quotes, if it has them.
    let bounds (pieces: string list) : (int * int) list =
        let quotes = opening pieces.Head
        let quote = pieces.Head[0]
        let last = pieces.Length - 1
        pieces
        |> List.mapi (fun index (piece: string) ->
            let start = min piece.Length (if index = 0 then quotes else 1)
            let closing =
                if index < last then 1
                elif piece.Length - start >= quotes && piece.EndsWith(String(quote, quotes), StringComparison.Ordinal) then quotes
                else 0
            start, max start (piece.Length - closing))

    /// The text each of `pieces`, a triple-quoted string's pieces as they are written, first to last, holds: for a
    /// multi-line string, without its first and last lines and with the indentation before its closing quotes trimmed
    /// from each line. A line indented less than the closing quotes, which the lexer reports, is trimmed of what
    /// indentation it has if it has nothing else.
    let tripleQuotedTexts (pieces: string list) : string list =
        let texts = List.map2 (fun (piece: string) (start, finish) -> piece.Substring(start, finish - start)) pieces (bounds pieces)
        let first = texts.Head
        let firstBreak = first.IndexOf '\n'
        let multiLine = firstBreak >= 0 && isBlank first 0 (if firstBreak > 0 && first[firstBreak - 1] = '\r' then firstBreak - 1 else firstBreak)
        if not multiLine then texts
        else
            let lastText = List.last texts
            let lastBreak = lastText.LastIndexOf '\n'
            let indent =
                if lastBreak >= 0 && isBlank lastText (lastBreak + 1) lastText.Length then lastText.Substring(lastBreak + 1) else ""
            let last = texts.Length - 1
            texts
            |> List.mapi (fun index (text: string) ->
                let start = if index = 0 then firstBreak + 1 else 0
                let finish =
                    if index < last || lastBreak < 0 then text.Length
                    elif lastBreak > 0 && text[lastBreak - 1] = '\r' then lastBreak - 1
                    else lastBreak
                let out = StringBuilder()
                let mutable i = start
                // A piece after a hole starts partway through a line.
                let mutable lineStart = index = 0
                while i < finish do
                    if lineStart then
                        lineStart <- false
                        let lineEnd = match text.IndexOfAny([| '\r'; '\n' |], i) with -1 -> finish | found -> min found finish
                        if String.CompareOrdinal(text, i, indent, 0, indent.Length) = 0 && i + indent.Length <= lineEnd then
                            i <- i + indent.Length
                        elif isBlank text i lineEnd then
                            i <- lineEnd
                    if i < finish then
                        match text[i] with
                        | '\r' when i + 1 < finish && text[i + 1] = '\n' -> ()
                        | '\r'
                        | '\n' ->
                            out.Append '\n' |> ignore
                            lineStart <- true
                        | c -> out.Append c |> ignore
                        i <- i + 1
                out.ToString())
