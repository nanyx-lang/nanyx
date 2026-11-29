/// Convert a list of records to a table literal and back: `[(name = "Alex", age = 22), (name = "Sam", age = 28)]` and
/// a `[` with a `| name | age |` header row and a row for each record (see `TableSyntax`). Positions are character offsets into the source as the parser saw it, with line endings
/// normalised to `\n`, as for `Hover`.
module NyxCompiler.Refactorings.ListAndTable

open Parser.Program
open NyxCompiler
open Nanyx.Formatter
open NyxCompiler.Refactorings.RefactoringText

let private toTable = "Convert to table"

let private toList = "Convert to list of records"

/// The fields of `record`, each by its name and value, where it is a record literal whose fields are all named.
let private namedFields (record: Expression) =
    match record.Kind with
    | RecordExpr fields when not fields.IsEmpty ->
        let named = fields |> List.choose (function NamedField(name, value) -> Some (name, value) | PositionalField _ -> None)
        if named.Length = fields.Length then Some named else None
    | _ -> None

/// Whether the text of `list` in `source` has a comment outside its items, which a table has no line to put on.
let private hasComments (source: string) (list: Expression) (items: Expression list) =
    let gaps =
        let ends = list.Span.Start :: (items |> List.map (fun item -> item.Span.End))
        let starts = (items |> List.map (fun item -> item.Span.Start)) @ [ list.Span.End ]
        List.map2 (fun start finish -> if finish > start then source.Substring(start, finish - start) else "") ends starts
    gaps |> List.exists (fun gap -> gap.Contains "--")

/// What converting `list`, written in `source`, gives: its text in the other form; or why it can't be converted, or
/// nothing where it is not a list of records.
let private converted (source: string) (list: Expression) : (string * Result<string, string>) option =
    let textOf (expr: Expression) = SourceSpan.textIn source expr.Span
    match list.Kind with
    // A literal the user wrote, not a list the parser made up.
    | ListExpr((_ :: _) as items) when not (SourceSpan.isNone list.Span) && list.Span.Start < source.Length && source[list.Span.Start] = '[' ->
        let rows = items |> List.map namedFields
        if rows |> List.exists Option.isNone then None
        else
            let rows = rows |> List.map Option.get
            let names = rows |> List.map (List.map fst)
            let isTable = TableSyntax.startsAt source list.Span.Start
            let title = if isTable then toList else toTable
            let written (name: string) = Names.written name
            if hasComments source list items then Some (title, Error "A comment among the items has no line to go on")
            elif isTable then
                let record (row: (string * Expression) list) =
                    $"""({row |> List.map (fun (name, value) -> $"{written name} = {textOf value}") |> String.concat ", "})"""
                Some (title, Ok $"""[{rows |> List.map record |> String.concat ", "}]""")
            elif names |> List.exists ((<>) names.Head) then
                Some (title, Error "The records don't name the same fields in the same order")
            elif rows |> List.exists (List.exists (fun (_, value) -> (textOf value).Contains '\n' || (textOf value).Contains '|')) then
                Some (title, Error "A value is written over more than one line, or with a `|`, which a table's cell can't hold")
            else
                // Formatted once applied, so its columns are lined up then.
                let line (cells: string list) = "| " + String.concat " | " cells + " |"
                let header = line (names.Head |> List.map written)
                let body = rows |> List.map (fun row -> line (row |> List.map (snd >> textOf)))
                Some (title, Ok ("[\n" + String.concat "\n" (header :: body) + "\n]"))
    | _ -> None

/// The refactoring at `offset` in `source`, the text of the root module of `result` compiled as `file`, laid out with
/// `options`, on the innermost list literal there whose items are all records with named fields: converting it to a
/// table literal, where every record names the same fields in the same order and each value is written on one line
/// without a `|`; or a table literal to the list of records it stands for. Refused where there is a comment among the
/// items, which a table has no line for, and, as `recompile` compiles a text of the module as `result` was compiled,
/// where the result would not compile. Empty elsewhere, and where the module did not type-check.
let at
    (options: Formatter.Options)
    (file: string)
    (source: string)
    (result: CompileResult)
    (offset: int)
    (recompile: string -> CompileResult)
    : Offer list =
    let source = normalised source
    match result.Syntax, result.Typed with
    | Some syntax, Some _ ->
        let list =
            topLevelValues syntax
            |> List.collect within
            |> List.filter (fun expr ->
                (match expr.Kind with ListExpr _ -> true | _ -> false) && expr.Span.Start <= offset && offset <= expr.Span.End)
            |> List.sortBy (fun expr -> expr.Span.End - expr.Span.Start)
            |> List.tryHead
        match list |> Option.bind (fun list -> converted source list |> Option.map (fun conversion -> list, conversion)) with
        | None -> []
        | Some (_, (title, Error reason)) -> [ Refused(title, RefactoringKind.Rewrite, reason) ]
        | Some (list, (title, Ok text)) ->
            [ Deferred(title, RefactoringKind.Rewrite, fun () ->
                  let after = appliedAndFormatted options file source [ list.Span.Start, list.Span.End, text ]
                  match newError result (recompile after) with
                  | Some reason -> Refused(title, RefactoringKind.Rewrite, $"The converted module would not compile{reason}")
                  | None -> Available { Title = title; Kind = RefactoringKind.Rewrite; Edits = [ difference file source after ]; Rename = None }) ]
    | _ -> []
