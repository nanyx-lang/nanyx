/// The calls into and out of a def, for an editor's call hierarchy, from the symbol resolution behind Find References
/// (see `Definition`): a call is a name that refers to the def, a function's name in a call or a pipe, or a function
/// passed as a value, and it is made from the innermost def around it. Positions are character offsets into the source
/// as the parser saw it, as for `Hover`.
module NyxCompiler.CallHierarchy

open Parser.Program

/// A def calls are shown into and out of: a top-level def, a local function or a context's member, with the span of
/// all of it and of its name, and its type, with made-up type variables named as hover names them. Where its declaration
/// is not among the files searched, as a standard library def's is not, both spans are its declaration's.
type Item = { Symbol: Symbol; Span: SourceSpan; NameSpan: SourceSpan; Type: string option }

/// The calls between an item and the def at the other end, `Item`: the span of each name that makes one, in the file of
/// the def that makes them.
type Calls = { Item: Item; Ranges: SourceSpan list }

/// Whether `symbol`, of type `ty`, is an item: a top-level def, a local def whose value is a function, or a member.
let private isItem (symbol: Symbol) (ty: Ty option) =
    match symbol.Kind with
    | TopLevelValue
    | ContextMember -> true
    | LocalValue -> ty |> Option.exists Completion.isFunction
    | Parameter
    | PatternVariable
    | ImportedModule
    | TypeDefinition
    | UnitOfMeasure -> false

/// Whether a name that refers to `symbol`, of type `ty`, calls it: a def whose value is a function, or a member. A use of
/// a def that holds some other value calls nothing.
let private isCalled (symbol: Symbol) (ty: Ty option) =
    match symbol.Kind with
    | ContextMember -> true
    | TopLevelValue
    | LocalValue -> ty |> Option.exists Completion.isFunction
    | _ -> false

/// Each def `result` declares, top-level or local, with its symbol, the span of all of it and of its name.
let private defsIn (result: CompileResult) : (Symbol * SourceSpan * SourceSpan) list =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let declaring =
            typed.Symbols
            |> Map.values
            |> Seq.filter (fun symbol -> symbol.Kind = TopLevelValue || symbol.Kind = LocalValue)
            |> Seq.map (fun symbol -> (symbol.Declaration.File, symbol.Declaration.Start), symbol)
            |> Map.ofSeq
        Outline.defs typed.Declared syntax
        |> List.choose (fun item ->
            declaring |> Map.tryFind (item.NameSpan.File, item.NameSpan.Start) |> Option.map (fun symbol -> symbol, item.Span, item.NameSpan))
    | _ -> []

/// The item for `symbol`, a symbol of `typed`, with the spans `defs`, the defs of the files searched, give it.
let private itemOf (names: TypeNotation) (defs: (Symbol * SourceSpan * SourceSpan) list) (typed: TypedModule) (symbol: Symbol) : Item =
    let span, nameSpan =
        defs
        |> List.tryFind (fun (def, _, _) -> Definition.sameSymbol def symbol)
        |> Option.map (fun (_, span, nameSpan) -> span, nameSpan)
        |> Option.defaultValue (symbol.Declaration, symbol.Declaration)
    { Symbol = symbol; Span = span; NameSpan = nameSpan; Type = Completion.symbolType typed symbol |> Option.map (Unifier.tyToDisplayString names) }

/// The item at `offset` in the compiled root module `result`, compiled as `file`, one of `files` (each file searched,
/// by its full path, with its compile): the def, local function or member named there, where it is declared or where a
/// name refers to it. `None` where no such name is, or where the module did not type-check.
let prepare (names: TypeNotation) (files: (string * CompileResult) list) (file: string) (result: CompileResult) (offset: int) : Item option =
    match result.Typed, Definition.symbolAndNameNear file result offset with
    | Some typed, Some (symbol, _) when isItem symbol (Completion.symbolType typed symbol) ->
        Some (itemOf names (files |> List.collect (snd >> defsIn)) typed symbol)
    | _ -> None

/// The symbol declared at `start` in `file` as `name`, as any of `files` knows it: an item's, given back by an editor.
let symbolDeclaredAt (files: (string * CompileResult) list) (file: string) (start: int) (name: string) : Symbol option =
    files
    |> List.tryPick (fun (_, result) ->
        result.Typed
        |> Option.bind (fun typed ->
            typed.Symbols
            |> Map.values
            |> Seq.tryFind (fun symbol -> symbol.Name = name && symbol.Declaration.File = file && symbol.Declaration.Start = start)))

/// The innermost of `defs`, the defs of the module `typed`, around `span` that is an item.
let private callerOf (typed: TypedModule) (defs: (Symbol * SourceSpan * SourceSpan) list) (span: SourceSpan) : Symbol option =
    defs
    |> List.filter (fun (symbol, defSpan, _) -> SourceSpan.contains defSpan span && isItem symbol (Completion.symbolType typed symbol))
    |> List.sortBy (fun (_, defSpan, _) -> defSpan.End - defSpan.Start)
    |> List.tryHead
    |> Option.map (fun (symbol, _, _) -> symbol)

/// The calls of `symbol` in `files`, by the def that makes them, the innermost item around each name that refers to it,
/// in the order of `files` and then of the text. A name outside any def, in a script's top-level statements, makes no
/// call shown. None for a symbol declared outside `files`, as a standard library def is.
let incoming (names: TypeNotation) (files: (string * CompileResult) list) (symbol: Symbol) : Calls list =
    if not (files |> List.exists (fun (path, _) -> path = symbol.Declaration.File)) then []
    else
        let defs = files |> List.collect (snd >> defsIn)
        files
        |> List.collect (fun (_, result) ->
            match result.Typed with
            | None -> []
            | Some typed ->
                let fileDefs = defsIn result
                Definition.referencesAcross [ result ] symbol
                |> List.choose (fun span -> callerOf typed fileDefs span |> Option.map (fun caller -> caller, span))
                |> List.groupBy (fun (caller, _) -> caller.Id)
                |> List.map (fun (_, calls) -> { Item = itemOf names defs typed (fst calls.Head); Ranges = List.map snd calls }))

/// The calls `symbol`'s def makes, by the def called, in the order of the first call of each: each name in its value
/// that calls a def or a member, but for those in a local function inside it, whose calls are that function's. None for
/// a member, which has no value, or a symbol declared outside `files`.
let outgoing (names: TypeNotation) (files: (string * CompileResult) list) (symbol: Symbol) : Calls list =
    match files |> List.tryFind (fun (path, _) -> path = symbol.Declaration.File) with
    | Some (_, ({ Typed = Some typed } as result)) ->
        let fileDefs = defsIn result
        match fileDefs |> List.tryFind (fun (def, _, _) -> Definition.sameSymbol def symbol) with
        | None -> []
        | Some (_, span, _) ->
            let defs = files |> List.collect (snd >> defsIn)
            Definition.referenceSites result
            |> List.filter (fun (site, _) ->
                SourceSpan.contains span site && callerOf typed fileDefs site |> Option.exists (Definition.sameSymbol symbol))
            |> List.choose (fun (site, id) ->
                typed.Symbols
                |> Map.tryFind id
                |> Option.filter (fun called -> not (ReservedNames.isHidden called) && isCalled called (Completion.symbolType typed called))
                |> Option.map (fun called -> called, site))
            |> List.groupBy (fun (called, _) -> called.Id)
            |> List.map (fun (_, calls) -> { Item = itemOf names defs typed (fst calls.Head); Ranges = List.map snd calls })
    | _ -> []
