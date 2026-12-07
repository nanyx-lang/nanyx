/// Printing a triple-quoted string (see `StringPieces`): as it is written, with its holes laid out as the rest of the
/// module's code is, and, for one across lines, its lines in line with its opening quotes where they start a line, or
/// else one step further in than the line they are on, keeping each line's indentation relative to its closing quotes,
/// so its text is the same.
module internal Nanyx.Formatter.StringPrinter

open Parser.Program

/// The triple-quoted string written at `start` to `finish` of `source`, with `holes`, the doc of each of its holes, with
/// its braces, in order, and `indentSize`, the spaces each level of indentation adds.
let tripleQuoted (indentSize: int) (source: string) (start: int) (finish: int) (holes: Doc list) : Doc =
    // The string's pieces, as the lexer reads them alone.
    let written = source.Substring(start, finish - start)
    let pieces =
        (Lexer.lex "" written).Tokens
        |> Array.filter (fun token -> token.Kind = Lexer.StringLiteral || token.Kind = Lexer.StringStart || token.Kind = Lexer.StringMiddle || token.Kind = Lexer.StringEnd)
        |> Array.map (fun token -> written.Substring(token.Start, token.End - token.Start))
        |> List.ofArray
    let texts = StringPieces.tripleQuotedTexts pieces
    let first = pieces.Head
    let firstBreak = first.IndexOf '\n'
    let quotes = StringPieces.opening first
    let multiLine = firstBreak >= 0 && StringPieces.isBlank first quotes firstBreak
    let holeAfter index = if index < holes.Length then holes[index] else Doc.empty
    let delimiter = Doc.text (first.Substring(0, quotes))
    if pieces.Length <> holes.Length + 1 then Doc.textOrVerbatim written
    elif not multiLine then
        // A single-line string's texts are written as they are, with its holes between them.
        Doc.concat [ delimiter; Doc.concat (texts |> List.mapi (fun index text -> Doc.concat [ Doc.text text; holeAfter index ])); delimiter ]
    else
        let lines =
            texts
            |> List.mapi (fun index (text: string) ->
                // A line that ends in spaces is written verbatim, so the line break after it keeps them (#3735).
                let line (written: string) = if written.EndsWith ' ' then Doc.Verbatim written else Doc.text written
                let lines = text.Split '\n' |> List.ofArray |> List.map line
                Doc.concat [ Doc.join Doc.hardLine lines; holeAfter index ])
        let content = if texts = [ "" ] then [] else [ Doc.hardLine; Doc.concat lines ]
        let rest = Doc.concat (content @ [ Doc.hardLine; delimiter ])
        Doc.IfLineStart(Doc.concat [ delimiter; rest ], Doc.concat [ delimiter; Doc.nest indentSize rest ])
