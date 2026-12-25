/// What a linter written in Nanyx is told about the module it checks, and what it reports, as data (see `LintData`). A
/// question is a tag, the name of a member of `nanyx.analysis`'s `Analysis` context or `module`, with what it is asked
/// about as its payload; the answer is data of the type that member answers with. A linter's reports are a list of
/// `nanyx.analysis`'s `Report`s.
module NyxCompiler.LintAnswers

open Parser.Program
open NyxCompiler.LintData

/// `nanyx.analysis`'s `Ty`: what a linter is told about a type, with `given` told of it and of each type within it. An
/// alias and a nominal type are named, not unfolded.
let rec private tyDataGiving (given: Ty -> LintData -> unit) (ty: Ty) : LintData =
    let tyData = tyDataGiving given
    let named name args isNominal = DTag("named", DRecord [ "name", DText name; "arguments", DList(List.map tyData args); "isNominal", DBool isNominal ])
    let fields (fields: Map<string, Ty>) = DList(fields |> Map.toList |> List.map (fun (name, fieldTy) -> tuple [ DText name; tyData fieldTy ]))
    let data =
        match ty with
        | TyVar v -> DTag("variable", DText(v.Name |> Option.defaultValue $"t{v.Id}"))
        | TyPrimitive name -> DTag("primitive", DText name)
        | TyNominal(id, args, _, _) -> named id.Name args true
        | TyAlias(name, args, _) -> named name args false
        | TyFunc(input, output, contexts) -> DTag("function", DRecord [ "input", tyData input; "output", tyData output; "contexts", DList(List.map tyData contexts) ])
        | TyRecord(recordFields, _) -> DTag("record", fields recordFields)
        | TyOpenRecord(recordFields, _) -> DTag("openRecord", fields recordFields)
        | TyTag(name, payload) -> DTag("tag", DRecord [ "name", DText name; "payload", option "none" (Option.map tyData payload) ])
        | TyUnion items ->
            let rests, tags = items |> List.partition (function TyVar _ -> true | _ -> false)
            DTag("union", DRecord [ "tags", DList(List.map tyData tags); "isOpen", DBool(not rests.IsEmpty) ])
        | TyApply(name, args) -> DTag("applied", DRecord [ "name", DText name; "arguments", DList(List.map tyData args) ])
        | TyContexts contexts -> DTag("contexts", DList(List.map tyData contexts))
        | _ -> DTag("other", DText(Unifier.tyToString ty))
    given ty data
    data

/// `nanyx.analysis`'s `Ty`: what a linter is told about a type. An alias and a nominal type are named, not unfolded.
let tyData (ty: Ty) : LintData = tyDataGiving (fun _ _ -> ()) ty

/// `data` with each record's fields in order of their names, so that two records of the same fields are equal however
/// they were written.
let rec private canonical (data: LintData) : LintData =
    match data with
    | DList items -> DList(List.map canonical items)
    | DRecord fields -> DRecord(fields |> List.map (fun (name, value) -> name, canonical value) |> List.sortBy fst)
    | DTag(name, payload) -> DTag(name, canonical payload)
    | DInt _
    | DFloat _
    | DText _
    | DBool _
    | DUnit -> data

/// The type `data`, a `Ty` as `tyData` gives it, stands for: the type it was given for, by `given`, where it is one, so
/// that its variables are told apart as they were; and otherwise as near as it says, an alias standing for nothing but its
/// name, which is all printing it writes.
let rec private ofTyData (given: LintData -> Ty option) (data: LintData) : Ty option =
    match given data with
    | Some ty -> Some ty
    | None -> ofTyDataWritten given data

and private ofTyDataWritten (given: LintData -> Ty option) (data: LintData) : Ty option =
    let ofTyData = ofTyData given
    let all (items: LintData) =
        match items with
        | DList items ->
            let tys = items |> List.map ofTyData
            if tys |> List.forall Option.isSome then Some (tys |> List.choose id) else None
        | _ -> None
    let fieldsOf (items: LintData) =
        match items with
        | DList items ->
            let read =
                items
                |> List.map (fun item ->
                    match field "0" item, field "1" item |> Option.bind ofTyData with
                    | Some(DText name), Some fieldTy -> Some (name, fieldTy)
                    | _ -> None)
            if read |> List.forall Option.isSome then Some (read |> List.choose id |> Map.ofList) else None
        | _ -> None
    match data with
    // `tyData` names a variable the compiler made up by its number, which makes it one again.
    | DTag("variable", DText name) ->
        match name.StartsWith "t" && fst (System.Int32.TryParse(name.Substring 1)) with
        | true -> Some (TyVar(TyVar.ordinary (int (name.Substring 1)) None))
        | false -> Some (TyVar(TyVar.ordinary -1 (Some name)))
    | DTag("primitive", DText name) -> Some (TyPrimitive name)
    | DTag("named", named) ->
        match field "name" named, field "arguments" named |> Option.bind all, field "isNominal" named with
        | Some(DText name), Some args, Some(DBool true) -> Some (TyNominal({ Name = name; Home = InMemory }, args, TyUnion [], { IsPrivate = false; Variances = [] }))
        | Some(DText name), Some args, Some(DBool false) -> Some (TyAlias(name, args, TyUnion []))
        | _ -> None
    | DTag("function", value) ->
        match field "input" value |> Option.bind ofTyData, field "output" value |> Option.bind ofTyData, field "contexts" value |> Option.bind all with
        | Some input, Some output, Some contexts -> Some (TyFunc(input, output, contexts))
        | _ -> None
    | DTag("record", items) -> fieldsOf items |> Option.map (fun fields -> TyRecord(fields, FieldOrder.none))
    | DTag("openRecord", items) -> fieldsOf items |> Option.map (fun fields -> TyOpenRecord(fields, TyVar.ordinary -1 None))
    | DTag("tag", value) ->
        match field "name" value, field "payload" value with
        | Some(DText name), Some(DTag("some", payload)) -> ofTyData payload |> Option.map (fun payload -> TyTag(name, Some payload))
        | Some(DText name), Some(DTag("none", _)) -> Some (TyTag(name, None))
        | _ -> None
    | DTag("union", value) ->
        match field "tags" value |> Option.bind all, field "isOpen" value with
        | Some tags, Some(DBool isOpen) -> Some (TyUnion(if isOpen then tags @ [ TyVar(TyVar.ordinary -1 None) ] else tags))
        | _ -> None
    | DTag("applied", value) ->
        match field "name" value, field "arguments" value |> Option.bind all with
        | Some(DText name), Some args -> Some (TyApply(name, args))
        | _ -> None
    | DTag("contexts", items) -> all items |> Option.map TyContexts
    | _ -> None

/// The answers to a linter's questions about `model`, the module it checks (see the module), or why a question can't
/// be answered. What it asks about more than once is worked out once.
let answerer (model: SemanticModel) : LintData -> Result<LintData, string> =
    let span (at: SourceSpan) = LintSyntax.span at
    let symbolData (symbol: Symbol) =
        let kind =
            match symbol.Kind with
            | TopLevelValue -> "topLevel"
            | LocalValue -> "local"
            | Parameter -> "parameter"
            | PatternVariable -> "patternVariable"
            | ImportedModule -> "importedModule"
            | TypeDefinition -> "typeDefinition"
            | ContextMember -> "contextMember"
            | UnitOfMeasure -> "unitOfMeasure"
        // A span is an offset into the module's text, so a symbol declared in another file is declared nowhere here.
        let declaration = if SourceSpan.isNone symbol.Declaration || symbol.Declaration.File <> model.File then None else Some symbol.Declaration
        DRecord
            [ "id", DInt(SymbolId.numberOf symbol.Id)
              "name", DText symbol.Name
              "kind", tag kind
              "declaration", option "none" (Option.map span declaration)
              "isExported", DBool symbol.IsExported ]
    let symbolAt (table: Map<NodeId, SymbolId>) (node: NodeId) =
        table |> Map.tryFind node |> Option.bind (fun id -> model.Symbols |> Map.tryFind id) |> Option.map symbolData |> option "none"
    // A linter knows a symbol by a number (see `SymbolId.numberOf`). One it was never told of is no symbol's.
    let numbered = lazy (model.Symbols |> Map.toSeq |> Seq.map (fun (id, _) -> SymbolId.numberOf id, id) |> Map.ofSeq)
    let symbolOf (number: int64) : SymbolId = numbered.Value |> Map.tryFind number |> Option.defaultValue (Local number)
    // Each type the linter has been told of, by what it was told, so that a type it asks about is the one it was given.
    let given = System.Collections.Generic.Dictionary<LintData, Ty>()
    let tyData = tyDataGiving (fun ty data -> given[canonical data] <- ty)
    let ofTyData =
        ofTyData (fun data ->
            match given.TryGetValue(canonical data) with
            | true, ty -> Some ty
            | false, _ -> None)
    let tyAt (table: Map<'k, Ty>) (key: 'k) = table |> Map.tryFind key |> Option.map tyData |> option "unknown"
    let described (tys: LintData list) =
        let read = tys |> List.map ofTyData
        if read |> List.forall Option.isSome then Ok (Unifier.tysToDisplayStringsIn model.TypeDefs Source (List.choose id read))
        else Error "It asked to describe something that isn't a type"
    // What an alias, or a nominal type that isn't private, stands for.
    let unfolded (ty: Ty) =
        match ty with
        | TyAlias(_, _, underlying) -> Some underlying
        | TyNominal(_, _, underlying, facts) when not facts.IsPrivate -> Some underlying
        | _ -> None
    // A top-level def's type and the contexts it requires, as an annotation of it writes them.
    let signature (id: SymbolId) =
        model.SymbolTypes
        |> Map.tryFind id
        |> Option.map (fun ty ->
            let contexts = model.ContextTypes |> Map.tryFind id |> Option.defaultValue []
            let named = Signatures.writable model.TypeDefs model.Symbols
            Signatures.typeWithContexts model.TypeDefs Source (named ty) (List.map named contexts))
    // The references to each symbol: the nodes written to refer to it, and to an import the names that came in through it.
    // A def that starts tasks calls, from a node desugaring made, the def the compiler made to run its body in its
    // caller's scope, which is written as itself (see `WrittenReferences`): that call is no reference to it (#3035).
    let references =
        lazy
            (let expressions = model.Syntax |> List.collect SyntaxTree.ofItem |> List.collect SyntaxTree.expressionsWithin
             let written =
                 (expressions |> List.map _.Id)
                 @ ((model.Syntax |> List.collect SyntaxTree.topLevelTypes) @ (expressions |> List.collect SyntaxTree.expressionTypes)
                    |> List.collect TypeExpr.within
                    |> List.map _.Id)
                 |> Set.ofList
             let callsOwnScopeDef (node: NodeId) =
                 not (written.Contains node)
                 && model.CalledReferences
                    |> Map.tryFind node
                    |> Option.bind model.Symbols.TryFind
                    |> Option.exists (fun called -> match Names.ownPart called.Name with TaskScopeSyntax.InCallersScope _ -> true | _ -> false)
             (model.References |> Map.filter (fun node _ -> not (callsOwnScopeDef node)) |> Map.toList)
             @ (model.ImportReferences |> Map.toList)
             |> List.groupBy snd
             |> List.map (fun (symbol, nodes) -> symbol, nodes |> List.map fst |> List.distinct)
             |> Map.ofList)
    // The one name of each context the module can name, by each name it can name it by: of the names that name the
    // same context, `Logger` and `logging.Logger` for one an import lists, the longest, its qualified one (#3622).
    let contextNames =
        lazy
            (let contexts = model.TypeDefs |> Map.toList |> List.filter (fun (_, info) -> info.IsContext)
             contexts
             |> List.map (fun (name, info) ->
                 let same =
                     match info.Symbol with
                     | Some symbol -> contexts |> List.filter (fun (_, other) -> other.Symbol = Some symbol) |> List.map fst
                     | None -> [ name ]
                 name, same |> List.maxBy (fun other -> other.Length, other))
             |> Map.ofList)
    // The context each member of a context the module can name belongs to, by the member's symbol.
    let contextOfMember =
        lazy
            (model.TypeDefs
             |> Map.toSeq
             |> Seq.filter (fun (_, info) -> info.IsContext)
             |> Seq.collect (fun (name, info) -> info.Members |> Map.values |> Seq.map (fun symbol -> symbol, name))
             |> Map.ofSeq)
    // The names of the defs an instance built from attached definitions picks up somewhere in the module.
    let instanceDefinitions =
        lazy
            (model.ContextInstances
             |> Map.values
             |> Seq.collect id
             |> Seq.collect (function
                 | Some instance ->
                     match ContextInstance.unwrapped instance with
                     | InstanceSynthesized members -> members |> List.map snd
                     | InstanceDerived members -> members |> List.map (fun (_, definition, _) -> definition)
                     | InstanceForVariable _
                     | InstanceInScope _
                     | InstanceBuiltIn -> []
                 | None -> [])
             |> Seq.distinct
             |> List.ofSeq)
    // The names the prelude brings into scope: its exported top-level defs that aren't attached to a type. None in the
    // standard library's own modules, which define them.
    let preludeNames =
        lazy
            (if StandardLibrary.isModuleFile model.File then
                 []
             else
                 let preludeFiles = StandardLibrary.moduleFiles StandardLibrary.preludeModuleName |> Set.ofList
                 model.Symbols
                 |> Map.values
                 |> Seq.filter (fun symbol ->
                     symbol.Kind = TopLevelValue && symbol.IsExported && preludeFiles.Contains symbol.Declaration.File && not (symbol.Name.Contains '.'))
                 |> Seq.map _.Name
                 |> Seq.distinct
                 |> List.ofSeq)
    let expressions =
        lazy
            (model.Syntax
             |> List.collect SyntaxTree.ofItem
             |> List.collect SyntaxTree.expressionsWithin
             |> List.map (fun expr -> expr.Id, expr)
             |> Map.ofList)
    let matches =
        lazy
            (model.Syntax
             |> List.collect SyntaxTree.ofItem
             |> List.collect SyntaxTree.expressionsWithin
             |> List.choose (fun expr ->
                 match expr.Kind with
                 | Match(values, arms) -> Some (expr.Id, (values, arms))
                 | _ -> None)
             |> Map.ofList)
    let docComment (comment: DocComment) =
        let documents =
            match comment.Target with
            | DocumentsDeclaration at -> DTag("declaration", span at)
            | DocumentsTag at -> DTag("tag", span at)
            | DocumentsModule -> tag "module"
            | DocumentsNothing -> tag "nothing"
        DRecord [ "span", span comment.Span; "text", DText comment.Text; "documents", documents ]
    let ints (values: int64 seq) = DList(values |> Seq.map DInt |> List.ofSeq)
    fun question ->
        match question with
        | DTag("module", _) -> Ok (LintSyntax.ofModule model.Syntax)
        | DTag("source", _) -> Ok (DText model.Source)
        | DTag("typeOf", DInt node) -> Ok (tyAt model.Types node)
        | DTag("expandedTypeOf", DInt node) -> Ok (model.Types |> Map.tryFind node |> Option.map (Unifier.unalias >> tyData) |> option "unknown")
        | DTag("calleeTypeOf", DInt node) -> Ok (tyAt model.CalleeTypes node)
        | DTag("symbolOf", DInt node) -> Ok (symbolAt model.References node)
        | DTag("importOf", DInt node) -> Ok (symbolAt model.ImportReferences node)
        | DTag("symbol", DInt number) -> Ok (model.Symbols |> Map.tryFind (symbolOf number) |> Option.map symbolData |> option "none")
        | DTag("symbols", _) ->
            let own = model.Symbols |> Map.toList |> List.map snd |> List.filter (fun symbol -> symbol.Declaration.File = model.File && not (SourceSpan.isNone symbol.Declaration))
            Ok (DList(own |> List.sortBy (fun symbol -> symbol.Declaration.Start) |> List.map symbolData))
        | DTag("typeOfSymbol", DInt number) ->
            let id = symbolOf number
            model.SymbolTypes
            |> Map.tryFind id
            |> Option.orElse (model.ImportedContextTypes |> Map.tryFind id |> Option.map fst)
            |> Option.map tyData
            |> option "unknown"
            |> Ok
        | DTag("contextsOf", DInt number) ->
            let id = symbolOf number
            let contexts =
                match model.ContextTypes |> Map.tryFind id with
                | Some contexts -> contexts
                | None -> model.ImportedContextTypes |> Map.tryFind id |> Option.map snd |> Option.defaultValue []
            Ok (DList(List.map tyData contexts))
        | DTag("referencesTo", DInt number) -> Ok (ints (references.Value |> Map.tryFind (symbolOf number) |> Option.defaultValue []))
        | DTag("lowered", DInt node) -> Ok (ints (model.Lowered |> Map.tryFind node |> Option.defaultValue []))
        | DTag("describe", ty) ->
            match ofTyData ty with
            | Some ty -> Ok (DText(Unifier.tyToDisplayString Ascii ty))
            | None -> Error "It asked to describe something that isn't a type"
        | DTag("describeAll", DList tys) -> described tys |> Result.map (List.map DText >> DList)
        | DTag("unfold", ty) ->
            match ofTyData ty with
            | Some ty -> Ok (unfolded ty |> Option.map tyData |> option "none")
            | None -> Error "It asked to unfold something that isn't a type"
        | DTag("signatureOf", DInt number) -> Ok (signature (symbolOf number) |> Option.map DText |> option "none")
        | DTag("coveringArms", arm) ->
            match field "0" arm, field "1" arm with
            | Some(DInt node), Some(DInt index) ->
                match matches.Value |> Map.tryFind node with
                | Some(values, arms) ->
                    Ok (ints (MatchCoverage.covering model.Types values arms (int index) |> Option.defaultValue [] |> List.map int64))
                | None -> Ok (DList [])
            | _ -> Error "It asked which arms cover an arm without saying of which match and which arm"
        | DTag("redundantTypeName", DInt node) -> Ok (DBool(model.RedundantTypeNames.Contains node))
        | DTag("docComments", _) -> Ok (DList(model.DocComments.Value |> List.map docComment))
        | DTag("isContext", DText name) -> Ok (DBool(model.TypeDefs |> Map.tryFind name |> Option.exists _.IsContext))
        | DTag("contextNamed", DText name) -> Ok (contextNames.Value |> Map.tryFind name |> Option.map DText |> option "none")
        | DTag("contextOfMember", DInt node) ->
            Ok (model.References |> Map.tryFind node |> Option.bind contextOfMember.Value.TryFind |> Option.map DText |> option "none")
        | DTag("instanceDefinitions", _) -> Ok (DList(instanceDefinitions.Value |> List.map DText))
        | DTag("preludeNames", _) -> Ok (DList(preludeNames.Value |> List.map DText))
        | DTag("isPure", DInt node) ->
            Ok (DBool(expressions.Value |> Map.tryFind node |> Option.exists (ExpressionPurity.isPure model)))
        | DTag("isCollected", DInt node) -> Ok (DBool(model.Collected.Contains node))
        | DTag("taskResultOf", DInt node) ->
            Ok (model.Types |> Map.tryFind node |> Option.bind TaskScopes.resultOf |> Option.map (Unifier.unalias >> tyData) |> option "none")
        | DTag(name, _) -> Error $"It asked '{name}', which isn't a question a linter can ask"
        | _ -> Error "It asked something that isn't a question"

/// The reports `data`, a list of `nanyx.analysis`'s `Report`s, says a linter made about the module in `file`, or why it
/// isn't a list of reports.
let reports (file: string) (data: LintData) : Result<Report list, string> =
    let spanOf (data: LintData option) =
        match data |> Option.map (fun span -> field "start" span, field "end" span, field "line" span, field "column" span) with
        | Some(Some(DInt start), Some(DInt finish), Some(DInt line), Some(DInt column)) ->
            Some { File = file; Start = int start; End = int finish; StartLine = int line; StartColumn = int column }
        | _ -> None
    let text (data: LintData option) = match data with Some(DText value) -> Some value | _ -> None
    let edit (data: LintData) =
        match spanOf (field "span" data), text (field "newText" data) with
        | Some span, Some newText -> Some ({ Span = span; NewText = newText }: TextEdit)
        | _ -> None
    let fix (data: LintData) =
        match text (field "title" data), field "edits" data with
        | Some title, Some(DList edits) when edits |> List.forall (edit >> Option.isSome) ->
            Some ({ Title = title; Edits = edits |> List.choose edit }: Fix)
        | _ -> None
    let related (data: LintData) =
        match spanOf (field "0" data), text (field "1" data) with
        | Some span, Some what -> Some (span, what)
        | _ -> None
    let report (data: LintData) =
        match text (field "rule" data), spanOf (field "span" data), text (field "message" data), field "subject" data, field "related" data, field "fixes" data with
        | Some rule, Some span, Some message, Some subject, Some(DList relatedTo), Some(DList fixes) when
            (relatedTo |> List.forall (related >> Option.isSome)) && (fixes |> List.forall (fix >> Option.isSome)) ->
            let subject =
                match subject with
                | DTag("some", DText name) -> Some (Some name)
                | DTag("none", _) -> Some None
                | _ -> None
            subject
            |> Option.map (fun subject ->
                { Rule = rule
                  Span = span
                  Message = message
                  Subject = subject
                  Related = relatedTo |> List.choose related
                  Fixes = fixes |> List.choose fix })
        | _ -> None
    match data with
    | DList items ->
        let read = items |> List.map report
        match read |> List.tryFindIndex Option.isNone with
        | Some index -> Error $"Its report at position {index} isn't a `Report`"
        | None -> Ok (read |> List.choose id)
    | _ -> Error "What it gave back isn't a list of reports"

/// What a linter written in Nanyx reports about `model`, run by `run`: given the answers to its questions, in their
/// binary form, it gives its reports in theirs, or why it gave none. A question that can't be answered, or reports that
/// aren't `Report`s, fail it, as the linter host reports (see `Linters`).
let lintWith (run: (byte array -> Result<byte array, string>) -> Result<byte array, string>) (model: SemanticModel) : Report list =
    let answer = answerer model
    let answering (question: byte array) = LintData.ofBytes question |> Result.bind answer |> Result.map LintData.toBytes
    match run answering |> Result.bind LintData.ofBytes |> Result.bind (reports model.File) with
    | Ok reports -> reports
    | Error reason -> failwith reason
