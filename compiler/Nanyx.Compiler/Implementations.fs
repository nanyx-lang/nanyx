/// Where a context is given, as Go to Implementations finds it: the definitions attached to a type that make its
/// instance, as `def Point.compare` makes `Ord(Point)`, and the `use`s that load one.
module NyxCompiler.Implementations

open Parser.Program

/// The context `symbol` defines, as the compile `typed` knows it.
let private contextIn (typed: TypedModule) (symbol: Symbol) : TypeDefInfo option =
    typed.Symbols
    |> Map.values
    |> Seq.filter (Definition.sameSymbol symbol)
    |> Seq.tryPick (fun own -> Definition.typeDefinitionOf typed own |> Option.filter _.IsContext)

/// The names of the members of the context `info`.
let private memberNames (info: TypeDefInfo) : string list =
    match Unifier.unalias info.Underlying with
    | TyRecord(fields, _) -> fields |> Map.keys |> List.ofSeq
    | _ -> []

/// Whether `span` is in a file of the standard library, which is named by its import path (`nanyx/prelude.nyx`).
let private inStandardLibrary (span: SourceSpan) = span.File.StartsWith StandardLibrary.importPrefix

/// The top-level definitions attached to a type that each compile of `results` can name, by the type's name as written
/// (`Point` for `Point.compare`), each with the member name it is attached under and its symbol.
let private attachedDefinitions (results: CompileResult list) : (string * string * Symbol) list =
    results
    |> List.collect (fun result ->
        match result.Typed with
        | Some typed ->
            typed.ModuleNames
            |> Map.toList
            |> List.choose (fun (name, id) ->
                match typed.Symbols |> Map.tryFind id with
                | Some symbol when symbol.Kind = TopLevelValue && name.LastIndexOf '.' > 0 ->
                    let dot = name.LastIndexOf '.'
                    Some (name.Substring(0, dot), name.Substring(dot + 1), symbol)
                | _ -> None)
        | None -> [])
    |> List.distinctBy (fun (_, _, symbol) -> symbol.Declaration.File, symbol.Declaration.Start)

/// The definitions attached to each type that has one for every member of the context `info`, declared by `context`,
/// among those each of `results` can name, as `(member, symbol)`, in the order of the types and then of the members. One
/// in the standard library counts only for a context of its own.
let private implementingDefinitions (results: CompileResult list) (context: Symbol) (info: TypeDefInfo) =
    let members = memberNames info
    attachedDefinitions results
    |> List.filter (fun (_, _, symbol) -> inStandardLibrary context.Declaration || not (inStandardLibrary symbol.Declaration))
    |> List.groupBy (fun (owner, _, _) -> owner)
    |> List.choose (fun (_, attached) ->
        let byMember = members |> List.map (fun name -> name, attached |> List.tryFind (fun (_, attachedName, _) -> attachedName = name))
        if not members.IsEmpty && byMember |> List.forall (snd >> Option.isSome) then
            Some (byMember |> List.map (fun (name, found) -> let _, _, symbol = found.Value in name, symbol))
        else None)
    |> List.concat

/// The `use`s in the compile `result` that load the context `context`, each by the span of the value it loads where it
/// is written as a name or a call (`Logger` in `use Logger(log = ...)`), or all of the value.
let private usesIn (result: CompileResult) (context: Symbol) : SourceSpan list =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let loadsIt (value: Expression) =
            match typed.ExprTypes |> Map.tryFind value.Id |> Option.bind FunctionContexts.contextName with
            | Some name ->
                typed.TypeDefs
                |> Map.tryFind name
                |> Option.bind (fun info -> info.Symbol)
                |> Option.bind (fun id -> typed.Symbols |> Map.tryFind id)
                |> Option.exists (Definition.sameSymbol context)
            | None -> false
        Hover.allExpressions syntax
        |> List.collect (fun expr ->
            match expr.Kind with
            | Block statements ->
                statements
                |> List.choose (fun statement ->
                    match statement.Kind with
                    | UseStatement value -> Some value
                    | _ -> None)
            | UseIn(value, _) -> [ value ]
            | _ -> [])
        |> List.filter loadsIt
        |> List.choose (fun value -> Definition.nameSpan value |> Option.filter (SourceSpan.isNone >> not))
        |> List.distinct
    | _ -> []

/// The context whose member `memberSymbol` is, as one of `results` knows it: the context declared in the same file,
/// nearest before the member, that has a member of its name.
let private contextOfMember (results: CompileResult list) (memberSymbol: Symbol) : (Symbol * TypeDefInfo) option =
    results
    |> List.tryPick (fun result ->
        result.Typed
        |> Option.bind (fun typed ->
            typed.Symbols
            |> Map.values
            |> Seq.filter (fun symbol ->
                symbol.Kind = TypeDefinition
                && symbol.Declaration.File = memberSymbol.Declaration.File
                && symbol.Declaration.Start < memberSymbol.Declaration.Start)
            |> Seq.sortByDescending _.Declaration.Start
            |> Seq.tryPick (fun symbol ->
                Definition.typeDefinitionOf typed symbol
                |> Option.filter (fun info -> info.IsContext && List.contains memberSymbol.Name (memberNames info))
                |> Option.map (fun info -> symbol, info))))

/// Where `symbol`, a symbol of a compile among `results` (the compiles of a package's files, or of one file), is given:
/// for a context, each definition attached to a type that has one for every member of the context, then each `use` that
/// loads it; for a context's member, each such definition of that member. Definitions in the standard library count for a
/// context of the standard library's only. In the order of the types, then of the members, then of the files; empty for
/// any other symbol.
let ofSymbol (results: CompileResult list) (symbol: Symbol) : SourceSpan list =
    match symbol.Kind with
    | TypeDefinition ->
        match results |> List.tryPick (fun result -> result.Typed |> Option.bind (fun typed -> contextIn typed symbol)) with
        | Some info ->
            (implementingDefinitions results symbol info |> List.map (fun (_, found) -> found.Declaration))
            @ (results |> List.collect (fun result -> usesIn result symbol))
        | None -> []
    | ContextMember ->
        match contextOfMember results symbol with
        | Some (context, info) ->
            implementingDefinitions results context info
            |> List.filter (fun (name, _) -> name = symbol.Name)
            |> List.map (fun (_, found) -> found.Declaration)
        | None -> []
    | _ -> []
