/// What an editor highlights where the cursor is on a name: every place in the module that writes the same thing, from
/// the symbol resolution behind Find References (see `Definition`) and the field and member sites behind Rename (see
/// `FieldSites`). Positions are character offsets into the source as the parser saw it, as for `Hover`.
module NyxCompiler.Highlights

open Parser.Program
open NyxCompiler.Refactorings

/// What a highlighted name does where it is written.
type Access =
    /// It declares the name, or gives it a value: a def's name, a parameter, a field in a record type or a record
    /// written in an expression, a member in an instance of its context, a tag in a type, or a cell assigned with `:=`.
    | Write
    /// It reads it.
    | Read

type Highlight = { Span: SourceSpan; Access: Access }

/// Whether `span` holds `offset`, or ends there: an editor's cursor is often just after the name it is on.
let private touches (offset: int) (span: SourceSpan) = span.Start <= offset && offset <= span.End

/// The declaration of `symbol`, if `file` declares it, and each name in `result`, the compile of `file`, that refers to
/// it: a cell's name assigned with `:=` writes it, and so does a context member's name in an instance of the context.
let private ofSymbol (file: string) (syntax: Module) (result: CompileResult) (symbol: Symbol) : Highlight list =
    let assigned =
        Hover.allExpressions syntax
        |> List.choose (fun expr ->
            match expr.Kind with
            | AssignSyntax.Call(target, _) -> Some target.Span.Start
            | _ -> None)
        |> Set.ofList
    let declaration =
        if symbol.Declaration.File = file && not (SourceSpan.isNone symbol.Declaration) then [ { Span = symbol.Declaration; Access = Write } ]
        else []
    let uses =
        Definition.referencesTo result symbol
        |> List.map (fun span -> { Span = span; Access = if assigned.Contains span.Start then Write else Read })
    let instances =
        if symbol.Kind <> ContextMember then []
        else
            FieldSites.members result
            |> List.filter (fun site -> Definition.sameSymbol symbol site.Member)
            |> List.map (fun site -> { Span = site.Span; Access = Write })
    declaration @ uses @ instances

/// Each place in `result` that writes the field `site` names, of the same record: not a field of the same name of
/// another type. None for a property of a value that is not a record, such as a string's `length`.
let private ofField (result: CompileResult) (site: FieldSites.FieldSite) : Highlight list =
    if site.Record = FieldSites.NotARecord then []
    else
        FieldSites.fields result
        |> List.filter (fun other -> other.Name = site.Name && other.Record = site.Record)
        |> List.map (fun other -> { Span = other.Span; Access = if other.Writes then Write else Read })

/// Every tag written in `syntax`, by its name, with its span from its `#`: in a type, which writes it, and in an
/// expression or a pattern of a `match` or `except`, which read it.
let private tags (syntax: Module) : (Identifier * Highlight) list =
    let written (span: SourceSpan) (tag: Identifier) (access: Access) =
        tag, { Span = { span with End = span.Start + 1 + tag.Length }; Access = access }
    let expressions = Hover.allExpressions syntax
    let inExpressions =
        expressions
        |> List.choose (fun expr ->
            match expr.Kind with
            | TagExpr(tag, _) -> Some (written expr.Span tag Read)
            | _ -> None)
    let inPatterns =
        expressions
        |> List.collect (fun expr ->
            match expr.Kind with
            | Match(_, arms)
            | Except(_, arms) -> arms |> List.collect (fst >> List.collect Pattern.within)
            | _ -> [])
        |> List.choose (fun pattern ->
            match pattern.Kind with
            | TagPattern(tag, _)
            | ArgumentTagPattern(tag, _, _) -> Some (written pattern.Span tag Read)
            | _ -> None)
    let inTypes =
        (syntax |> List.collect SyntaxTree.topLevelTypes) @ (expressions |> List.collect SyntaxTree.expressionTypes)
        |> List.collect TypeExpr.within
        |> List.choose (fun typeExpr ->
            match typeExpr.Kind with
            | TypeTag(tag, _) -> Some (written typeExpr.Span tag Write)
            | _ -> None)
    inExpressions @ inPatterns @ inTypes

/// What to highlight in the compiled root module `result`, compiled as `file`, where the cursor is at `offset`: on a
/// name that refers to a symbol, or declares one, its declaration, if this module declares it, and its uses; on a
/// context's member in an instance of its context, that member's; on a record's field, the field of that record's type
/// wherever it is written, and no field of the same name of another type; on a tag, that tag wherever it is written.
/// In the order they are written. Empty where no name is, or where the module did not type-check.
let at (file: string) (result: CompileResult) (offset: int) : Highlight list =
    match result.Syntax with
    | None -> []
    | Some syntax ->
        let memberNamed =
            FieldSites.members result |> List.tryFind (fun site -> touches offset site.Span) |> Option.map _.Member
        let highlights =
            match memberNamed |> Option.orElseWith (fun () -> Definition.symbolAndNameNear file result offset |> Option.map fst) with
            | Some symbol -> ofSymbol file syntax result symbol
            | None ->
                match FieldSites.fields result |> List.tryFind (fun site -> touches offset site.Span && site.Shorthand.IsNone) with
                | Some site -> ofField result site
                | None ->
                    let all = tags syntax
                    match all |> List.tryFind (fun (_, highlight) -> touches offset highlight.Span) with
                    | Some (tag, _) -> all |> List.filter (fst >> (=) tag) |> List.map snd
                    | None -> []
        highlights
        |> List.filter (fun highlight -> not (SourceSpan.isNone highlight.Span))
        |> List.distinctBy (fun highlight -> highlight.Span.Start)
        |> List.sortBy (fun highlight -> highlight.Span.Start)
