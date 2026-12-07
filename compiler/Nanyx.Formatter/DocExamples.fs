/// The examples in doc comments: the code of a block fenced ```` ```nanyx ```` in a doc comment, a test, a fragment or a
/// plain one, is formatted as the formatter formats a file, so that an example reads as code written beside it would.
module internal Nanyx.Formatter.DocExamples

open System
open Parser.Program

/// Whether `line`, a line of a doc comment, opens a block of Nanyx code: ```` ```nanyx ````, with anything after it.
let private opens (line: string) =
    let trimmed = line.Trim()
    trimmed = "```nanyx" || trimmed.StartsWith "```nanyx "

/// How many spaces `line` starts with.
let private indentOf (line: string) = line.Length - line.TrimStart(' ').Length

/// `lines`, the continuation lines of a doc comment, with the code of each block fenced ```` ```nanyx ```` in them as
/// `format` gives it, indented as its fence is; a block `format` gives nothing for, as one that doesn't parse, or that
/// has no closing fence, is left as it is.
let rec private formatBlocks (format: string -> string option) (lines: string list) : string list =
    match lines with
    | [] -> []
    | fence :: rest when opens fence ->
        let indent = indentOf fence
        match rest |> List.tryFindIndex (fun line -> line.Trim() = "```") with
        | None -> lines
        | Some closing ->
            let code = rest |> List.take closing
            let after = rest |> List.skip closing
            let unindented = code |> List.map (fun line -> if line.Length >= indent then line.Substring indent else line.TrimStart())
            let formatted =
                if unindented |> List.forall String.IsNullOrWhiteSpace then None
                else format (String.concat "\n" unindented)
            let code =
                match formatted with
                | Some text ->
                    text.TrimEnd('\n').Split('\n')
                    |> List.ofArray
                    |> List.map (fun line -> if line = "" then "" else String(' ', indent) + line)
                | None -> code
            fence :: code @ formatBlocks format after
    | line :: rest -> line :: formatBlocks format rest

/// `written`, a doc comment as written, from its `--|`, with the code of each of its blocks fenced ```` ```nanyx ````
/// as `format`, which formats a file's text, gives it. The comment is given back as written when no block changes.
let formatted (format: string -> string option) (written: string) : string =
    let first, rest = DocComments.lines written
    if not (rest |> List.exists opens) then written
    else
        let rest' = formatBlocks format rest
        if rest' = rest then written
        else
            let firstLine = if first.Length = 0 then "--|" else "--| " + first
            firstLine :: (rest' |> List.map (fun line -> if line.Length = 0 then line else "  " + line)) |> String.concat "\n"
