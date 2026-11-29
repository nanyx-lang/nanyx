namespace NyxCompiler

open Parser.Program

/// Bounded types' implied bounds (see `TypeBounds`). A function's signature that names a bounded type at a type
/// variable requires the type's bound as if it wrote it, so `def total: list(Length(a)) -> Length(a)` is read as
/// `[Num(a)] list(Length(a)) -> Length(a)`, and a call passes the instance as for any written context. A type whose
/// definition names a bounded type at one of its own parameters has that bound too, so `type Span(a) = (start:
/// Length(a), end: Length(a))` is read as `type [Num(a)] Span(a) = ...`. The module is read so before it is checked,
/// as dimensions' signatures are (see `DimensionSignatures`).
module internal BoundSignatures =
    /// A bounded type: its parameters' names and its bound.
    type private Bounded = { Parameters: Identifier list; Bound: BoundContext list }

    /// A type definition of the module, top-level or in a block: its name, parameters' names, bound and body.
    type private Definition = { Name: Identifier; Parameters: Identifier list; Bound: BoundContext list; Body: TypeExpr }

    let rec private mentionsVariable (typeExpr: TypeExpr) =
        match typeExpr.Kind with
        | TypeVar _ -> true
        | TypeName name when Names.isTypeVariable name -> true
        | _ -> TypeExpr.children typeExpr |> List.exists mentionsVariable

    /// Each context of the bound of each bounded type `typeExpr` names, applied to that type's arguments, with where the
    /// type is written: `Num` and `[a]` for `Length(a)`.
    let rec private implied (bounded: Map<Identifier, Bounded>) (typeExpr: TypeExpr) : (Identifier * TypeExpr list * SourceSpan) list =
        let own =
            match typeExpr.Kind with
            | TypeApply(name, args) ->
                match bounded |> Map.tryFind name with
                | Some bounded when args.Length = bounded.Parameters.Length ->
                    let argument = List.zip bounded.Parameters args |> Map.ofList
                    bounded.Bound
                    |> List.choose (fun context ->
                        let applied = context.Arguments |> List.map argument.TryFind
                        if applied |> List.forall Option.isSome then Some (context.Context, List.choose id applied, typeExpr.Span) else None)
                | _ -> []
            | _ -> []
        own @ (TypeExpr.children typeExpr |> List.collect (implied bounded))

    /// The bounded types `typeDefs` holds, those the module's imports bring in.
    let private importedBounds (typeDefs: Map<string, TypeDefInfo>) : Map<Identifier, Bounded> =
        typeDefs
        |> Map.filter (fun _ info -> not info.Bound.IsEmpty)
        |> Map.map (fun _ info -> { Parameters = info.Parameters |> List.choose _.Name; Bound = info.Bound })

    /// The type definitions in `module'`: top-level, in module blocks and in the blocks of its values.
    let private definitionsIn (module': TopLevelItem list) : Definition list =
        let ofDefinition name modifiers (parameters: (Identifier * TypeExpr option) list) body =
            { Name = name; Parameters = List.map fst parameters; Bound = TypeDefModifier.bound modifiers; Body = body }
        let rec inItems (items: TopLevelItem list) =
            items
            |> List.collect (fun item ->
                match item.Kind with
                | Def (TypeDef(name, modifiers, parameters, body)) -> [ ofDefinition name modifiers parameters body ]
                | ModuleBlock(_, items) -> inItems items
                | _ -> [])
        let local =
            module'
            |> List.collect SyntaxTree.ofItem
            |> List.collect SyntaxTree.expressionsWithin
            |> List.collect (fun expr ->
                match expr.Kind with
                | Block statements ->
                    statements
                    |> List.choose (fun statement ->
                        match statement.Kind with
                        | TypeDefStatement(name, modifiers, parameters, body) -> Some (ofDefinition name modifiers parameters body)
                        | _ -> None)
                | _ -> [])
        inItems module' @ local

    /// The contexts of `definition`'s bound it doesn't write, which a bounded type it names at its own parameters gives
    /// it: `Num(a)` for a `Span(a)` that holds a `Length(a)`.
    let private inherited (bounded: Map<Identifier, Bounded>) (definition: Definition) : BoundContext list =
        let parameter (argument: TypeExpr) =
            match argument.Kind with
            | TypeVar name
            | TypeName name when List.contains name definition.Parameters -> Some name
            | _ -> None
        let written = definition.Bound |> List.map (fun context -> context.Context, context.Arguments) |> Set.ofList
        implied bounded definition.Body
        |> List.choose (fun (context, args, span) ->
            let parameters = args |> List.map parameter
            if parameters |> List.forall Option.isSome then
                Some { Context = context; Arguments = List.choose id parameters; Span = span }
            else None)
        |> List.filter (fun context -> not (written.Contains(context.Context, context.Arguments)))
        |> List.distinctBy (fun context -> context.Context, context.Arguments)

    /// The bounded types `module'` can name, with what each of its own definitions inherits, until no definition
    /// inherits more: a type that holds a `Span(a)` has `Span`'s inherited bound too.
    let private bounds (typeDefs: Map<string, TypeDefInfo>) (definitions: Definition list) : Map<Identifier, Bounded> * Map<Identifier, BoundContext list> =
        let withOwn (bounded: Map<Identifier, Bounded>) (extra: Map<Identifier, BoundContext list>) =
            definitions
            |> List.fold (fun (acc: Map<Identifier, Bounded>) definition ->
                let bound = definition.Bound @ (extra |> Map.tryFind definition.Name |> Option.defaultValue [])
                if bound.IsEmpty then acc else acc |> Map.add definition.Name { Parameters = definition.Parameters; Bound = bound }) bounded
        let rec settle (extra: Map<Identifier, BoundContext list>) =
            let bounded = withOwn (importedBounds typeDefs) extra
            let next =
                definitions
                |> List.choose (fun definition ->
                    match inherited bounded definition with
                    | [] -> None
                    | contexts -> Some (definition.Name, contexts))
                |> Map.ofList
            if next = extra then bounded, extra else settle next
        settle Map.empty

    /// `typeExpr`, a def's signature, with the contexts the bounded types it names at type variables imply, those it
    /// doesn't write already. Only a function's signature: a value's type can't require a context.
    let private signature (bounded: Map<Identifier, Bounded>) (typeExpr: TypeExpr) : TypeExpr =
        let contexts, inner =
            match typeExpr.Kind with
            | TypeWithContext(contexts, inner) -> contexts, inner
            | _ -> [], typeExpr
        match inner.Kind with
        | TypeFunc _ ->
            let written = contexts |> List.map SyntaxTree.typeText |> Set.ofList
            let required =
                implied bounded inner
                |> List.filter (fun (_, args, _) -> List.exists mentionsVariable args)
                |> List.map (fun (context, args, span) -> TypeExpr.at span (TypeApply(context, args)))
                |> List.distinctBy SyntaxTree.typeText
                |> List.filter (fun context -> not (written.Contains(SyntaxTree.typeText context)))
            if required.IsEmpty then typeExpr else TypeExpr.at typeExpr.Span (TypeWithContext(contexts @ required, inner))
        | _ -> typeExpr

    /// `module'` with each type definition's inherited bound written, and each def's signature, top-level and local,
    /// with its implied bound, given the types its imports bring in, `typeDefs`. It is read before a context's associated
    /// types are written as its last arguments (see `AssociatedTypes`), as a bound's contexts are written without them.
    let ofModule (typeDefs: Map<string, TypeDefInfo>) (module': TopLevelItem list) : TopLevelItem list =
        let bounded, extra = bounds typeDefs (definitionsIn module')
        if bounded.IsEmpty then module'
        else
            let withInherited name modifiers =
                match extra |> Map.tryFind name with
                | Some contexts -> modifiers @ [ Bound contexts ]
                | None -> modifiers
            let read = Option.map (signature bounded)
            let rec inValue (expr: Expression) : Expression =
                let inner = SyntaxTree.mapChildren inValue expr
                match inner.Kind with
                | Block statements ->
                    let statement (statement: Statement) =
                        match statement.Kind with
                        | DefStatement(isExport, name, typeOpt, value) -> { statement with Kind = DefStatement(isExport, name, read typeOpt, value) }
                        | TypeDefStatement(name, modifiers, parameters, body) ->
                            { statement with Kind = TypeDefStatement(name, withInherited name modifiers, parameters, body) }
                        | _ -> statement
                    { inner with Kind = Block (List.map statement statements) }
                | _ -> inner
            let rec inItem (item: TopLevelItem) : TopLevelItem =
                match item.Kind with
                | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, read typeOpt, inValue value)) }
                | Def (TypeDef(name, modifiers, parameters, body)) -> { item with Kind = Def (TypeDef(name, withInherited name modifiers, parameters, body)) }
                | Expr value -> { item with Kind = Expr (inValue value) }
                | ModuleBlock(name, items) -> { item with Kind = ModuleBlock(name, List.map inItem items) }
                | _ -> item
            List.map inItem module'
