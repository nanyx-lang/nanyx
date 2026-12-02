/// Where an editor can fold a file, from its parse alone, so a file with type errors folds as well as one without: runs
/// of imports, comments, and the code that spans lines.
module NyxCompiler.Folding

open Parser.Program

/// What a fold holds, which an editor can fold all of at once ("Fold all imports").
type FoldKind =
    | Imports
    | Comment
    | Code

/// A fold: the offsets of its first character and its last, which may be the line break before a closing bracket that
/// stays in sight, what it holds, and the text to show in its place when it is folded, if not the editor's own.
type Fold = { Start: int; Last: int; Kind: FoldKind; Collapsed: string option }

/// The offset each line of `source` starts at.
let private lineStarts (source: string) =
    [| yield 0
       for index in 0 .. source.Length - 1 do
           if source[index] = '\n' then yield index + 1 |]

/// The line of `offset`, given where each line starts.
let private lineOf (starts: int array) (offset: int) =
    match System.Array.BinarySearch(starts, offset) with
    | found when found >= 0 -> found
    | insertAt -> ~~~insertAt - 1

/// The last offset of a span that ends at `finish`, leaving a closing bracket that starts its line out, so that it stays
/// in sight when the rest is folded: the line break before it.
let private lastOf (source: string) (starts: int array) (finish: int) =
    let last = max 0 (min (source.Length - 1) (finish - 1))
    let lineStart = starts[lineOf starts last]
    let closesAlone =
        (source[last] = '}' || source[last] = ']' || source[last] = ')')
        && source.Substring(lineStart, last - lineStart).Trim() = ""
    if closesAlone && lineStart > 0 then lineStart - 1 else last

/// The first sentence of a doc comment written as `text`, from its `--|`: up to the first full stop followed by a space
/// or the end of the comment, its lines joined by spaces.
let private firstSentence (text: string) =
    let joined =
        text.Substring(min text.Length 3).Split('\n')
        |> Array.map (fun line -> line.Trim())
        |> Array.filter (fun line -> line <> "")
        |> String.concat " "
    let stop =
        Seq.init joined.Length id
        |> Seq.tryFind (fun index -> joined[index] = '.' && (index + 1 = joined.Length || joined[index + 1] = ' '))
    match stop with
    | Some index -> "--| " + joined.Substring(0, index + 1)
    | None -> "--| " + joined

/// The span of a match arm, from its first pattern to the end of its value.
let private armSpan ((patterns, value): MatchArm) =
    match patterns with
    | first :: _ when not (SourceSpan.isNone first.Span) -> Some (first.Span.Start, value.Span.End)
    | _ -> None

/// The code that folds in `expr`, not in the expressions inside it: a match and each of its arms, a lambda, a record or
/// list literal (a table literal is one), and a string, each as its start and end offsets.
let private foldedIn (expr: Expression) : (int * int) list =
    match expr.Kind with
    | Match(_, arms) -> (expr.Span.Start, expr.Span.End) :: List.choose armSpan arms
    | Lambda _
    | RecordExpr _
    | ListExpr _
    | LiteralExpr(StringLit _)
    | InterpolatedString _ -> [ expr.Span.Start, expr.Span.End ]
    | _ -> []

/// The runs of imports among `items`, those of each `module name =` block among them too, each as the span from its
/// first import to its last.
let rec private importRuns (items: TopLevelItem list) : (int * int) list =
    let isImport (item: TopLevelItem) =
        match item.Kind with
        | Import _
        | ReExport _ -> true
        | _ -> false
    let runs =
        items
        |> List.fold
            (fun (runs, current) item ->
                match isImport item, current with
                | true, Some (start, _) -> runs, Some (start, item.Span.End)
                | true, None -> runs, Some (item.Span.Start, item.Span.End)
                | false, Some run -> run :: runs, None
                | false, None -> runs, None)
            ([], None)
        |> fun (runs, current) -> List.rev (Option.toList current @ runs)
    let inBlocks = items |> List.collect (fun item -> match item.Kind with ModuleBlock(_, inner) -> importRuns inner | _ -> [])
    runs @ inBlocks

/// The top-level defs, types and `module name =` blocks among `items`, and those inside each block.
let rec private topLevelSpans (items: TopLevelItem list) : (int * int) list =
    items
    |> List.collect (fun item ->
        match item.Kind with
        | Def _ -> [ item.Span.Start, item.Span.End ]
        | ModuleBlock(_, inner) -> (item.Span.Start, item.Span.End) :: topLevelSpans inner
        | _ -> [])

/// The comments among `trivia` that fold: a doc comment of several lines, shown folded as its first sentence; a block
/// comment; and a run of two or more comments each on a line of its own, on consecutive lines.
let private commentFolds (starts: int array) (trivia: Trivia list) : Fold list =
    let ownLine =
        trivia
        |> List.choose (function
            | LineComment(_, false, span) -> Some span
            | _ -> None)
    let runs =
        ownLine
        |> List.fold
            (fun runs (span: SourceSpan) ->
                match runs with
                | (first: SourceSpan, last: SourceSpan) :: rest when lineOf starts span.Start = lineOf starts (last.End - 1) + 1 -> (first, span) :: rest
                | _ -> (span, span) :: runs)
            []
        |> List.rev
        |> List.map (fun (first, last) -> { Start = first.Start; Last = last.End - 1; Kind = Comment; Collapsed = None })
    let docs =
        trivia
        |> List.choose (function
            | DocLineComment(text, span) -> Some { Start = span.Start; Last = span.End - 1; Kind = Comment; Collapsed = Some (firstSentence text) }
            | _ -> None)
    runs @ docs

/// Where the file at `file`, whose text is `source`, folds, in the order of where each fold starts. Of folds that start
/// on the same line, only the one that reaches furthest is kept, as an editor folds only one there; and one that ends on
/// the line it starts on folds nothing, and is left out. `None` when the source does not parse.
let ofSource (file: string) (source: string) : Fold list option =
    match parseModuleWithTrivia file source with
    | Ok parsed ->
        let text = parsed.Source
        let starts = lineStarts text
        let code (start, finish) = { Start = start; Last = lastOf text starts finish; Kind = Code; Collapsed = None }
        let imports = importRuns parsed.Items |> List.map (fun (start, finish) -> { Start = start; Last = finish - 1; Kind = Imports; Collapsed = None })
        let codeFolds =
            topLevelSpans parsed.Items @ (Hover.allExpressions parsed.Items |> List.collect foldedIn)
            |> List.filter (fun (start, finish) -> finish > start)
            |> List.map code
        imports @ commentFolds starts parsed.Trivia @ codeFolds
        |> List.filter (fun fold -> fold.Start >= 0 && fold.Last < text.Length && lineOf starts fold.Last > lineOf starts fold.Start)
        |> List.sortBy (fun fold -> lineOf starts fold.Start, -(lineOf starts fold.Last))
        |> List.distinctBy (fun fold -> lineOf starts fold.Start)
        |> Some
    | Error _ -> None
