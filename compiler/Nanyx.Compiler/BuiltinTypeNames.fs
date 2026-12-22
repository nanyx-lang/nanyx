namespace NyxCompiler

open Parser.Program
open NyxCompiler.ExpressionRewrites

/// The names of the built-in types. `Utf8String`, `List`, `Map`, `Set`, `Array`, `Int64`, `Float64` and `Boolean` are
/// the types, and `string`, `list` and the rest (`int`, `float` and `bool` for the last three) are keyword aliases that
/// mean exactly them, before the dot of an attached definition (`def Utf8String.trim` is `def string.trim`) as in a
/// type (`List(Int64)` is `list(int)`). The compiler works with the alias, so it prints `list(string)`: this pass writes
/// each type's name as its alias before inference (#692). `Int`, `Float`, `Bool` and `String` are not types, and are an
/// error with a fix that writes `int`, `float`, `bool` and `string`. The type of `()` is written `()`: `unit` and `Unit` in a type are an
/// error with a fix that writes it (#2630). The sized numbers' former names, `I32` and `F64`, are an error with a fix that
/// writes their names, `Int32` and `Float64` (#3894, #4062). `Map` and `Set` are printed so too (`TypePrinting.writtenName`),
/// though the compiler works with `map` and `set`, as it does `list` for `List`; `map` and `set` written in a type or
/// before a dot are their former names, an error with a fix that writes `Map` or `Set` (#3920, #4063). `seq` and `byte` are
/// written as their types, `Sequence` and `UInt8` (see `ShorthandNames`).
module internal BuiltinTypeNames =
    /// Each built-in type's name and the alias the compiler works with.
    let private aliases =
        Map.ofList
            [ "Utf8String", "string"
              "List", Lists.typeName
              "Map", Maps.typeName
              "Set", Sets.typeName
              "Array", Arrays.typeName
              WideNumberNames.int64, "int"
              WideNumberNames.float64, "float"
              "Boolean", "bool" ]

    /// The alias the compiler works with for the built-in type `written` names, as `int` for `Int64`; none for any other
    /// name.
    let aliasOf (written: string) : string option = aliases |> Map.tryFind written

    /// Each spelling that is not a type and the alias to write instead.
    let private notTypes = Map.ofList [ "Int", "int"; "Float", "float"; "Bool", "bool"; "Char", Chars.name; "String", "string" ]

    /// The error for `written`, which is not a type, at `span`, with the fix that writes `alias`.
    let private error (span: SourceSpan) (written: string) (alias: string) : Diagnostic =
        { (Diagnostics.at DiagnosticCodes.NotABuiltInType span $"A built-in type's name is in lower case: write '{alias}'" |> Diagnostics.about written) with
            Fixes = [ { Title = $"Write `{alias}`"; Edits = [ { Span = span; NewText = alias } ] } ] }

    /// Each former name of a sized number type and its name now (see `SizedNumber.formerNames`).
    let private formerNames = Map.ofList SizedNumber.formerNames

    /// The error for `written`, the former name of the type `name`, a sized number's or `Map`'s or `Set`'s, at `span`,
    /// with the fix that writes `name`.
    let private formerNameError (span: SourceSpan) (written: string) (name: string) : Diagnostic =
        { (Diagnostics.at DiagnosticCodes.NotABuiltInType span $"'{written}' is the former name of '{name}': write '{name}'" |> Diagnostics.about written) with
            Fixes = [ { Title = $"Write `{name}`"; Edits = [ { Span = span; NewText = name } ] } ] }

    /// The error for `written` at `span`, if it is not a type or is a sized number's former name, and what it is read
    /// as: the alias of the type it should be.
    let private notAType (span: SourceSpan) (written: string) : (Diagnostic * string) option =
        match notTypes |> Map.tryFind written, formerNames |> Map.tryFind written with
        | Some alias, _ -> Some (error span written alias, alias)
        | None, Some name -> Some (formerNameError span written name, aliases |> Map.tryFind name |> Option.defaultValue name)
        | None, None -> None

    /// The former names of `Map` and `Set`, the names the compiler works with, each with the type's name. Only a type, or
    /// the type before a dot, is reported: `map` and `set` on their own are values' names, as `list.map` is.
    let private formerCollectionNames = Map.ofList [ Maps.typeName, "Map"; Sets.typeName, "Set" ]

    /// The names `()`'s type is not written by, though the compiler calls it `unit`.
    let private unitNames = set [ "unit"; "Unit" ]

    /// The error for `written`, one of `unitNames`, written as a type at `span`, with the fix that writes `()`.
    let private unitError (span: SourceSpan) (written: string) : Diagnostic =
        { (Diagnostics.at DiagnosticCodes.NotABuiltInType span $"The type of `()` is written '()', not '{written}'" |> Diagnostics.about written) with
            Fixes = [ { Title = "Write `()`"; Edits = [ { Span = span; NewText = "()" } ] } ] }

    /// The part of `span`, where `name` is written, that its `length` characters from `offset` are written at.
    let private partOf (span: SourceSpan) (offset: int) (length: int) : SourceSpan =
        if SourceSpan.isNone span then span
        else { span with Start = span.Start + offset; End = span.Start + offset + length; StartColumn = span.StartColumn + offset }

    /// Where each local value named as a shorthand is in scope, `byte` in `{ byte -> byte.size }`: from its lambda, its
    /// arm's patterns or the end of its def to the end of what it is in. There, `byte.size` reads the value.
    let private shorthandScopes (declared: DeclaredNames) (module': Module) : (string * int * int) list =
        let isShorthand (name: string) = (ShorthandNames.typeOf name).IsSome
        if not (declared |> Map.exists (fun _ names -> names |> List.exists (fst >> isShorthand))) then []
        else
            module'
            |> List.collect SyntaxTree.ofItem
            |> List.collect SyntaxTree.expressionsWithin
            |> List.collect (fun expr ->
                match expr.Kind with
                | Lambda(parameters, _, _) ->
                    parameters |> List.filter (fst >> isShorthand) |> List.map (fun (name, _) -> name, expr.Span.Start, expr.Span.End)
                | Match(_, arms)
                | Except(_, arms) ->
                    arms
                    |> List.collect (fun (patterns, body) ->
                        let start = patterns |> List.tryHead |> Option.map _.Span |> Option.filter (SourceSpan.isNone >> not) |> Option.defaultValue body.Span
                        declared
                        |> Map.tryFind (body.Id, ArmBody)
                        |> Option.defaultValue []
                        |> List.filter (fst >> isShorthand)
                        |> List.map (fun (name, _) -> name, start.Start, body.Span.End))
                | Block statements ->
                    statements
                    |> List.choose (fun statement ->
                        match statement.Kind with
                        | DefStatement(_, name, _, _) when isShorthand name -> Some (name, statement.Span.End, expr.Span.End)
                        | _ -> None)
                | _ -> [])

    /// `module'` with each built-in type's name written as its alias, and an error for each `Int`, `Float`, `Bool` and `String`,
    /// and for each sized number's former name, which is written as its alias or its name too, so that it is reported once: the type a definition is attached to or a
    /// qualified name reaches through (`Utf8String.trim`, `t.List.map`), a type written in an annotation (`List(int)`),
    /// and `Int`, `Float`, `Bool` or `String` named on its own as a value. A name the module defines as a type of its own, as
    /// `type Set(a) = ...`, is that type and is left as it is. `declared` gives where each definition's name is written.
    let replace (declared: DeclaredNames) (module': Module) : Module * Diagnostic list =
        let errors = ResizeArray<Diagnostic>()
        let rec ownTypeNames (items: TopLevelItem list) =
            items
            |> List.collect (function
                | Kind (Def (TypeDef(name, _, _, _))) -> [ name ]
                | Kind (ModuleBlock(_, inner)) -> ownTypeNames inner
                | _ -> [])
        let own = Set.ofList (ownTypeNames module')
        // `map` and `set` where the module declares a value of that name, which before a dot in an expression may be
        // that value, as `set` is in `{ set -> set.length }`: there they are not reported (#3920).
        let boundFormer =
            declared
            |> Map.toSeq
            |> Seq.filter (fun ((_, declarer), _) ->
                match declarer with
                | DefValue
                | LambdaParameters
                | ArmBody -> true
                | _ -> false)
            |> Seq.collect snd
            |> Seq.map fst
            |> Seq.filter formerCollectionNames.ContainsKey
            |> Set.ofSeq
        // The alias `written` at `span` stands for, reporting it if it is not a type; `inExpression` when it is written
        // before a dot in an expression.
        let tryAliasIn (inExpression: bool) (span: SourceSpan) (written: string) =
            if own.Contains written || (inExpression && boundFormer.Contains written) then
                None
            else if formerCollectionNames.ContainsKey written then
                // Reported, and left as it is, since it is the name the compiler works with.
                errors.Add(formerNameError span written formerCollectionNames.[written])
                None
            else
                match aliases |> Map.tryFind written |> Option.orElse (ShorthandNames.typeOf written), notAType span written with
                | Some alias, _ -> Some alias
                | None, Some (diagnostic, alias) ->
                    errors.Add diagnostic
                    Some alias
                | None, None -> None
        let tryAlias = tryAliasIn false

        // `name` with the type its last part is attached to written as its alias; `span` is where `name` is written, and
        // `isUse` is false for a definition's name.
        let qualifiedName (isUse: bool) (span: SourceSpan) (name: Identifier) : Identifier =
            let parts = name.Split('.')
            if parts.Length < 2 then
                name
            else
                let typeIndex = parts.Length - 2
                let offset = parts |> Array.take typeIndex |> Array.sumBy (fun part -> part.Length + 1)
                let written = parts.[typeIndex]
                let alias = tryAliasIn isUse (partOf span offset written.Length) written
                match alias with
                | Some alias ->
                    parts.[typeIndex] <- alias
                    String.concat "." parts
                | None -> name

        let qualified = qualifiedName true

        let localShorthands = shorthandScopes declared module'
        // `name` as `qualified` writes it, but where what is before its dot is a local value named as a shorthand: that
        // is the value's field, `byte.size`, or a call inference settles (see `InferCalls.inferCall`).
        let qualifiedOrLocal (span: SourceSpan) (name: Identifier) =
            let isLocal =
                localShorthands
                |> List.exists (fun (shorthand, start, finish) -> name.StartsWith $"{shorthand}." && start <= span.Start && span.Start < finish)
            if isLocal then name else qualified span name

        // `name`, undotted, reported if it is `Int`, `Float`, `Bool`, `String` or a sized number's former name; it is left
        // as written, since no value has the alias's name.
        let unqualified (span: SourceSpan) (name: Identifier) =
            if not (name.Contains '.') && not (own.Contains name) then
                notAType (partOf span 0 name.Length) name |> Option.iter (fst >> errors.Add)

        let rec typeExpr (t: TypeExpr) : TypeExpr =
            let renamed (written: string) =
                let span = partOf t.Span 0 written.Length
                if unitNames.Contains written && not (own.Contains written) then
                    // Reported, and read as `()`'s type, so that nothing else is reported for it.
                    errors.Add(unitError span written)
                    "unit"
                else
                    tryAlias span written |> Option.defaultValue written
            // The name is renamed first, so that errors are reported in the order the names are written.
            let t =
                match t.Kind with
                | TypeName name -> { t with Kind = TypeName(renamed name) }
                | TypeApply(name, args) -> { t with Kind = TypeApply(renamed name, args) }
                | _ -> t
            TypeExpr.mapChildren typeExpr t

        let typeParameters = List.map (fun (name, constraintOpt) -> name, constraintOpt |> Option.map typeExpr)

        // A def's name is written where the parser declared it, by the node of its value.
        let defName (value: Expression) (name: Identifier) =
            let span = declared |> Map.tryFind (value.Id, DefValue) |> Option.bind List.tryHead |> Option.map snd |> Option.defaultValue SourceSpan.none
            qualifiedName false span name

        let expression =
            mapExpressionKinds (fun current kind ->
                match kind with
                | IdentifierExpr name ->
                    unqualified current.Span name
                    IdentifierExpr(qualifiedOrLocal current.Span name)
                | FunctionCall(name, rangeOpt, args) ->
                    let span = rangeOpt |> Option.defaultValue current.Span
                    unqualified span name
                    FunctionCall(qualifiedOrLocal span name, rangeOpt, args)
                | Pipe(value, name, rangeOpt, args) -> Pipe(value, qualified (rangeOpt |> Option.defaultValue SourceSpan.none) name, rangeOpt, args)
                // An attached definition used as a value, `List.map`, is read as a member access.
                | MemberAccess({ Kind = IdentifierExpr written } as typeName, memberName, rangeOpt) ->
                    let renamed = qualifiedOrLocal typeName.Span $"{written}.{memberName}"
                    let dot = renamed.LastIndexOf '.'
                    MemberAccess({ typeName with Kind = IdentifierExpr(renamed.Substring(0, dot)) }, renamed.Substring(dot + 1), rangeOpt)
                | Lambda(parameters, body, takesUnit) -> Lambda(parameters |> List.map (fun (name, typeOpt) -> name, typeOpt |> Option.map typeExpr), body, takesUnit)
                | ContextMemberAccess(ctxType, memberName) -> ContextMemberAccess(typeExpr ctxType, memberName)
                | ContextMemberCall(ctxType, memberName, args) -> ContextMemberCall(typeExpr ctxType, memberName, args)
                | TypeValue written -> TypeValue(typeExpr written)
                | Block statements ->
                    Block(
                        statements
                        |> List.map (fun statement ->
                            match statement.Kind with
                            | DefStatement(isExport, name, typeOpt, value) ->
                                { statement with Kind = DefStatement(isExport, defName value name, typeOpt |> Option.map typeExpr, value) }
                            | TypeDefStatement(name, modifiers, parameters, body) ->
                                { statement with Kind = TypeDefStatement(name, modifiers, typeParameters parameters, typeExpr body) }
                            | ImportStatement _
                            | UseStatement _
                            | ExprStatement _
                            | AttributeStatement _ -> statement))
                | other -> other)

        let rec item (topLevel: TopLevelItem) : TopLevelItem =
            match topLevel.Kind with
            | Def (ValueDef(isExport, name, typeOpt, value)) ->
                { topLevel with Kind = Def (ValueDef(isExport, defName value name, typeOpt |> Option.map typeExpr, expression value)) }
            | Def (TypeDef(name, modifiers, parameters, body)) ->
                { topLevel with Kind = Def (TypeDef(name, modifiers, typeParameters parameters, typeExpr body)) }
            | Expr value -> { topLevel with Kind = Expr (expression value) }
            | ModuleBlock(name, items) -> { topLevel with Kind = ModuleBlock(name, items |> List.map item) }
            | ModuleDecl _
            | Import _
            | ReExport _
            | Attribute _
            | DimensionDecl _
            | UnitDecl _ -> topLevel

        let replaced = module' |> List.map item
        // `Int.toString` is reported both as the member access and as the identifier it reads.
        replaced, errors |> Seq.distinctBy _.Span |> Seq.sortBy (fun error -> error.Span |> Option.map _.Start |> Option.defaultValue -1) |> List.ofSeq
