/// The doc comments a module records when it is checked (see `DocTable`).
module internal NyxCompiler.DocTables

open Parser.Program

/// The fields and tags the type definitions of `items` declare, each with where the type's name is declared (see
/// `DeclaredNames`), its own name and where it is declared: a tag from its `#`, a field at its name. A field or tag of a
/// record or union nested in a definition is the definition's.
let private partsOf (declared: DeclaredNames) (items: TopLevelItem list) : (SourceSpan * Identifier * SourceSpan) list =
    let rec parts (typeExpr: TypeExpr) =
        let own =
            match typeExpr.Kind with
            | TypeTag(tag, _) when not (SourceSpan.isNone typeExpr.Span) -> [ tag, typeExpr.Span ]
            | TypeRecord _ -> declared |> Map.tryFind (typeExpr.Id, RecordTypeFields) |> Option.defaultValue []
            | _ -> []
        own @ (TypeExpr.children typeExpr |> List.collect parts)
    let rec walk (item: TopLevelItem) =
        match item.Kind with
        | Def (TypeDef(_, _, _, body)) ->
            match declared |> Map.tryFind (body.Id, TypeDefBody) |> Option.bind List.tryHead with
            | Some (_, typeName) -> parts body |> List.map (fun (name, span) -> typeName, name, span)
            | None -> []
        | ModuleBlock(_, items) -> items |> List.collect walk
        | _ -> []
    items |> List.collect walk

/// The symbols of the types `ty` is written as, by name, the innermost first: `Point` for a `Point`, then `Shape` for a
/// `Shape` defined as a `Point`. The innermost is the one whose definition declares the fields or tags of `ty`'s record
/// or union.
let namedTypes (typed: TypedModule) (ty: Ty) : SymbolId list =
    let rec outermostFirst (ty: Ty) =
        match ty with
        | TyAlias(name, _, underlying) -> (typed.TypeDefs |> Map.tryFind name |> Option.bind _.Symbol |> Option.toList) @ outermostFirst underlying
        | TyNominal(nominal, _, _, _) ->
            let symbol = typed.TypeDefs |> Map.values |> Seq.tryFind (fun info -> TypeDefInfo.nominalId info = nominal) |> Option.bind _.Symbol
            Option.toList symbol @ outermostFirst (RecursiveNominals.underlying ty)
        | _ -> []
    outermostFirst ty |> List.rev

/// Where `span` is, as a key that does not depend on how its lines were counted.
let private keyOf (span: SourceSpan) = span.File, span.Start, span.End

/// The doc table of a module checked from `files`, each a file of it, as its spans name it, with its doc comments: the
/// first is the one named for the module, the others those of a module split across files. It has the doc comments of
/// the symbols among `symbols` they declare, and of the fields and tags of the type definitions in `items`, the
/// module's items, whose names are `declared`.
let ofModule (files: (string * FileDocComments) list) (items: TopLevelItem list) (declared: DeclaredNames) (symbols: Map<SymbolId, Symbol>) : DocTable =
    // What each comment documents, by where its name is: a declaration's or a tag's.
    let documenting =
        files
        |> List.collect (fun (_, docs) -> docs.Comments)
        |> List.choose (fun comment ->
            match comment.Target with
            | DocumentsDeclaration span
            | DocumentsTag span -> Some (keyOf span, comment)
            | DocumentsModule
            | DocumentsNothing -> None)
        |> Map.ofList
    let commentAt (span: SourceSpan) = documenting |> Map.tryFind (keyOf span)
    let typeSymbols =
        lazy
            (symbols
             |> Map.values
             |> Seq.filter (fun symbol -> symbol.Kind = TypeDefinition)
             |> Seq.map (fun symbol -> keyOf symbol.Declaration, symbol.Id)
             |> Map.ofSeq)
    { Symbols =
        if documenting.IsEmpty then Map.empty
        else symbols |> Map.toSeq |> Seq.choose (fun (id, symbol) -> commentAt symbol.Declaration |> Option.map (fun comment -> id, comment)) |> Map.ofSeq
      Parts =
        if documenting.IsEmpty then Map.empty
        else
            partsOf declared items
            |> List.choose (fun (typeName, name, span) ->
                match typeSymbols.Value |> Map.tryFind (keyOf typeName), commentAt span with
                | Some typeSymbol, Some comment -> Some ((typeSymbol, name), comment)
                | _ -> None)
            |> Map.ofList
      Modules =
        files
        |> List.tryHead
        |> Option.bind (fun (file, docs) ->
            docs.Comments |> List.tryFind (fun comment -> comment.Target = DocumentsModule) |> Option.map (fun comment -> file, comment))
        |> Option.toList
        |> Map.ofList
      TopLevel = files |> List.map (fun (file, docs) -> file, docs.TopLevel) |> Map.ofList }
