/// What an editor shows when the pointer rests on an expression: its inferred type, after its name on a name.
/// Positions are character offsets into the source as the parser saw it, with line endings normalised to `\n`.
module NyxCompiler.Hover

open Parser.Program

/// What a hover shows, a type or a declaration written with its type (`def name: type`, `type Name = ...`), and the
/// span of the syntax it describes. `Note` is a sentence about it to show after it, such as what kind of nominal type
/// it is and where it is declared.
type HoverInfo = { Type: string; Span: SourceSpan; Note: string option }

/// Whether `span`, a real one, covers the character at `offset`.
let internal contains (offset: int) (span: SourceSpan) =
    not (SourceSpan.isNone span) && span.Start <= offset && offset < span.End

/// The expressions directly inside `expr`, including those in its statements, match arms and patterns.
let rec private children (expr: Expression) : Expression list =
    match expr.Kind with
    | LiteralExpr _
    | UnitExpr
    | IdentifierExpr _
    | ContextMemberAccess _
    | TypeValue _ -> []
    | FunctionCall(_, _, args)
    | ContextMemberCall(_, _, args) -> args
    | Lambda(_, body, _)
    | ContextNames(_, body) -> [ body ]
    | BinaryOp(_, _, left, right) -> [ left; right ]
    | Pipe(value, _, _, args) -> value :: args
    | Block statements -> statements |> List.collect statementExpressions
    | Match(values, arms) ->
        values @ (arms |> List.collect (fun (patterns, armExpr) -> (patterns |> List.collect Pattern.expressions) @ [ armExpr ]))
    | Except(value, arms) -> value :: Pattern.armExpressions arms @ (arms |> List.map snd)
    | TupleExpr items
    | ListExpr items -> items
    | RecordExpr fields ->
        fields |> List.map (function NamedField(_, value) | PositionalField value -> value)
    | TagExpr(_, payload) -> Option.toList payload
    | IfExpr(cond, thenExpr, elseExpr) -> [ cond; thenExpr; elseExpr ]
    | MemberAccess(target, _, _) -> [ target ]
    | UseIn(value, body) -> [ value; body ]
    | WorkflowBindExpr(_, value)
    | WorkflowReturnExpr value -> [ value ]
    | InterpolatedString parts -> parts |> List.choose (function StringExpr value -> Some value | StringText _ -> None)

and private statementExpressions (statement: Statement) : Expression list =
    match statement.Kind with
    | DefStatement(_, _, _, value)
    | ExprStatement value
    | UseStatement value -> [ value ]
    | TypeDefStatement _
    | ImportStatement _
    | AttributeStatement _ -> []

/// The expressions whose spans contain `offset`, innermost first. Only expressions that contain the offset are
/// searched, and those without a span of their own (made-up parents), so a lookup is proportional to depth.
let expressionsAt (offset: int) (module': Module) : Expression list =
    // Each expression found is pushed before its children are searched, so they end up in front of it.
    let rec search (found: Expression list) (expr: Expression) : Expression list =
        if contains offset expr.Span then children expr |> List.fold search (expr :: found)
        elif SourceSpan.isNone expr.Span then children expr |> List.fold search found
        else found
    module' |> List.collect SyntaxTree.ofItem |> List.fold search []

/// `expr` and every expression inside it, each before those inside it, and each arm of a match with the expressions in
/// its patterns before its body (see `SyntaxTree.expressionsWithinBy`).
let expressionsWithin (expr: Expression) : Expression list = SyntaxTree.expressionsWithinBy children expr

/// Every expression in `module'`, each before those inside it.
let allExpressions (module': Module) : Expression list =
    module' |> List.collect SyntaxTree.ofItem |> List.collect expressionsWithin

/// The type expressions whose spans contain `offset`, innermost first.
let typeExprsAt (offset: int) (module': Module) : TypeExpr list =
    let rec search (found: TypeExpr list) (typeExpr: TypeExpr) : TypeExpr list =
        if contains offset typeExpr.Span then TypeExpr.children typeExpr |> List.fold search (typeExpr :: found)
        else found
    let written =
        (module' |> List.collect SyntaxTree.topLevelTypes) @ (expressionsAt offset module' |> List.collect SyntaxTree.expressionTypes)
    written |> List.fold search []

/// The span of a call's or pipe's function name, or of an operator, when it has one.
let private calleeSpan (expr: Expression) =
    match expr.Kind with
    | FunctionCall(_, nameSpan, _)
    | BinaryOp(_, nameSpan, _, _)
    | Pipe(_, _, nameSpan, _) -> nameSpan
    | _ -> None

/// The type `symbol` is declared with, generic, and the contexts it requires: for one of the module's own, its type and
/// `TypedModule.ContextTypes`'; for one an import brings in, `ImportedContextTypes`' or else its `ImportedTypes`' type.
let internal declaredType (typed: TypedModule) (symbol: Symbol) : (Ty * Ty list) option =
    match typed.SymbolTypes |> Map.tryFind symbol.Id with
    | Some general -> Some (general, typed.ContextTypes |> Map.tryFind symbol.Id |> Option.defaultValue [])
    | None ->
        typed.ImportedContextTypes
        |> Map.tryFind symbol.Id
        |> Option.orElse (typed.ImportedTypes |> Map.tryFind symbol.Id |> Option.map (fun ty -> ty, []))

/// The contexts the def `symbol` requires, a top-level or local one of the module's own or one an import brings in (see
/// `declaredType`), and the type `ty` it has where it is hovered, with the contexts instantiated as `ty` is: at a call,
/// `[Show(int)]` for the `int` it is called with.
let private withContextsAt (typed: TypedModule) (symbol: Symbol) (ty: Ty) : Ty * Ty list =
    match declaredType typed symbol with
    | Some (general, (_ :: _ as contexts)) ->
        match Solving.unify [ general, ty, Equal, SourceSpan.none ] with
        // A context variable stands for the contexts it is bound to here, if any.
        | Ok subst -> Unifier.apply subst ty, contexts |> List.map (Unifier.apply subst) |> FunctionContexts.flatten |> Unifier.writtenContexts
        | Error _ -> ty, []
    | _ -> ty, []

/// What a hover on a name shows, `typeWritten` being its type as written for a reader: a top-level def as its
/// declaration would write it, by the name it is declared under, `topLevelName` (see `Signatures.declaredName`),
/// `def name: type`, a custom pattern's def as the pattern's declaration, `pattern int -> #Even | #Odd` (see
/// `Signatures.patternDeclaration`), any other value as `name: type`.
let private declared (topLevelName: string) (symbol: Symbol) (typeWritten: string) =
    match Signatures.patternDeclaration symbol.Name typeWritten, symbol.Kind with
    | Some pattern, _ -> pattern
    | None, TopLevelValue -> $"def {CodeNames.written topLevelName}: {typeWritten}"
    | None, LocalValue
    | None, Parameter
    | None, PatternVariable
    | None, ContextMember -> $"{Names.written symbol.Name}: {typeWritten}"
    | None, ImportedModule
    | None, TypeDefinition
    | None, UnitOfMeasure -> typeWritten

/// The custom pattern whose tag an arm of a match around `offset` uses where `offset` is, as its def's symbol and type,
/// and the span of the tag, `#Num` in `#Num(f)`: the pattern in scope there that returns the tag, the one of narrowest
/// scope if several do, as a local pattern shadows a top-level one.
let private patternUseAt (syntax: Module) (typed: TypedModule) (offset: int) : (Ty * Symbol * SourceSpan) option =
    let tagAt (pattern: Pattern) =
        let parts = match pattern.Kind with AndPattern parts -> parts | _ -> [ pattern ]
        parts
        |> List.tryPick (fun part ->
            match part.Kind with
            | TagPattern(tag, _)
            | ArgumentTagPattern(tag, _, _) when PatternSyntax.isPatternTag tag ->
                let tagSpan = { part.Span with End = part.Span.Start + 1 + tag.Length }
                if contains offset tagSpan then Some (tag, tagSpan) else None
            | _ -> None)
    let used =
        expressionsAt offset syntax
        |> List.tryPick (fun expr ->
            match expr.Kind with
            | Match(_, arms)
            | Except(_, arms) -> arms |> List.tryPick (fst >> List.tryPick tagAt)
            | _ -> None)
    used
    |> Option.bind (fun (tag, span) ->
        typed.Scopes
        |> Map.toSeq
        |> Seq.filter (fun (_, scope) -> scope.Start <= offset && offset < scope.End)
        |> Seq.map (fun (id, scope) -> typed.Symbols.[id], scope)
        |> Seq.filter (fun (symbol, _) -> PatternSyntax.shapeOf symbol.Name |> Option.exists (fun shape -> List.contains tag shape.Tags))
        |> Seq.sortBy (fun (_, scope) -> scope.End - scope.Start)
        |> Seq.tryPick (fun (symbol, _) -> declaredType typed symbol |> Option.map (fun (ty, _) -> ty, symbol, span)))

/// The tag written at `offset` in the compiled root module, without its `#`, with the type of the value it makes or is
/// matched against where that is known: `circle` in `#circle(2.0)`, in a match arm's `#circle(r)`, or in a type. The
/// type is a tag value's, or a match's value's for a tag a whole arm's pattern starts with; `None` for any other.
let tagAt (result: CompileResult) (offset: int) : (Identifier * Ty option) option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let written (span: SourceSpan) (tag: Identifier) = contains offset { span with End = span.Start + 1 + tag.Length }
        let typeOf (expr: Expression) = typed.ExprTypes |> Map.tryFind expr.Id
        let inPattern (matched: Ty option) (pattern: Pattern) =
            Pattern.within pattern
            |> List.tryPick (fun part ->
                match part.Kind with
                | TagPattern(tag, _)
                | ArgumentTagPattern(tag, _, _) when written part.Span tag ->
                    Some (tag, if obj.ReferenceEquals(part, pattern) then matched else None)
                | _ -> None)
        let inExpression () =
            expressionsAt offset syntax
            |> List.tryPick (fun expr ->
                match expr.Kind with
                | TagExpr(tag, _) when written expr.Span tag -> Some (tag, typeOf expr)
                | Match(values, arms) ->
                    let matched = match values with [ value ] -> typeOf value | _ -> None
                    arms |> List.tryPick (fst >> List.tryPick (inPattern matched))
                | Except(_, arms) -> arms |> List.tryPick (fst >> List.tryPick (inPattern None))
                | _ -> None)
        let inType () =
            typeExprsAt offset syntax
            |> List.tryPick (fun typeExpr ->
                match typeExpr.Kind with
                | TypeTag(tag, _) when written typeExpr.Span tag -> Some (tag, None)
                | _ -> None)
        inExpression () |> Option.orElseWith inType
    | _ -> None

/// The field named at `offset` in the compiled root module, with the type of the record it is of where that is known:
/// `x` in `p.x`, with `p`'s type, or a field's name where a record type declares it.
let fieldAt (result: CompileResult) (offset: int) : (Identifier * Ty option) option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let read () =
            expressionsAt offset syntax
            |> List.tryPick (fun expr ->
                match expr.Kind with
                | MemberAccess(target, name, Some span) when contains offset span -> Some (name, typed.ExprTypes |> Map.tryFind target.Id)
                | _ -> None)
        let declared () =
            typed.Declared
            |> Map.toSeq
            |> Seq.tryPick (fun ((_, declarer), names) ->
                match declarer with
                | RecordTypeFields -> names |> List.tryFind (snd >> contains offset) |> Option.map (fun (name, _) -> name, None)
                | _ -> None)
        read () |> Option.orElseWith declared
    | _ -> None

/// Each name the imports of `syntax` list to bring in unqualified, `Shape` and `Logger` in
/// `import shapes as shapes & (Shape, Logger)`, with its span.
let internal selectedNames (syntax: Module) : (Identifier * SourceSpan) list =
    let rec items (module': Module) =
        module'
        |> List.collect (fun item ->
            match item.Kind with
            | ModuleBlock(_, inner) -> items inner
            | Import imports -> imports
            | ReExport import -> [ import ]
            | _ -> [])
    items syntax |> List.collect (fun import -> import.Selection |> Option.defaultValue [])

/// The name an import lists at `offset`, `Shape` in `import shapes as shapes & (Shape, Logger)`, with its span.
let private selectedNameAt (syntax: Module) (offset: int) : (Identifier * SourceSpan) option =
    selectedNames syntax |> List.tryFind (fun (_, span) -> contains offset span)

/// The name at `offset` that an import of the module compiled as `file` lists to bring in unqualified, `Shape` in
/// `import shapes as shapes & (Shape, Logger)`, with what it names in the imported module, a type, a context or a def,
/// and the span of the name (#3624). `None` anywhere else, and for a name that names nothing the import brings in.
let internal importedNameAt (file: string) (syntax: Module) (typed: TypedModule) (offset: int) : (Symbol * SourceSpan) option =
    selectedNameAt syntax offset
    |> Option.bind (fun (name, span) ->
        // The import's own symbol, by the span of the import, is named as its names are qualified (`shapes.Shape`).
        let qualified =
            typed.ImportedFiles
            |> Map.tryPick (fun id _ ->
                let symbol = typed.Symbols.[id]
                if symbol.Declaration.File = file && contains span.Start symbol.Declaration then
                    typed.ModuleNames |> Map.tryFind $"{symbol.Name}.{name}"
                else None)
        let typeNamed () = typed.TypeDefs |> Map.tryFind name |> Option.bind _.Symbol
        // An import with no alias, `import shapes as (area)`, brings the name in only as it is (#3978).
        let unqualified () =
            typed.ModuleNames
            |> Map.tryFind name
            |> Option.filter (fun id -> typed.Symbols |> Map.tryFind id |> Option.exists (fun symbol -> symbol.Declaration.File <> file))
        qualified
        |> Option.orElseWith typeNamed
        |> Option.orElseWith unqualified
        |> Option.bind (fun id -> typed.Symbols |> Map.tryFind id)
        |> Option.map (fun symbol -> symbol, span))

/// What hover describes at `offset` in the compiled root module, as `typeAt` finds it: its type there, the symbol of
/// the name it is, if it is one, and its span.
let internal hoveredAt (syntax: Module) (typed: TypedModule) (offset: int) : (Ty * Symbol option * SourceSpan) option =
    let referenced (expr: Expression) = WrittenReferences.symbolOf typed expr.Id
    // Only the module's own declarations have types recorded, so no imported one is found here.
    let declarations =
        typed.SymbolTypes
        |> Seq.choose (fun entry ->
            let symbol = typed.Symbols.[entry.Key]
            if contains offset symbol.Declaration then Some (entry.Value, Some symbol, symbol.Declaration) else None)
        |> List.ofSeq
    let candidates =
        // A declaration's name is written as it is, so it comes before any expression of the same span.
        (declarations |> List.map (fun (ty, symbol, span) -> ty, symbol, span, System.Int32.MaxValue, 0))
        // So is a custom pattern's tag in a match arm, which names the pattern.
        @ (patternUseAt syntax typed offset |> Option.toList |> List.map (fun (ty, symbol, span) -> ty, Some symbol, span, System.Int32.MaxValue, 0))
        @ (expressionsAt offset syntax
        |> List.mapi (fun depth expr ->
            let callee =
                match calleeSpan expr with
                // What syntax is desugared to (`__pow` for `**`) is not a name the user wrote: the expression is hovered.
                | Some nameSpan when contains offset nameSpan && not (referenced expr |> Option.exists ReservedNames.isHidden) ->
                    typed.CalleeTypes
                    |> Map.tryFind expr.Id
                    |> Option.map (fun ty -> WrittenReferences.calleeType typed expr.Id ty, referenced expr, nameSpan, depth, 0)
                | _ -> None
            let name =
                match expr.Kind with
                | IdentifierExpr _ -> referenced expr
                | _ -> None
            let own = typed.ExprTypes |> Map.tryFind expr.Id |> Option.map (fun ty -> ty, name, expr.Span, depth, 1)
            Option.toList callee @ Option.toList own)
        |> List.concat)
        // A `_` in a type shows what it was inferred to be.
        @ (typeExprsAt offset syntax
        |> List.choose (fun typeExpr ->
            match typeExpr.Kind with
            | TypeHole -> typed.ExprTypes |> Map.tryFind typeExpr.Id |> Option.map (fun ty -> ty, None, typeExpr.Span, 0, 0)
            | _ -> None))
    match candidates with
    | [] -> None
    | _ ->
        // Depth counts outwards from the innermost; a callee's name is inside its call, so it comes first.
        let ty, symbol, span, _, _ =
            candidates |> List.minBy (fun (_, _, span, depth, rank) -> span.End - span.Start, -depth, rank)
        Some (ty, symbol, span)

/// `ty`, the type `symbol` has where it is hovered, as hover writes it after the name: after the contexts it requires
/// there (see `withContextsAt`), with the types and contexts it names named by `rename` (see `Signatures.relativeAt`).
let internal typeWrittenAt (names: TypeNotation) (rename: Ty -> Ty) (typed: TypedModule) (symbol: Symbol option) (ty: Ty) =
    let ty, contexts =
        match symbol with
        | Some symbol -> withContextsAt typed symbol ty
        | None -> ty, []
    Signatures.typeWithContexts typed.TypeDefs names (rename ty) (List.map rename contexts)

/// How many characters of a default hover writes before it cuts it to `…`.
let defaultCut = 24

/// `ty`, the type `symbol` has where it is hovered, at `offset` in `syntax`, as hover writes it: after the contexts it
/// requires there (see `withContextsAt`) and the name (see `declared`), with the types and contexts written as the code
/// there writes them (see `Signatures.relativeAt`): `Tx`, not `transactions.Tx`, after `import transactions` of a `module
/// transactions =` block. A def's parameters' defaults and `?` are written in it, but where
/// the def is a value (`asValue`), which nothing fills in (see `FieldDefaults.shownWithDefaults`).
let private writtenAt (names: TypeNotation) (syntax: Module) (offset: int) (typed: TypedModule) (symbol: Symbol option) (asValue: bool) (ty: Ty) =
    let ty, spliced =
        match symbol |> Option.bind (fun symbol -> typed.ParameterDefaults |> Map.tryFind symbol.Id) with
        | Some defaults when not asValue -> FieldDefaults.shownWithDefaults defaults.Texts defaults.Optional (Some defaultCut) ty
        | _ -> ty, id
    let typeWritten = spliced (typeWrittenAt names (Signatures.relativeAt typed.TypeDefs syntax offset) typed symbol ty)
    symbol
    |> Option.map (fun symbol -> declared (Signatures.declaredName syntax symbol) symbol typeWritten)
    |> Option.defaultValue typeWritten

/// The hover for what `hoveredAt` found at `offset` in `syntax` (see `typeAt`), a name used as a value if `asValue`. A
/// measured value's says what units make values of its dimension (see `DimensionHover`).
let private hoverOf (names: TypeNotation) (syntax: Module) (offset: int) (typed: TypedModule) (asValue: bool) (ty: Ty, symbol: Symbol option, span: SourceSpan) : HoverInfo =
    let note =
        match Unifier.unalias ty with
        | TyMeasure(dimension, _) -> DimensionHover.unitsNote typed dimension
        | _ -> None
    { Type = writtenAt names syntax offset typed symbol asValue ty; Span = span; Note = note }

/// The hover for the expression at `offset` in the compiled root module: the type of the narrowest expression
/// there that has one, or of the function itself on a call's function name or an operator, where it is
/// instantiated at that call, or of what a declaration's own name declares (a def, a parameter, a pattern variable),
/// or of the custom pattern whose tag a match arm uses (see `patternUseAt`), or of what a `_` in a type was inferred to be, with made-up type variables named by `names`. On a name, the
/// declaration's own or one that refers to it, the type comes after the name (see `declared`), and a def shows the
/// contexts it requires too: a top-level def, the module's own or an imported one, and a local def that writes them.
/// `None` when the module did not type-check or nothing typed is at `offset`.
///
/// The narrowest span wins rather than the deepest node, because a made-up node can sit inside the syntax it
/// stands for: a `for` loop's element is an identifier spanning all of the loop's arms. Of equal spans the
/// outermost wins, for the same reason: the parameters a shorthand match lambda makes up span the whole lambda.
let typeAt (names: TypeNotation) (result: CompileResult) (offset: int) : HoverInfo option =
    // A type is written a level at a time, and can nest thousands deep, as checking it does (#3119).
    Nanyx.LargeStack.run <| fun () ->
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        hoveredAt syntax typed offset
        |> Option.map (fun ((_, _, span) as hovered) ->
            // A name written alone, not called, is the def as a value.
            let asValue = expressionsAt offset syntax |> List.exists (fun expr -> expr.Span = span && (match expr.Kind with IdentifierExpr _ -> true | _ -> false))
            hoverOf names syntax offset typed asValue hovered)
    | _ -> None

/// The hover on a def an import lists at `offset`, `area` in `import shapes as (area)`, as on a use of it: its
/// declaration (see `importedNameAt`). A type or a context it lists is hovered as its definition (see
/// `Definition.typeDefinitionAt`). `None` anywhere else.
let importedValueAt (names: TypeNotation) (file: string) (result: CompileResult) (offset: int) : HoverInfo option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        importedNameAt file syntax typed offset
        |> Option.filter (fun (symbol, _) -> symbol.Kind <> TypeDefinition)
        |> Option.bind (fun (symbol, span) ->
            declaredType typed symbol
            |> Option.map (fun (ty, _) -> { Type = writtenAt names syntax offset typed (Some symbol) false ty; Span = span; Note = None }))
    | _ -> None

/// The hover on a unit or a dimension at `offset` in the compiled root module (see `DimensionHover`): the unit of a number
/// with a unit, `ms` in `500ms`, a dimension's name in a type, `Time` in `Time(int)`, a `unit` declaration, or a
/// `dimension` declaration. `None` when none is there.
let unitAt (result: CompileResult) (offset: int) : HoverInfo option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let hover (span: SourceSpan) (written: string, note: string option) = { Type = written; Span = span; Note = note }
        let dimensionNamed (name: Identifier) = typed.TypeDefs |> Map.tryFind name |> Option.filter _.IsDimension
        let literal =
            expressionsAt offset syntax
            |> List.tryPick (fun expr ->
                match expr.Kind with
                | LiteralExpr(UnitLit(_, unitName)) when offset >= expr.Span.End - unitName.Length ->
                    typed.Units
                    |> Map.tryFind unitName
                    |> Option.map (fun info -> hover { expr.Span with Start = expr.Span.End - unitName.Length } (DimensionHover.ofUnit typed info))
                | _ -> None)
        let rec items (module': Module) = module' |> List.collect (fun item -> match item.Kind with ModuleBlock(_, inner) -> items inner | _ -> [ item ])
        let declaration () =
            items syntax
            |> List.filter (fun item -> contains offset item.Span)
            |> List.tryPick (fun item ->
                match item.Kind with
                | UnitDecl(_, name, _, _) -> typed.Units |> Map.tryFind name |> Option.map (DimensionHover.ofUnit typed >> hover item.Span)
                | DimensionDecl(_, name, _, _) -> dimensionNamed name |> Option.map (DimensionHover.ofDimension typed >> hover item.Span)
                | _ -> None)
        let inType () =
            typeExprsAt offset syntax
            |> List.tryPick (fun typeExpr ->
                match typeExpr.Kind with
                | TypeName name
                | TypeApply(name, _) when contains offset { typeExpr.Span with End = typeExpr.Span.Start + name.Length } ->
                    dimensionNamed name
                    |> Option.map (DimensionHover.ofDimension typed >> hover { typeExpr.Span with End = typeExpr.Span.Start + name.Length })
                | _ -> None)
        literal |> Option.orElseWith inType |> Option.orElseWith declaration
    | _ -> None

/// What is before the dot of the qualified name at `offset`, where `offset` is on it, with its span: `int` in
/// `int.toString(n)`, `n \int.toString`, `int.toString` as a value, or `def int.double`. `None` for a local value's
/// name, as `list` in `{ list -> list.length }`.
let private qualifierAt (syntax: Module) (typed: TypedModule) (offset: int) : (Identifier * SourceSpan) option =
    let before (name: Identifier) (span: SourceSpan) =
        match name.LastIndexOf '.' with
        | dot when dot > 0 ->
            let qualifier = { span with End = span.Start + dot }
            if contains offset qualifier then Some (name.Substring(0, dot), qualifier) else None
        | _ -> None
    let used () =
        expressionsAt offset syntax
        |> List.tryPick (fun expr ->
            match expr.Kind with
            | FunctionCall(name, Some span, _)
            | Pipe(_, name, Some span, _) -> before name span
            | MemberAccess({ Kind = IdentifierExpr name } as target, _, _) when contains offset target.Span -> Some (name, target.Span)
            | IdentifierExpr name -> before name expr.Span
            | _ -> None)
    let declared () =
        typed.Declared
        |> Map.toSeq
        |> Seq.tryPick (fun ((_, declarer), names) -> if declarer = DefValue then names |> List.tryPick (fun (name, span) -> before name span) else None)
    let isLocal (name: Identifier) =
        typed.Scopes
        |> Map.exists (fun id scope ->
            contains offset scope
            && (let symbol = typed.Symbols.[id]
                symbol.Name = name && (symbol.Kind = LocalValue || symbol.Kind = Parameter || symbol.Kind = PatternVariable)))
    used () |> Option.orElseWith declared |> Option.filter (fst >> isLocal >> not)

/// The hover on a built-in type's name, such as `int`, `Int64` or `List`, written in a type in the compiled root module at
/// `offset`, or before the dot of a definition attached to it: what the type is, and what a shorthand stands for (see
/// `BuiltInTypeHover`). `None` when none is there, or when the module defines a type of that name, which is that type.
let builtInTypeAt (result: CompileResult) (offset: int) : HoverInfo option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let named (name: Identifier) (span: SourceSpan) =
            if contains offset span && not (typed.TypeDefs.ContainsKey name) then
                BuiltInTypeHover.describe name |> Option.map (fun (written, note) -> { Type = written; Span = span; Note = Some note })
            else
                None
        typeExprsAt offset syntax
        |> List.tryPick (fun typeExpr ->
            match typeExpr.Kind with
            | TypeName name -> named name typeExpr.Span
            | TypeApply(name, _) -> named name { typeExpr.Span with End = typeExpr.Span.Start + name.Length }
            | _ -> None)
        |> Option.orElseWith (fun () -> qualifierAt syntax typed offset |> Option.bind (fun (name, span) -> named name span))
    | _ -> None

/// The hover on an `ok` at `offset` in the compiled root module, in a value, a pattern or a type: that it is `#some()`.
/// `None` elsewhere, and on a `#some()` written out, which the parser reads as the same tag but is longer.
let okAt (result: CompileResult) (offset: int) : HoverInfo option =
    match result.Syntax with
    | None -> None
    | Some syntax ->
        let isWritten (tag: Identifier) (span: SourceSpan) =
            tag = OkSyntax.tag && contains offset span && span.End - span.Start = OkSyntax.keyword.Length
        let around = expressionsAt offset syntax
        let inPatterns (patterns: Pattern list) =
            patterns
            |> List.collect Pattern.within
            |> List.tryPick (fun pattern ->
                match pattern.Kind with
                | TagPattern(tag, _) when isWritten tag pattern.Span -> Some (false, pattern.Span)
                | _ -> None)
        let inExpression () =
            around
            |> List.tryPick (fun expr ->
                match expr.Kind with
                | TagExpr(tag, _) when isWritten tag expr.Span -> Some (false, expr.Span)
                | Match(_, arms)
                | Except(_, arms) -> arms |> List.collect fst |> inPatterns
                | _ -> None)
        let inType () =
            typeExprsAt offset syntax
            |> List.tryPick (fun typeExpr ->
                match typeExpr.Kind with
                | TypeTag(tag, _) when isWritten tag typeExpr.Span -> Some (true, typeExpr.Span)
                | _ -> None)
        inExpression ()
        |> Option.orElseWith inType
        |> Option.map (fun (isType, span) ->
            let written, note = BuiltInTypeHover.describeOk isType
            { Type = written; Span = span; Note = Some note })

/// The hover on a `???` at `offset` in the compiled root module whose expected type the code around it says (see
/// `TypedHoles`): that type, with made-up type variables named by `names`, and what would fill it. `None` on anything
/// else, and on a hole whose type nothing says, which `typeAt` shows as `undefined`.
let holeAt (names: TypeNotation) (result: CompileResult) (offset: int) : HoverInfo option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let atOffset =
            expressionsAt offset syntax
            |> List.tryFind (fun expr -> expr.Kind = IdentifierExpr ImplicitNames.notImplemented && contains offset expr.Span)
        atOffset
        |> Option.bind (fun hole ->
            TypedHoles.holes (TypedHoles.ofTypedModule typed) syntax
            |> Map.tryFind hole.Span
            |> Option.map (fun found ->
                let written = Unifier.tyToDisplayStringIn typed.TypeDefs names
                { Type = written found.Expected
                  Span = hole.Span
                  Note = Some $"`???` stands for code not written yet: {TypedHoles.describe written found}." }))
    | _ -> None

/// A module a hover is on: the file it is read from, as its spans name it (see `ImportedFile`), the name it is shown
/// by, and the span of the syntax that names it.
type ModuleHover = { File: string; Name: string; Span: SourceSpan }

/// The names around `offset` that an import's alias can qualify, each with its node and its span, which starts where
/// the name does: an identifier, a call's or a pipe's function name, or a type's name.
let private writtenNames (syntax: Module) (offset: int) : (NodeId * Identifier * SourceSpan) list =
    let ofExpr (expr: Expression) =
        match expr.Kind with
        | IdentifierExpr name -> Some (expr.Id, name, expr.Span)
        | FunctionCall(name, nameSpan, _) -> Some (expr.Id, name, nameSpan |> Option.defaultValue expr.Span)
        | Pipe(_, name, Some nameSpan, _) -> Some (expr.Id, name, nameSpan)
        | _ -> None
    let ofTypeExpr (typeExpr: TypeExpr) =
        match typeExpr.Kind with
        | TypeName name
        | TypeApply(name, _) -> Some (typeExpr.Id, name, typeExpr.Span)
        | _ -> None
    (expressionsAt offset syntax |> List.choose ofExpr) @ (typeExprsAt offset syntax |> List.choose ofTypeExpr)

/// The module named at `offset` in the compiled root module, compiled as `file` (empty for source compiled directly):
/// by the file's own `module` line, by an import (its path or its alias, not a name it lists), or by the alias that qualifies a name an
/// import brought in (`m` in `m.foo`). An import is shown by the name its module declares. `None` anywhere else, and
/// when the module did not type-check.
let moduleAt (file: string) (result: CompileResult) (offset: int) : ModuleHover option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let imported (import: SymbolId) (span: SourceSpan) =
            typed.ImportedFiles
            |> Map.tryFind import
            |> Option.map (fun found -> { File = found.File; Name = found.Name |> Option.defaultValue typed.Symbols[import].Name; Span = span })
        // A `module name =` block is left as a `module` declaration over the block's text, of the block's qualified name,
        // before the block's items (see `Signatures.declaredName`), so it names the block only where none of them is, and
        // by the name the block declares.
        let ownModule () =
            let isDeclaration (item: TopLevelItem) = match item.Kind with ModuleDecl _ -> true | _ -> false
            let others = syntax |> List.filter (isDeclaration >> not)
            if others |> List.exists (fun item -> contains offset item.Span) then None
            else
                syntax
                |> List.filter (fun item -> isDeclaration item && contains offset item.Span)
                |> List.sortBy (fun item -> item.Span.End - item.Span.Start)
                |> List.tryHead
                |> Option.bind (fun item ->
                    match item.Kind with
                    | ModuleDecl(_, name) ->
                        let isBlock = others |> List.exists (fun other -> SourceSpan.contains item.Span other.Span)
                        Some { File = file; Name = (if isBlock then Names.ownPart name else name); Span = item.Span }
                    | _ -> None)
        // A name the import lists is what it names, not the module (see `importedNameAt`).
        let import () =
            if (selectedNameAt syntax offset).IsSome then None
            else
            typed.ImportedFiles
            |> Map.tryPick (fun import _ ->
                let declaration = typed.Symbols[import].Declaration
                if declaration.File = file && contains offset declaration then imported import declaration else None)
        let qualifier () =
            writtenNames syntax offset
            |> List.tryPick (fun (node, name, span) ->
                typed.ImportReferences
                |> Map.tryFind node
                |> Option.bind (fun import ->
                    let alias = typed.Symbols[import].Name
                    let aliasSpan = { span with End = span.Start + alias.Length }
                    if name.StartsWith(alias + ".", System.StringComparison.Ordinal) && contains offset aliasSpan then imported import aliasSpan
                    else None))
        ownModule () |> Option.orElseWith import |> Option.orElseWith qualifier
    | _ -> None
