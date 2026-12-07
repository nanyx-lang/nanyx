/// What an editor offers to complete. Positions are character offsets into the source as the parser saw it, with
/// line endings normalised to `\n`, as for `Hover`.
module NyxCompiler.Completion

open Parser.Program

/// The values the `use`s around `offset` load, nearest first, each with the span of its `use`: those before `offset`
/// in each block around it, and the `use ... in` whose body it is in.
let internal usesAround (syntax: Module) (offset: int) : (Expression * SourceSpan) list =
    Hover.expressionsAt offset syntax
    |> List.collect (fun expr ->
        match expr.Kind with
        | Block statements ->
            statements
            |> List.choose (fun statement ->
                match statement.Kind with
                | UseStatement value when not (SourceSpan.isNone statement.Span) && statement.Span.End <= offset -> Some (value, statement.Span)
                | _ -> None)
            |> List.rev
        | UseIn(value, body) when Hover.contains offset body.Span -> [ value, expr.Span ]
        | _ -> [])

/// The value defs whose statements contain `offset`, innermost first, each as its name, its annotation, the span of its
/// statement and its value.
let internal defsAround (syntax: Module) (offset: int) : (Identifier * TypeExpr option * SourceSpan * Expression) list =
    let local =
        Hover.expressionsAt offset syntax
        |> List.collect (fun expr ->
            match expr.Kind with
            | Block statements ->
                statements
                |> List.choose (fun statement ->
                    match statement.Kind with
                    | DefStatement(_, name, annotation, value) when Hover.contains offset statement.Span ->
                        Some (name, annotation, statement.Span, value)
                    | _ -> None)
            | _ -> [])
    let rec topLevel (items: TopLevelItem list) =
        items
        |> List.collect (fun item ->
            match item.Kind with
            | Def (ValueDef(_, name, annotation, value)) when Hover.contains offset item.Span -> [ name, annotation, item.Span, value ]
            | ModuleBlock(_, inner) -> topLevel inner
            | _ -> [])
    local @ topLevel syntax

/// The symbol a def declares: the first value of its name declared in its statement, since a def's name comes before
/// its value.
let internal defSymbol (typed: TypedModule) (name: Identifier, _, statement: SourceSpan, _) : Symbol option =
    typed.Symbols
    |> Map.values
    |> Seq.filter (fun symbol ->
        (symbol.Kind = TopLevelValue || symbol.Kind = LocalValue) && symbol.Name = name && SourceSpan.contains statement symbol.Declaration)
    |> Seq.sortBy (fun symbol -> symbol.Declaration.Start)
    |> Seq.tryHead

/// The names that can be written unqualified at `offset` in the compiled root module, one symbol for each name,
/// ordered by name. Where several declarations of a name are in scope, the nearest is the one the name means: the one
/// with the narrowest scope (a parameter before a top-level def, a top-level def before an import), and of equal
/// scopes the one declared last (a def in a block shadows an earlier one of the same name). Names with a dot
/// (`inner.secret`, `string.shout`) are left out: they are reached through what comes before the dot, and so are the
/// standard library's reserved names (see `ReservedNames.isHidden`). Empty when the module did not type-check.
let namesInScope (result: CompileResult) (offset: int) : Symbol list =
    match result.Syntax, result.Typed with
    | Some _, Some typed ->
        typed.Scopes
        |> Map.toSeq
        |> Seq.filter (fun (_, scope) -> scope.Start <= offset && offset < scope.End)
        |> Seq.map (fun (id, scope) -> typed.Symbols.[id], scope)
        |> Seq.filter (fun (symbol, _) -> not (symbol.Name.Contains '.') && not (ReservedNames.isHidden symbol))
        |> Seq.groupBy (fun (symbol, _) -> symbol.Name)
        |> Seq.map (fun (_, candidates) ->
            candidates
            |> Seq.minBy (fun (symbol, scope) -> scope.End - scope.Start, -symbol.Declaration.Start)
            |> fst)
        |> Seq.sortBy (fun symbol -> symbol.Name)
        |> List.ofSeq
    | _ -> []

/// How the type of what completion offers fits the type the code expects where it is written (see
/// `TypedHoles.expectedAt`). What fits is offered first.
type Fit =
    /// A value of the type expected.
    | Value
    /// A function whose result is of the type expected: a call of it fits.
    | Result

/// A name `namesInScope` finds, or a member of a context in scope (see `contextsAt`), with its type as hover writes it
/// (with made-up type variables named by `names`), if it has one, and whether that type is a function's. A member has
/// the name of the context it is of. `Fit` is how its type fits the type expected where it is written, if it does.
type NameInScope = { Symbol: Symbol; Type: string option; IsFunction: bool; Context: string option; Fit: Fit option }

/// The type of a symbol: what inference recorded for a declaration of the module's own, or what its module gave a
/// definition an import brings in. An import's alias has none.
let internal symbolType (typed: TypedModule) (symbol: Symbol) : Ty option =
    typed.SymbolTypes |> Map.tryFind symbol.Id |> Option.orElse (typed.ImportedTypes |> Map.tryFind symbol.Id)

/// Whether a value of type `ty` is a function.
let internal isFunction (ty: Ty) =
    match Unifier.unalias ty with
    | TyFunc _ -> true
    | _ -> false

/// Whether `symbol` is declared in a def's value: a local, a parameter or a pattern variable.
let isLocal (symbol: Symbol) =
    match symbol.Kind with
    | LocalValue
    | Parameter
    | PatternVariable -> true
    | TopLevelValue
    | ImportedModule
    | TypeDefinition
    | ContextMember
    | UnitOfMeasure -> false

/// How a value of type `ty` fits where one of type `expected` goes, if it does. A variable of `ty` stands for any type
/// where it is `generic`, as a top-level def's does (see `TypedHoles.fits`). A value of any type at all fits anywhere,
/// so it says nothing, and is not ranked.
let private fitOf (expected: Ty option) (generic: bool) (ty: Ty option) : Fit option =
    match expected, ty with
    | Some expected, Some ty ->
        match Unifier.unalias ty with
        | TyVar _ -> None
        | _ when TypedHoles.fits generic ty expected -> Some Value
        | TyFunc(_, result, _) when TypedHoles.fits generic result expected -> Some Result
        | _ -> None
    | _ -> None

/// The type the code expects of what is written at `offset` in the compiled root module, if it says.
let private expectedAt (result: CompileResult) (offset: int) : Ty option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed -> TypedHoles.expectedAt (TypedHoles.ofTypedModule typed) syntax offset
    | _ -> None

/// The contexts whose members code at `offset` can call by name, nearest first: those the `use`s around it load, then
/// those each lambda around it is given, innermost first, then those the annotation of each def around it writes. A
/// context variable stands for contexts nobody has named, and is left out.
let private contextsAt (typed: TypedModule) (syntax: Module) (offset: int) : Ty list =
    let ofUses = usesAround syntax offset |> List.choose (fun (value, _) -> typed.ExprTypes.TryFind value.Id)
    let ofLambdas =
        Hover.expressionsAt offset syntax
        |> List.choose (fun expr ->
            match expr.Kind with
            | Lambda _ -> typed.ExprTypes.TryFind expr.Id
            | _ -> None)
        |> List.collect (fun ty ->
            match Unifier.unalias ty with
            | TyFunc(_, _, contexts) -> contexts
            | _ -> [])
    let ofDefs =
        defsAround syntax offset
        |> List.filter (fun (_, annotation, _, _) -> annotation.IsSome)
        |> List.choose (defSymbol typed)
        |> List.collect (fun symbol -> typed.ContextTypes |> Map.tryFind symbol.Id |> Option.defaultValue [])
    ofUses @ Unifier.writtenContexts (ofLambdas @ ofDefs)

/// The members of `context`, a context applied to its arguments, each with its symbol and its type at those arguments.
/// A private context's are left out of any file but the one that declares it, `ownFile`: only its home calls them.
let private membersOf (typed: TypedModule) (ownFile: string option) (context: Ty) : (Symbol * Ty) list =
    match context with
    | TyApply(name, args)
    | TyAlias(name, args, _) ->
        match typed.TypeDefs.TryFind name with
        | Some info when info.IsContext && not (info.IsPrivate && (info.Symbol |> Option.bind typed.Symbols.TryFind |> Option.map _.Declaration.File) <> ownFile) ->
            // A signature leaves out a context's associated types, its last parameters.
            let count = min info.Parameters.Length args.Length
            let subst =
                List.zip (List.truncate count info.Parameters) (List.truncate count args)
                |> List.map (fun (var, arg) -> var.Id, arg)
                |> Map.ofList
            match Unifier.unalias info.Underlying with
            | TyRecord(fields, _) ->
                fields
                |> Map.toList
                |> List.choose (fun (memberName, memberType) ->
                    info.Members
                    |> Map.tryFind memberName
                    |> Option.bind typed.Symbols.TryFind
                    |> Option.map (fun symbol -> symbol, Unifier.apply subst memberType))
            | _ -> []
        | _ -> []
    | _ -> []

/// The member named `name` of a context whose members code at `offset` in the compiled root module can call by name (see
/// `contextsAt`), nearest first, with its type at the context's arguments: `log` in a def whose signature requires
/// `Logger`. `None` when no context in scope has one.
let internal memberInScope (result: CompileResult) (offset: int) (name: string) : (Symbol * Ty) option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let ownFile = syntax |> List.tryHead |> Option.map _.Span.File
        contextsAt typed syntax offset
        |> List.tryPick (fun context -> membersOf typed ownFile context |> List.tryFind (fun (symbol, _) -> symbol.Name = name))
    | _ -> None

/// The names of `namesInScope` that code can write, and the members of the contexts in scope (see `contextsAt`), with
/// their types, ordered by name: a custom pattern's def is used by its tags, not its name (see `PatternSyntax`), and is
/// left out. A member is called by its name where its context is given, so it hides a top-level def or an import of
/// its name, and a local hides it.
let typedNamesInScope (names: TypeNotation) (result: CompileResult) (offset: int) : NameInScope list =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        let expected = expectedAt result offset
        let named (symbol: Symbol) (ty: Ty option) (context: string option) =
            { Symbol = symbol
              Type = ty |> Option.map (Unifier.tyToDisplayString names)
              IsFunction = ty |> Option.exists isFunction
              Context = context
              Fit = fitOf expected (symbol.Kind = TopLevelValue) ty }
        let inScope =
            namesInScope result offset
            |> List.filter (fun symbol -> (PatternSyntax.shapeOf symbol.Name).IsNone)
            |> List.map (fun symbol -> named symbol (symbolType typed symbol) None)
        let locals = inScope |> List.filter (fun name -> isLocal name.Symbol) |> List.map _.Symbol.Name |> Set.ofList
        let ownFile = syntax |> List.tryHead |> Option.map _.Span.File
        let members =
            contextsAt typed syntax offset
            |> List.collect (fun context ->
                membersOf typed ownFile context
                |> List.map (fun (symbol, ty) -> named symbol (Some ty) (FunctionContexts.contextName context)))
            |> List.distinctBy _.Symbol.Name
            |> List.filter (fun item -> not (locals.Contains item.Symbol.Name))
        let memberNames = members |> List.map _.Symbol.Name |> Set.ofList
        (inScope |> List.filter (fun name -> isLocal name.Symbol || not (memberNames.Contains name.Symbol.Name))) @ members
        |> List.sortBy _.Symbol.Name
    | _ -> []

type MemberKind =
    /// A field of a record.
    | Field
    /// A property a built-in type has: a string's `length`.
    | Property
    /// A definition written after the prefix: `foo` in `m.foo`, `uppercase` in `string.uppercase`.
    | Definition
    /// A further prefix: `string` in `t.string.uppercase`.
    | Prefix

/// What can follow a dot, with its type as hover writes it, if it has one, the symbol of a definition, and the type of
/// the record a field is of, by which its doc comment is found (see `Documentation.Reader.ForPart`). `Fit` is how its
/// type fits the type expected of the path it ends, if it does.
type Member = { Name: string; Kind: MemberKind; Type: string option; IsFunction: bool; Symbol: Symbol option; Record: Ty option; Fit: Fit option }

/// The fields of a record type, or of the record a named type stands for. An open record's are the ones it lists.
let rec private recordFields (ty: Ty) : Map<string, Ty> option =
    match Unifier.unalias ty with
    | TyRecord(fields, _)
    | TyOpenRecord(fields, _) -> Some fields
    | RecursiveNominals.Nominal(_, _, underlying, _) -> recordFields underlying
    | _ -> None

/// The type of the value `path` names at `offset`: `None` if its first name is not a value in scope there (an
/// import's alias, a type's name), and `Some None` if it is but its type, or that of a field the rest of the path
/// reads, is not known.
let private valueType (typed: TypedModule) (result: CompileResult) (offset: int) (path: string list) : Ty option option =
    match path with
    | first :: rest ->
        namesInScope result offset
        |> List.tryFind (fun symbol -> symbol.Name = first && symbol.Kind <> ImportedModule)
        |> Option.map (fun symbol ->
            rest |> List.fold (fun ty field -> ty |> Option.bind recordFields |> Option.bind (Map.tryFind field)) (symbolType typed symbol))
    | [] -> None

/// What can follow a dot on a value of type `valueType`, ordered by name: the fields of its record type, or the
/// built-in properties of its type, each with how it fits `expected`. A tuple's numbered items are left out, and a value
/// whose type is not yet known has none.
let private valueMembers (names: TypeNotation) (expected: Ty option) (valueType: Ty option) : Member list =
    let typeOf ty = Some (Unifier.tyToDisplayString names ty)
    let fields =
        valueType
        |> Option.bind recordFields
        |> Option.map (fun fields ->
            fields
            |> Map.toList
            |> List.filter (fun (name, _) -> not (System.Char.IsDigit name.[0]))
            |> List.map (fun (name, ty) ->
                { Name = name; Kind = Field; Type = typeOf ty; IsFunction = isFunction ty; Symbol = None; Record = valueType; Fit = fitOf expected false (Some ty) }))
        |> Option.defaultValue []
    let properties =
        match valueType with
        | Some ty ->
            Infer.builtInPropertyNames
            |> List.choose (fun name ->
                Infer.builtInProperty ty name
                |> Option.map (fun (_, propertyTy) ->
                    { Name = name; Kind = Property; Type = typeOf propertyTy; IsFunction = false; Symbol = None; Record = None
                      Fit = fitOf expected false (Some propertyTy) }))
        | None -> []
    fields @ properties |> List.sortBy (fun item -> item.Name)

/// What can follow `path` and a dot at `offset` in the compiled root module, ordered by name, where `path` is the
/// names written before the dot (`p`, or `p`, `inner` for `p.inner.`), and `offset` is where the path starts. If the
/// first is a value in scope there, these are the fields of its record type, followed through the rest of the path, or
/// the built-in properties of its type (a string's `length`); a tuple's numbered items are left out, and a value whose
/// type is not yet known has none. Otherwise they are the module's names written under the path as a prefix (see
/// `TypedModule.ModuleNames`): an import's exports under its alias (`m.`), or definitions attached to a type
/// (`string.`). A dot on a value never reaches a definition attached to its type: that is a pipe's (see
/// `pipeTargetsAt`). Each has how it fits the type expected of the path there. Empty when the module did not
/// type-check.
let membersAt (names: TypeNotation) (result: CompileResult) (offset: int) (path: string list) : Member list =
    let typeOf ty = Some (Unifier.tyToDisplayString names ty)
    let expected = expectedAt result offset
    match result.Typed with
    | Some typed ->
        match valueType typed result offset path with
        | Some pathType -> valueMembers names expected pathType
        | None ->
            let prefix = String.concat "." path + "."
            typed.ModuleNames
            |> Map.toList
            // A custom pattern's def is used by its tags, not its name.
            |> List.filter (fun (name, _) -> name.StartsWith(prefix, System.StringComparison.Ordinal) && (PatternSyntax.shapeOf name).IsNone)
            |> List.map (fun (name, id) ->
                let after = name.Substring prefix.Length
                match after.IndexOf '.' with
                | -1 ->
                    let ty = symbolType typed typed.Symbols.[id]
                    { Name = after; Kind = Definition; Type = ty |> Option.bind typeOf; IsFunction = ty |> Option.exists isFunction
                      Symbol = Some typed.Symbols.[id]; Record = None; Fit = fitOf expected true ty }
                | dot -> { Name = after.Substring(0, dot); Kind = Prefix; Type = None; IsFunction = false; Symbol = None; Record = None; Fit = None })
            // A prefix shared by several names is offered once; a definition of the same name comes first.
            |> List.sortBy (fun item -> item.Name, item.Kind <> Definition)
            |> List.distinctBy (fun item -> item.Name)
    | None -> []

/// What can follow a dot that starts a shorthand lambda's body (`{ .name }`) at `offset` in the compiled root module:
/// the members of the innermost such lambda's argument there, as `membersAt` gives them for a value. Empty when there
/// is no such lambda at `offset`, or the module did not type-check.
let implicitArgumentMembersAt (names: TypeNotation) (result: CompileResult) (offset: int) : Member list =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        Hover.expressionsAt offset syntax
        |> List.tryFind (fun expr ->
            match expr.Kind with
            | Lambda([ (name, _) ], _, _) -> name = implicitArgument
            | _ -> false)
        |> Option.bind (fun lambda -> typed.ExprTypes |> Map.tryFind lambda.Id)
        |> Option.map (fun ty ->
            match Unifier.unalias ty with
            | TyFunc(argument, _, _) -> valueMembers names None (Some argument)
            | _ -> [])
        |> Option.defaultValue []
    | _ -> []

/// A function a pipe can call, with its symbol and its type as hover writes it, if it has one. `IsAttached` when it is
/// a definition attached to the piped value's type, written without the type's name.
type PipeTarget = { Name: string; Type: string option; IsFunction: bool; IsAttached: bool; Symbol: Symbol }

/// What can follow `\` at `offset` in the compiled root module, where `path` names the value piped (`s`, or `p`,
/// `inner` for `p.inner \`; empty when what is piped is not a name). First the definitions attached to the value's
/// type, under each name a pipe resolves it by (see `Infer.attachedTypeNames`: `string` for a string, `list` for a
/// list), nearest name first, as a pipe resolves them; then the functions in scope, which a pipe calls when no
/// attached definition has the name. Only the functions in scope when the value's type is not known.
let pipeTargetsAt (names: TypeNotation) (result: CompileResult) (offset: int) (path: string list) : PipeTarget list =
    match result.Typed with
    | Some typed ->
        let describe (ty: Ty option) = ty |> Option.map (Unifier.tyToDisplayString names), ty |> Option.exists isFunction
        let attached =
            valueType typed result offset path
            |> Option.flatten
            |> Option.map Infer.attachedTypeNames
            |> Option.defaultValue []
            |> List.collect (fun typeName ->
                let prefix = typeName + "."
                typed.ModuleNames
                |> Map.toList
                |> List.choose (fun (name, id) ->
                    let after = if name.StartsWith(prefix, System.StringComparison.Ordinal) then name.Substring prefix.Length else ""
                    if after.Length = 0 || after.Contains '.' then None
                    else
                        let ty, isFunction = describe (symbolType typed typed.Symbols.[id])
                        Some { Name = after; Type = ty; IsFunction = isFunction; IsAttached = true; Symbol = typed.Symbols.[id] }))
            |> List.distinctBy (fun target -> target.Name)
        let functions =
            typedNamesInScope names result offset
            |> List.filter (fun name -> name.IsFunction)
            |> List.map (fun name -> { Name = name.Symbol.Name; Type = name.Type; IsFunction = true; IsAttached = false; Symbol = name.Symbol })
        (attached |> List.sortBy (fun target -> target.Name)) @ functions
    | None -> []
