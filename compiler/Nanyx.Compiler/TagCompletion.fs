/// The tags an editor offers after a `#`, from the type the code there expects: in a match arm's pattern, the tags of
/// the value matched that no earlier arm matches whatever their payload; where a value goes whose type is a union, its
/// tags; anywhere else, every tag the module writes or its types declare. Positions are character offsets into the
/// source as the parser saw it, as for `Hover`.
module NyxCompiler.TagCompletion

open Parser.Program

/// A tag to offer: its name, without its `#`; what to write, `#some(${1:value})`, a snippet with a placeholder for each
/// part of its payload; its payload's type and the union it is one of, as hover writes them, if they are known; and the
/// union's type, whose definition's doc comment for the tag is the tag's (see `Documentation.Reader.ForPart`).
type TagItem =
    { Name: string
      Snippet: string
      Payload: string option
      Union: string option
      UnionType: Ty option }

/// The tags of `ty`, in the order the union writes them, each with its payload's type: none but a tag or a union of them.
let private tagsOf (ty: Ty) : (Identifier * Ty option) list =
    match Unifier.unalias ty with
    | TyUnion members -> members |> List.choose (fun member' -> match Unifier.unalias member' with TyTag(name, payload) -> Some(name, payload) | _ -> None)
    | TyTag(name, payload) -> [ name, payload ]
    | _ -> []

/// What to write for the tag `name` whose payload is of type `payload`: `#name` for one with none, and else a snippet
/// with a placeholder for each part of its payload, by its field's name for a record, `#point(x = ${1:x}, y = ${2:y})`.
let private snippetOf (name: Identifier) (payload: Ty option) =
    let escaped (text: string) = text.Replace("$", "\\$").Replace("}", "\\}")
    match payload |> Option.map Unifier.unalias with
    | None -> $"#{name}"
    | Some(TyRecord(fields, order)) when fields.Count > 0 ->
        let isPositional (field: string) = field |> Seq.forall System.Char.IsDigit
        let names = order.Names @ (fields.Keys |> Seq.filter (fun field -> not (List.contains field order.Names)) |> Seq.sort |> List.ofSeq)
        let parts =
            names
            |> List.mapi (fun index field ->
                if isPositional field then $"${{{index + 1}:value{index + 1}}}"
                else $"{field} = ${{{index + 1}:{escaped field}}}")
        $"""#{name}({String.concat ", " parts})"""
    | Some _ -> $"#{name}(${{1:value}})"

/// Whether `pattern` matches any value: a name, `_`, or a tuple of such.
let rec private matchesAll (pattern: Pattern) =
    match pattern.Kind with
    | IdentifierPattern _
    | WildcardPattern
    | ElsePattern -> true
    | TuplePattern(items, _) -> List.forall matchesAll items
    | _ -> false

/// The tags `pattern` matches whatever their payload, or `None` for one that matches any value.
let private covered (pattern: Pattern) : Identifier list option =
    match pattern.Kind with
    | TagPattern(name, payload) when payload |> Option.forall matchesAll -> Some [ name ]
    | _ when matchesAll pattern -> None
    | _ -> Some []

/// The tags to offer after a `#` at `offset` in the compiled root module, as `inPattern` says whether the `#` starts a
/// match arm's pattern, with types written in `names` (see the module's description). Empty when the module did not
/// type-check.
let at (names: TypeNotation) (result: CompileResult) (offset: int) (inPattern: bool) : TagItem list =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let written (ty: Ty) = Unifier.tyToDisplayStringIn typed.TypeDefs names ty
        let itemsOf (union: Ty) (tags: (Identifier * Ty option) list) =
            tags
            |> List.map (fun (name, payload) ->
                { Name = name; Snippet = snippetOf name payload; Payload = payload |> Option.map written; Union = Some(written union); UnionType = Some union })
        // The match an arm written at `offset` belongs to, if its one value's type is a union, and its arms written before
        // `offset`: the innermost around `offset`, or else, for an arm after its last, the match that ends last before it.
        let matched =
            if not inPattern then None
            else
                let ofUnion (expr: Expression) =
                    match expr.Kind with
                    | Match([ value ], arms) ->
                        typed.ExprTypes
                        |> Map.tryFind value.Id
                        |> Option.filter (tagsOf >> List.isEmpty >> not)
                        |> Option.map (fun ty -> ty, arms |> List.filter (fun (patterns, _) -> patterns |> List.exists (fun pattern -> pattern.Span.Start < offset)))
                    | _ -> None
                let isMatch (expr: Expression) = match expr.Kind with Match _ -> true | _ -> false
                let around = Hover.expressionsAt offset syntax |> List.tryFind isMatch
                let before () =
                    Hover.allExpressions syntax
                    |> List.filter (fun expr -> isMatch expr && not (SourceSpan.isNone expr.Span) && expr.Span.End <= offset)
                    |> List.sortByDescending (fun expr -> expr.Span.End, expr.Span.Start)
                    |> List.tryHead
                around |> Option.orElseWith before |> Option.bind ofUnion
        let expected =
            if inPattern then None
            else TypedHoles.expectedAt (TypedHoles.ofTypedModule typed) syntax offset |> Option.filter (tagsOf >> List.isEmpty >> not)
        match matched, expected with
        | Some(ty, earlier), _ ->
            let coverage = earlier |> List.collect (fun (patterns, _) -> patterns |> List.map covered)
            if coverage |> List.exists Option.isNone then []
            else
                let done' = coverage |> List.choose id |> List.concat |> Set.ofList
                itemsOf ty (tagsOf ty |> List.filter (fun (name, _) -> not (done'.Contains name)))
        | None, Some ty -> itemsOf ty (tagsOf ty)
        | None, None ->
            // The tags the module writes, then those of the unions its types declare, each once.
            let inCode =
                Hover.allExpressions syntax
                |> List.collect (fun expr ->
                    match expr.Kind with
                    | TagExpr(name, _) -> [ name ]
                    | Match(_, arms)
                    | Except(_, arms) ->
                        arms
                        |> List.collect (fst >> List.collect Pattern.within)
                        |> List.choose (fun pattern -> match pattern.Kind with TagPattern(name, _) -> Some name | _ -> None)
                    | _ -> [])
            let declared = typed.TypeDefs |> Map.values |> Seq.collect (fun info -> tagsOf info.Underlying |> List.map fst) |> List.ofSeq
            inCode @ declared
            |> List.distinct
            |> List.filter (fun name -> not (name.StartsWith ReservedNames.prefix))
            |> List.map (fun name -> { Name = name; Snippet = $"#{name}"; Payload = None; Union = None; UnionType = None })
    | _ -> []
