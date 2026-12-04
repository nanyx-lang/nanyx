namespace NyxCompiler

open System.IO
open Parser.Program
open Parser.Program.Lexer
open Parser.Program.DataValues

/// What the editor shows on a field's name in a manifest.
type ManifestHover =
    { /// Where the name is written.
      Start: int
      End: int
      /// The field, with the fields it is in, `package.name`.
      Name: string
      /// Its type, as hover writes it, if `nanyx/manifest` declares it: `string`.
      Type: string option
      /// What it is, in Markdown.
      Description: string }

/// Something the editor offers to write at the cursor in a manifest: a field's name, or a tag where a tag goes.
type ManifestCompletion =
    { Label: string
      /// Whether it is a tag, `#error`, rather than a field's name.
      IsTag: bool
      /// A line about it: a rule's title, or a host's setting's default.
      Detail: string option
      /// What it is, in Markdown.
      Description: string option
      /// Where what it replaces starts: what is written of it before the cursor.
      Start: int }

/// The version being written in a manifest's `from = #version(...)`, and the package whose version it is.
type ManifestVersion =
    { /// The package the record, or the table's row, names.
      Package: string
      /// What a version written there replaces: the string written so far, or nothing, at the cursor.
      Start: int
      End: int }

/// Hover and completion in a `.nyxp` manifest, by the fields of `nanyx/manifest`'s types and their doc comments (see
/// `ManifestFields`), as in a literal of a type in a `.nyx` file. A manifest being typed often
/// doesn't read, so both go by its tokens, not by the value `DataValue.read` makes of it: the brackets around the
/// cursor, and the field names before them, say which record or list it is in.
module ManifestEditing =
    /// A record or a list the cursor may be in.
    type private Frame =
        { Shape: ManifestShape
          /// The fields that lead to it from the manifest's own record.
          Path: string list
          /// The index of the token that opens it, or -1 for the manifest's own record, written without brackets.
          Opened: int }

    let private textOf (source: string) (token: Token) = source.Substring(token.Start, token.End - token.Start)

    let private tokensOf (source: string) =
        (Lexer.lex "" source).Tokens |> Array.filter (fun token -> token.Kind <> EndOfFile)

    /// Whether the token at `index` is a field's name: `name =`.
    let private isFieldName (tokens: Token array) (index: int) =
        tokens[index].Kind = Name && index + 1 < tokens.Length && tokens[index + 1].Kind = Equals

    let private severityTags = Manifest.severities |> List.map fst

    /// What the value of the field `name` of a record of `shape` is.
    let private shapeOf (shape: ManifestShape) (name: string) =
        match shape with
        | FieldsOf fields -> fields |> List.tryFind (fun field -> field.Name = name) |> Option.map _.Shape |> Option.defaultValue Plain
        | Severities _ -> TagOf severityTags
        | _ -> Plain

    /// The records and lists that the tokens before `until` leave open, innermost first, and the field of the innermost
    /// whose value comes next, if one's name and `=` are the last thing in it.
    let private framesAt (source: string) (tokens: Token array) (until: int) : Frame list * string option =
        let rec walk index (frames: Frame list) (pending: string option) =
            if index >= until then
                frames, pending
            else
                let top = List.head frames
                match tokens[index].Kind with
                | Name when index + 1 < until && tokens[index + 1].Kind = Equals -> walk (index + 2) frames (Some(textOf source tokens[index]))
                | LeftParen
                | LeftBracket ->
                    let frame =
                        match top.Shape, pending with
                        | ListOf element, _ -> { Shape = element; Path = top.Path; Opened = index }
                        | shape, Some name -> { Shape = shapeOf shape name; Path = top.Path @ [ name ]; Opened = index }
                        // The brackets of the manifest's own record.
                        | shape, None -> { top with Shape = shape; Opened = index }
                    walk (index + 1) (frame :: frames) None
                | RightParen
                | RightBracket -> walk (index + 1) (if frames.Length > 1 then List.tail frames else frames) None
                | Comma -> walk (index + 1) frames None
                | _ -> walk (index + 1) frames pending
        walk 0 [ { Shape = FieldsOf ManifestFields.manifest.Value; Path = []; Opened = -1 } ] None

    /// The fields written in `frame`, by name, each with the index of its name's token.
    let private writtenIn (source: string) (tokens: Token array) (frame: Frame) : (string * int) list =
        let rec scan index depth found =
            if index >= tokens.Length then
                found
            else
                match tokens[index].Kind with
                | LeftParen
                | LeftBracket -> scan (index + 1) (depth + 1) found
                | RightParen
                | RightBracket when depth = 0 -> found
                | RightParen
                | RightBracket -> scan (index + 1) (depth - 1) found
                | Name when depth = 0 && isFieldName tokens index -> scan (index + 1) depth ((textOf source tokens[index], index) :: found)
                | _ -> scan (index + 1) depth found
        scan (frame.Opened + 1) 0 [] |> List.rev

    /// What the rule `rule` is, in Markdown: its title, and its description if it has one.
    let private ruleDescription (rule: Rule) =
        if rule.Description = "" then rule.Title else $"{rule.Title}\n\n{rule.Description}"

    /// What the field named at `offset` in the manifest `source` is, if the name of one the manifest's shape knows is
    /// written there: a field of `nanyx/manifest`'s types, with its type and its doc comment, or a rule a linter's
    /// `settings` set.
    let hoverAt (source: string) (offset: int) : ManifestHover option =
        let tokens = tokensOf source
        tokens
        |> Array.tryFindIndex (fun token -> token.Kind = Name && token.Start <= offset && offset <= token.End)
        |> Option.filter (isFieldName tokens)
        |> Option.bind (fun index ->
            let token = tokens[index]
            let name = textOf source token
            let frame = framesAt source tokens index |> fst |> List.head
            let hover ty description =
                { Start = token.Start; End = token.End; Name = String.concat "." (frame.Path @ [ name ]); Type = ty; Description = description }
            match frame.Shape with
            | FieldsOf fields -> fields |> List.tryFind (fun field -> field.Name = name) |> Option.map (fun field -> hover field.Type field.Description)
            | Severities rules -> rules |> List.tryFind (fun rule -> rule.Id = name) |> Option.map (ruleDescription >> hover None)
            | _ -> None)

    /// Whether `offset` is in a comment or a string of `tokens`, where nothing is offered.
    let private inCommentOrString (tokens: Token array) (offset: int) =
        tokens
        |> Array.exists (fun token ->
            (token.Kind <> Name && token.Start < offset && offset < token.End)
            || Seq.append token.Leading token.Trailing
               |> Seq.exists (fun trivia ->
                   (trivia.Kind = LineComment || trivia.Kind = DocComment || trivia.Kind = BlockComment)
                   && trivia.Start < offset
                   && offset <= trivia.End))

    /// The text of the string written as the value of the field `name` of `frame`, if it has one.
    let private stringIn (source: string) (tokens: Token array) (frame: Frame) (name: string) =
        writtenIn source tokens frame
        |> List.tryFind (fst >> (=) name)
        |> Option.map (fun (_, index) -> index + 2)
        |> Option.filter (fun index -> index < tokens.Length && tokens[index].Kind = StringLiteral)
        |> Option.map (fun index -> (textOf source tokens[index]).Trim('"'))

    /// The text of the string `frame`'s `from` gives as the payload of the tag `tag`, if it is that tag: `../server` in
    /// `from = #path("../server")`.
    let private fromIn (source: string) (tokens: Token array) (frame: Frame) (tag: string) =
        writtenIn source tokens frame
        |> List.tryFind (fst >> (=) "from")
        |> Option.map (fun (_, index) -> index + 2)
        |> Option.filter (fun index ->
            index + 3 < tokens.Length
            && tokens[index].Kind = Hash
            && textOf source tokens[index + 1] = tag
            && tokens[index + 2].Kind = LeftParen
            && tokens[index + 3].Kind = StringLiteral)
        |> Option.map (fun index -> (textOf source tokens[index + 3]).Trim('"'))

    /// Where the line the token `token` is on starts, as an offset: one more than the line break before it, which is -1
    /// on the first line.
    let private lineOf (source: string) (token: Token) =
        if token.Start = 0 then -1 else source.LastIndexOf('\n', token.Start - 1)

    /// The cell `column` of the table row on the line `line`, in the list opened by the token at `opened`: the indices of
    /// the tokens between that row's `column`th and next `|`, empty if the row has no such cell.
    let private cellOf (source: string) (tokens: Token array) (opened: int) (line: int) (column: int) =
        let onLine = [ opened + 1 .. tokens.Length - 1 ] |> List.filter (fun index -> lineOf source tokens[index] = line)
        let bars = onLine |> List.filter (fun index -> tokens[index].Kind = Bar)
        if bars.Length > column + 1 then
            onLine |> List.filter (fun index -> index > bars[column] && index < bars[column + 1])
        else
            []

    /// The package the table row of the token at `at` names, if `at` is in the row's `from` cell: the string in its
    /// `package` cell, by the columns the table's first row, its header, names.
    let private packageOfRow (source: string) (tokens: Token array) (opened: int) (at: int) =
        let row = lineOf source tokens[at]
        let barsBefore = [ opened + 1 .. at - 1 ] |> List.filter (fun index -> tokens[index].Kind = Bar)
        let column = (barsBefore |> List.filter (fun index -> lineOf source tokens[index] = row) |> List.length) - 1
        match barsBefore |> List.tryHead |> Option.map (fun index -> lineOf source tokens[index]) with
        | Some header when header <> row && column >= 0 ->
            let named name index =
                match cellOf source tokens opened header index with
                | [ cell ] -> tokens[cell].Kind = Name && textOf source tokens[cell] = name
                | _ -> false
            let columns = (barsBefore |> List.filter (fun index -> lineOf source tokens[index] = header) |> List.length) - 1
            [ 0 .. columns - 1 ]
            |> List.tryFind (fun index -> named "from" column && named "package" index)
            |> Option.bind (fun index ->
                match cellOf source tokens opened row index with
                | [ cell ] when tokens[cell].Kind = StringLiteral -> Some((textOf source tokens[cell]).Trim('"'))
                | _ -> None)
        | _ -> None

    /// The version being written at `offset` in the manifest `source`, if the cursor is in the brackets of a `from`'s
    /// `#version(...)`, before a string or in it, and the package whose version it is: the one the same record's
    /// `package` names, or the same row's, in a table.
    let versionAt (source: string) (offset: int) : ManifestVersion option =
        let tokens = tokensOf source
        let closed (token: Token) =
            let text = textOf source token
            text.Length >= 2 && text.EndsWith '"'
        let inString =
            tokens
            |> Array.tryFindIndex (fun token -> token.Kind = StringLiteral && token.Start < offset && (offset < token.End || not (closed token)))
        let paren =
            match inString with
            | Some index -> Some(index - 1)
            | None -> tokens |> Array.tryFindIndexBack (fun token -> token.End <= offset)
        match paren with
        | Some paren when
            paren >= 2
            && tokens[paren].Kind = LeftParen
            && tokens[paren - 1].Kind = Name
            && textOf source tokens[paren - 1] = "version"
            && tokens[paren - 2].Kind = Hash
            ->
            let hash = paren - 2
            let frames, pending = framesAt source tokens hash
            let frame = List.head frames
            let package =
                match frame.Shape with
                | ListOf _ when frame.Opened >= 0 -> packageOfRow source tokens frame.Opened hash
                | ListOf _ -> None
                | _ when pending = Some "from" -> stringIn source tokens frame "package"
                | _ -> None
            let start, finish =
                match inString with
                | Some index when closed tokens[index] -> tokens[index].Start, tokens[index].End
                | Some index -> tokens[index].Start, offset
                | None -> offset, offset
            package |> Option.map (fun package -> { Package = package; Start = start; End = finish })
        | _ -> None

    /// A value as a manifest writes it, for a setting's default.
    let private written (value: DataValue) =
        match value.Data with
        | DataString text -> $"\"{text}\""
        | _ -> DataValue.describe value

    /// The fields a record of `frame`'s shape may have that it doesn't have yet, but for the one whose name is the
    /// token at `typing`, if the cursor is in one: a host's settings are those of the host the record around them names,
    /// read from `store` relative to the manifest at `path`.
    let private fieldsFor (store: PackageStore) (path: string) (source: string) (tokens: Token array) (frames: Frame list) (typing: int option) =
        let frame = List.head frames
        let present = writtenIn source tokens frame |> List.filter (fun (_, index) -> Some index <> typing) |> List.map fst
        let field name detail description =
            { Label = name; IsTag = false; Detail = detail; Description = description; Start = 0 }
        let offered =
            match frame.Shape, frames with
            | FieldsOf fields, _ -> fields |> List.map (fun field -> field.Name, field.Type, Some field.Description |> Option.filter ((<>) ""))
            | Severities rules, _ -> rules |> List.map (fun rule -> rule.Id, Some rule.Title, Some(ruleDescription rule))
            | SettingsOfHost, _ :: host :: _ ->
                match stringIn source tokens host "package" with
                | Some package when path <> "" ->
                    let root = Path.GetDirectoryName path
                    Package.hostNamed store root package (fromIn source tokens host "path") (fromIn source tokens host "version")
                    |> Option.map (fun found -> found.Settings |> List.map (fun setting -> setting.Name, Some $"{setting.Name} = {written setting.Value}", None))
                    |> Option.defaultValue []
                | _ -> []
            | _ -> []
        offered |> List.filter (fun (name, _, _) -> not (List.contains name present)) |> List.map (fun (name, detail, description) -> field name detail description)

    /// What can be written at `offset` in the manifest `source`, at `path` (empty for one not on disk): where a field's
    /// name goes, the fields the record there may have and doesn't yet, a host's settings in its `settings`; where a tag
    /// goes, the tags. Nothing in a comment or a string, or where neither goes.
    let completionsAt (store: PackageStore) (path: string) (source: string) (offset: int) : ManifestCompletion list =
        let tokens = tokensOf source
        if inCommentOrString tokens offset then
            []
        else
            // The name being typed, if the cursor is in or just after one, and the `#` of a tag being typed.
            let typing = tokens |> Array.tryFindIndex (fun token -> token.Kind = Name && token.Start < offset && offset <= token.End)
            let wordStart = typing |> Option.map (fun index -> tokens[index].Start) |> Option.defaultValue offset
            let hash = tokens |> Array.tryFindIndex (fun token -> token.Kind = Hash && token.End = wordStart)
            let start = hash |> Option.map (fun index -> tokens[index].Start) |> Option.defaultValue wordStart
            let previous = tokens |> Array.tryFindIndexBack (fun token -> token.End <= start)
            let frames, pending = framesAt source tokens (previous |> Option.map ((+) 1) |> Option.defaultValue 0)
            let top = List.head frames
            let atStart (item: ManifestCompletion) = { item with Start = start }
            match previous |> Option.map (fun index -> tokens[index]) with
            | Some token when token.Kind = Equals ->
                match pending |> Option.map (shapeOf top.Shape) with
                | Some(TagOf tags) ->
                    tags |> List.map (fun tag -> atStart { Label = $"#{tag}"; IsTag = true; Detail = None; Description = None; Start = 0 })
                | _ -> []
            | _ when hash.IsSome -> []
            | previousToken ->
                let onNewLine (token: Token) = source.LastIndexOf('\n', max 0 (start - 1)) >= token.End
                let fieldGoes =
                    match previousToken with
                    | None -> true
                    | Some token -> token.Kind = LeftParen || token.Kind = Comma || onNewLine token
                match top.Shape with
                | ListOf _ -> []
                | _ when fieldGoes -> fieldsFor store path source tokens frames typing |> List.map atStart
                | _ -> []
