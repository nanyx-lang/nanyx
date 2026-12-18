/// Defaults on the named fields of a `type` (see the records page of the docs), `timeout: Time = 30.s`. Each is
/// declared as a private function attached to the type, of no arguments, that gives the default (see
/// `FieldDefaultSyntax`), so its names resolve where it is written, and it is evaluated each time it is filled in. A
/// literal whose expected type is the type, and a call of its constructor, fill in each field with a default that they
/// leave out: the type checker gives the field the type the type declares it at, and the backend is given a call of
/// the function in its place.
module internal NyxCompiler.FieldDefaults

open Parser.Program
open NyxCompiler.InferState

/// Whether `field` is a positional field, whose name is its index.
let private isPositional (field: Identifier) = field |> Seq.forall System.Char.IsDigit

/// The defaults on the named fields of `body`, a record type a `type` declares, with their fields and the types they
/// are declared at.
let private namedDefaults (body: TypeExpr) : (Identifier * TypeExpr * Expression) list =
    match body.Kind with
    | TypeRecord fields ->
        fields
        |> List.choose (function
            | TypeField(field, _, Some fieldType, Some value) when not (isPositional field) -> Some (field, fieldType, value)
            | _ -> None)
    | _ -> []

/// The parameters a def's annotation, or a context member's type, writes: the record its function type takes.
let rec private parametersOf (annotation: TypeExpr) : TypeExpr option =
    match annotation.Kind with
    | TypeWithContext(_, body) -> parametersOf body
    | TypeFunc(input, _) -> Some input
    | _ -> None

/// A default this pass declares a function for: the function's name, the field or parameter it is the default of, the
/// type that is declared at, and the default.
type private Default =
    { Name: Identifier
      Field: Identifier
      Type: TypeExpr
      Value: Expression }

/// Whether `fieldType` and `value`, a field's or a parameter's type and default, are what `x?: T` is read as.
let private isOptional (fieldType: TypeExpr) (value: Expression) =
    match fieldType, Some value with
    | OptionalFieldSyntax.Declared _ -> true
    | _ -> false

/// Whether `fieldType`, a parameter's, takes a type, as `into: Type(a)` does.
let private isTypeParameter (fieldType: TypeExpr) =
    match fieldType.Kind with
    | TypeKeyword
    | TypeArgument _ -> true
    | TypeApply(typeName, _) -> TypeValues.isTypeName typeName
    | _ -> false

/// The defaults of the parameters of the def `name` its annotation `annotation` writes. A type parameter's, `into:
/// Type(a)`, is an error of its own (see `TypeArguments`).
let private signatureDefaults (name: Identifier) (annotation: TypeExpr) : Default list =
    parametersOf annotation
    |> Option.map namedDefaults
    |> Option.defaultValue []
    |> List.filter (fun (_, fieldType, _) -> not (isTypeParameter fieldType))
    |> List.map (fun (field, fieldType, value) -> { Name = ParameterDefaultSyntax.defName name field; Field = field; Type = fieldType; Value = value })

/// The lambda `value`, a def's value, is, under a `rec` if it is written with one, with its parameters.
let private lambdaOf (value: Expression) : (Expression * (Identifier * TypeExpr option) list) option =
    match value.Kind with
    | Lambda(args, _, _) -> Some (value, args)
    | FunctionCall(name, _, [ { Kind = Lambda(args, _, _) } as inner ]) when name = RecSyntax.builtIn -> Some (inner, args)
    | _ -> None

/// The defaults, and `?`, the parameters `args` of a lambda write (see `LambdaDefaultSyntax`), as those of the def `name`:
/// one marked optional is `#some(T) | #none` with the default `#none`, and one whose type isn't written is of the type
/// its default is.
let private lambdaDefaults (name: Identifier) (args: (Identifier * TypeExpr option) list) : Default list =
    args
    |> List.choose (fun (parameter, typeOpt) ->
        let defaultOf (fieldType: TypeExpr) (value: Expression) = Some { Name = ParameterDefaultSyntax.defName name parameter; Field = parameter; Type = fieldType; Value = value }
        match typeOpt with
        | LambdaDefaultSyntax.Defaulted(written, Some value) -> defaultOf (written |> Option.defaultWith (fun () -> TypeExpr.at value.Span TypeHole)) value
        | LambdaDefaultSyntax.Defaulted(written, None) ->
            let fieldType, none = OptionalFieldSyntax.declared (written |> Option.defaultWith (fun () -> TypeExpr.synthetic TypeHole))
            defaultOf fieldType none
        | _ -> None)

/// The defaults of the parameters of the def `name`, whose value is `value`: those its signature writes, if it has one,
/// or else those the lambda that is its value writes.
let private defDefaults (name: Identifier) (annotation: TypeExpr option) (value: Expression) : Default list =
    match annotation, lambdaOf value with
    | Some annotation, _ -> signatureDefaults name annotation
    | None, Some (_, args) -> lambdaDefaults name args
    | None, None -> []

/// The defaults of the parameters of each member of the context `name`, whose members `body` declares, with each
/// member's name.
let private memberDefaults (name: Identifier) (body: TypeExpr) : (Identifier * Default list) list =
    match body.Kind with
    | TypeRecord fields ->
        fields
        |> List.choose (function
            | TypeField(memberName, _, Some memberType, _) ->
                match signatureDefaults $"{name}.{memberName}" memberType with
                | [] -> None
                | defaults -> Some (memberName, defaults)
            | _ -> None)
    | _ -> []

/// The defaults on the fields of the type `name`, whose body is `body`.
let private typeDefaults (name: Identifier) (body: TypeExpr) : Default list =
    namedDefaults body |> List.map (fun (field, fieldType, value) -> { Name = FieldDefaultSyntax.defName name field; Field = field; Type = fieldType; Value = value })

/// The defaults a top-level item declares itself: on the fields of a `type`, on the parameters of a def, or on the
/// parameters of a context's members.
let private ownDefaults (item: TopLevelItem) : Default list =
    match item.Kind with
    | Def (TypeDef(name, modifiers, _, body)) when List.contains Context modifiers -> memberDefaults name body |> List.collect snd
    | Def (TypeDef(name, _, _, body)) -> typeDefaults name body
    | Def (ValueDef(_, name, annotation, value)) -> defDefaults name annotation value
    | _ -> []

/// The local defs written in `item`'s expressions, each with its annotation, if it has one, and its value.
let private localDefs (item: TopLevelItem) : (Identifier * TypeExpr option * Expression) list =
    SyntaxTree.ofItem item
    |> List.collect SyntaxTree.expressionsWithin
    |> List.collect (fun expr ->
        match expr.Kind with
        | Block statements ->
            statements |> List.choose (fun statement ->
                match statement.Kind with
                | DefStatement(_, name, annotation, value) -> Some (name, annotation, value)
                | _ -> None)
        | _ -> [])

/// Every default `items` declares, at the top level and in the defs of their values, and on the fields of the types of
/// their module blocks.
let rec private allDefaults (items: Module) : Default list =
    items
    |> List.collect (fun item ->
        match item.Kind with
        | ModuleBlock(_, blockItems) ->
            blockItems
            |> List.collect (fun blockItem ->
                match blockItem.Kind with
                | Def (TypeDef(name, modifiers, _, body)) when not (List.contains Context modifiers) -> typeDefaults name body
                | ModuleBlock _ -> allDefaults [ blockItem ]
                | _ -> [])
        | _ -> ownDefaults item @ (localDefs item |> List.collect (fun (name, annotation, value) -> defDefaults name annotation value)))

/// The defaults of the parameters each def and context's member of `module'` declares, by the node of the def's value,
/// or of the context's body and the member's name, for its symbol to take (see `InferState.DeclaredParameterDefaults`).
let parameterDefaultsOf (texts: Map<NodeId, string>) (module': Module) : Map<NodeId * string, NamedDefaults> =
    let named (defaults: Default list) =
        { Defaults = defaults |> List.map (fun d -> d.Field, d.Name) |> Map.ofList
          Texts = defaults |> List.choose (fun d -> texts |> Map.tryFind d.Value.Id |> Option.map (fun text -> d.Field, text)) |> Map.ofList
          Optional = defaults |> List.filter (fun d -> isOptional d.Type d.Value) |> List.map _.Field |> Set.ofList }
    let ofDef (name: Identifier) (annotation: TypeExpr option) (value: Expression) =
        match defDefaults name annotation value with
        | [] -> None
        | defaults -> Some ((value.Id, ""), named defaults)
    module'
    |> List.collect (fun item ->
        let own =
            match item.Kind with
            | Def (TypeDef(name, modifiers, _, body)) when List.contains Context modifiers ->
                memberDefaults name body |> List.map (fun (memberName, defaults) -> (body.Id, memberName), named defaults)
            | Def (ValueDef(_, name, annotation, value)) -> ofDef name annotation value |> Option.toList
            | _ -> []
        own @ (localDefs item |> List.choose (fun (name, annotation, value) -> ofDef name annotation value)))
    |> Map.ofList

/// The function that gives the default `value`, named `name`, declared at `fieldType`.
let private declaration (d: Default) : Definition =
    let span = d.Value.Span
    let signature = TypeExpr.at span (TypeFunc(TypeExpr.at span TypeUnit, d.Type))
    ValueDef(false, d.Name, Some signature, Expression.at span (Lambda([], d.Value, false)))

/// `expr` with the function that gives each default of the parameters of a local def declared before the def.
let rec private withLocalDeclarations (expr: Expression) : Expression =
    let expr = SyntaxTree.mapChildren withLocalDeclarations expr
    match expr.Kind with
    | Block statements ->
        let declared (statement: Statement) =
            match statement.Kind with
            | DefStatement(_, name, annotation, value) ->
                defDefaults name annotation value
                |> List.map (fun d ->
                    match declaration d with
                    | ValueDef(isExport, defName, signature, value) -> Statement.at d.Value.Span (DefStatement(isExport, defName, signature, value))
                    | TypeDef _ -> statement)
            | _ -> []
        { expr with Kind = Block(statements |> List.collect (fun statement -> declared statement @ [ statement ])) }
    | _ -> expr

/// `items` with the function that gives each default declared: after the `type`, the context or the def it belongs to,
/// or before the local def, in a block. In module blocks, only the fields of a `type` have defaults.
let rec private withDeclarations (topLevel: bool) (items: Module) : Module =
    items
    |> List.collect (fun item ->
        match item.Kind with
        | ModuleBlock(name, blockItems) -> [ { item with Kind = ModuleBlock(name, withDeclarations false blockItems) } ]
        | Def (TypeDef(name, modifiers, _, body)) when not topLevel && not (List.contains Context modifiers) ->
            item :: (typeDefaults name body |> List.map (fun d -> TopLevelItem.at d.Value.Span (Def (declaration d))))
        | _ when not topLevel -> [ item ]
        | _ ->
            let item =
                match item.Kind with
                | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, typeOpt, withLocalDeclarations value)) }
                | Expr value -> { item with Kind = Expr (withLocalDeclarations value) }
                | _ -> item
            item :: (ownDefaults item |> List.map (fun d -> TopLevelItem.at d.Value.Span (Def (declaration d)))))

/// The errors at the defaults and `?` written in lambdas where they can't be: in the lambda of a def that has a signature,
/// which writes them instead, with a fix that moves each there; and in a lambda that isn't a def's value. `declared` says
/// where each parameter's name is written, and `source` is the module's text.
let private lambdaErrors (source: string) (declared: Map<NodeId * Declarer, (Identifier * SourceSpan) list>) (module': Module) : Diagnostic list =
    let defLambdas =
        module'
        |> List.collect (fun item ->
            let own =
                match item.Kind with
                | Def (ValueDef(_, _, annotation, value)) -> lambdaOf value |> Option.map (fun (lambda, _) -> lambda.Id, annotation) |> Option.toList
                | _ -> []
            own @ (localDefs item |> List.choose (fun (_, annotation, value) -> lambdaOf value |> Option.map (fun (lambda, _) -> lambda.Id, annotation))))
        |> Map.ofList
    let nameSpan (lambda: Expression) (parameter: Identifier) =
        declared |> Map.tryFind (lambda.Id, LambdaParameters) |> Option.bind (List.tryFind (fst >> (=) parameter)) |> Option.map snd
    // The fix that writes the default `value`, or `?`, of `parameter` in `signature`, and takes it out of the lambda.
    let moveFix (lambda: Expression) (signature: TypeExpr) (parameter: Identifier) (value: Expression option) (at: SourceSpan) =
        let field =
            parametersOf signature
            |> Option.bind (fun input ->
                match input.Kind with
                | TypeRecord fields -> fields |> List.tryPick (function TypeField(name, _, Some fieldType, None) when name = parameter -> Some fieldType | _ -> None)
                | _ -> None)
        match field, nameSpan lambda parameter with
        | Some fieldType, Some name when not (SourceSpan.isNone fieldType.Span) ->
            // An empty span at `offset`, on the line of `span`, which it is in.
            let at' (span: SourceSpan) (offset: int) = { span with Start = offset; End = offset; StartColumn = span.StartColumn + (offset - span.Start) }
            // From the end of the name to the end of the default, or past the `?` straight after the name.
            let removalEnd = if value.IsSome then at.End else name.End + 1
            let removal = { Span = { at' name name.End with End = removalEnd }; NewText = "" }
            let insertion =
                match value with
                | Some value -> { Span = at' fieldType.Span fieldType.Span.End; NewText = $" = {SourceSpan.textIn source value.Span}" }
                // `?` goes straight after the field's name, where its `:` is.
                | None -> { Span = at' fieldType.Span (source.LastIndexOf(':', fieldType.Span.Start)); NewText = "?" }
            [ { Title = "Write it in the signature"; Edits = [ insertion; removal ] } ]
        | _ -> []
    module'
    |> List.collect SyntaxTree.ofItem
    |> List.collect SyntaxTree.expressionsWithin
    |> List.collect (fun expr ->
        match expr.Kind with
        | Lambda(args, _, _) ->
            args
            |> List.choose (fun (parameter, typeOpt) ->
                match typeOpt with
                | LambdaDefaultSyntax.Defaulted(_, value) ->
                    let at = match value with Some value -> Some value.Span | None -> nameSpan expr parameter
                    let at = at |> Option.defaultValue expr.Span
                    let what = if value.IsSome then "a default" else "`?`"
                    match defLambdas |> Map.tryFind expr.Id with
                    | Some None -> None
                    | Some (Some signature) ->
                        let message = $"The def has a signature, which writes its parameters' defaults and `?`, so its lambda can't write {what}: write it in the signature"
                        let diagnostic = Diagnostics.at DiagnosticCodes.DefaultInAnnotatedLambda at message |> Diagnostics.about parameter
                        Some { diagnostic with Fixes = moveFix expr signature parameter value at }
                    | None ->
                        let message = $"Only the lambda that is a def's value can write {what} on a parameter, since what a call fills in belongs to the def's name: write the def with it, or give the value where the lambda is called"
                        Some (Diagnostics.at DiagnosticCodes.DefaultInLambda at message |> Diagnostics.about parameter)
                | _ -> None)
        | _ -> [])

/// `module'` with the defaults and `?` taken out of its lambdas' parameters, each parameter left with the type written
/// for it, and how each lambda that is the value of a def without a signature takes its parameters, by its node (see
/// `InferState.LambdaDefaults`).
let withoutLambdaDefaults (module': Module) : Module * Map<NodeId, (Identifier * LambdaParameter) list> =
    let forms = System.Collections.Generic.Dictionary<NodeId, (Identifier * LambdaParameter) list>()
    let unannotated =
        module'
        |> List.collect (fun item ->
            let own =
                match item.Kind with
                | Def (ValueDef(_, _, None, value)) -> lambdaOf value |> Option.map (fst >> _.Id) |> Option.toList
                | _ -> []
            own @ (localDefs item |> List.choose (fun (_, annotation, value) -> if annotation.IsNone then lambdaOf value |> Option.map (fst >> _.Id) else None)))
        |> Set.ofList
    let rec strip (expr: Expression) : Expression =
        let expr = SyntaxTree.mapChildren strip expr
        match expr.Kind with
        | Lambda(args, body, takesUnit) when args |> List.exists (function _, LambdaDefaultSyntax.Defaulted _ -> true | _ -> false) ->
            if unannotated.Contains expr.Id then
                forms.[expr.Id] <-
                    args
                    |> List.map (fun (parameter, typeOpt) ->
                        match typeOpt with
                        | LambdaDefaultSyntax.Defaulted(written, Some value) -> parameter, DefaultedParameter(written, value)
                        | LambdaDefaultSyntax.Defaulted(written, None) -> parameter, OptionalParameter written
                        | written -> parameter, PositionalParameter written)
            // A parameter marked optional is of the option `x?: T` is, for the `T` written.
            let args =
                args
                |> List.map (function
                    | parameter, LambdaDefaultSyntax.Defaulted(Some written, None) -> parameter, Some (fst (OptionalFieldSyntax.declared written))
                    | parameter, LambdaDefaultSyntax.Defaulted(written, _) -> parameter, written
                    | other -> other)
            match args with
            // A lambda of one parameter takes its whole input, which here is a record of that parameter: the parameter is
            // its field.
            | [ parameter, written ] when unannotated.Contains expr.Id ->
                let input = Expression.from body (IdentifierExpr LambdaDefaultSyntax.input)
                let field = Statement.from body (DefStatement(false, parameter, written, Expression.from body (MemberAccess(input, parameter, None))))
                let body = Expression.from body (Block [ field; Statement.from body (ExprStatement body) ])
                { expr with Kind = Lambda([ LambdaDefaultSyntax.input, None ], body, takesUnit) }
            | _ -> { expr with Kind = Lambda(args, body, takesUnit) }
        | _ -> expr
    let rec items (module': Module) : Module =
        module'
        |> List.map (fun item ->
            match item.Kind with
            | Def (ValueDef(isExport, name, typeOpt, value)) -> { item with Kind = Def (ValueDef(isExport, name, typeOpt, strip value)) }
            | Expr value -> { item with Kind = Expr (strip value) }
            | ModuleBlock(name, blockItems) -> { item with Kind = ModuleBlock(name, items blockItems) }
            | _ -> item)
    let stripped = items module'
    stripped, forms |> Seq.map (fun entry -> entry.Key, entry.Value) |> Map.ofSeq

/// The input the lambda whose parameters are `parameters` is checked against, as the value of a def without a signature
/// whose lambda writes defaults or `?` (see `withoutLambdaDefaults`): its positional parameters by position, and those with a
/// default or `?` by name, each with a default of the type `infer` finds it is, and each marked optional an option.
let lambdaInput (infer: InferState -> Expression -> Result<TypedExpr * InferState, Diagnostic list>) (state: InferState) (parameters: (Identifier * LambdaParameter) list) : Ty * InferState =
    // The default is inferred again, as a copy, apart from the function it is declared as, which says what is wrong with it.
    let rec copy (expr: Expression) : Expression = { SyntaxTree.mapChildren copy expr with Id = NodeId.next () }
    let fields, _, state =
        parameters
        |> List.fold (fun (fields, position, state) (parameter, form) ->
            // The type written for a parameter, or else one to infer, or what `orElse` says it is.
            let typeOf (written: TypeExpr option) (orElse: InferState -> Ty * InferState) =
                match written with
                | Some written -> TypeResolution.typeExprToTy state written
                | None -> orElse state
            match form with
            | PositionalParameter written ->
                let ty, state = typeOf written freshVar
                fields @ [ TypeResolution.tupleFieldName position, ty ], position + 1, state
            | DefaultedParameter(written, value) ->
                let ty, state =
                    typeOf written (fun state ->
                        match infer state (copy value) with
                        | Ok (typed, next) -> typed.Type, next
                        | Error _ -> freshVar state)
                fields @ [ parameter, ty ], position, state
            | OptionalParameter written ->
                let some, state = typeOf written freshVar
                fields @ [ parameter, TyUnion [ TyTag("some", Some some); TyTag("none", None) ] ], position, state) ([], 0, state)
    TyRecord(Map.ofList fields, FieldOrder.ofList fields), state
/// Each type within `root`, `root` among them.
let rec private typesWithin (root: TypeExpr) : TypeExpr list =
    root :: (TypeExpr.children root |> List.collect typesWithin)

/// An error at each default in `module'` that no `type`, def or context declares: one on a positional field or
/// parameter, one in a type no `type` names, such as a field's type or a record a def's annotation writes, one on a field
/// of a type declared in a block, and one on a parameter of a def in a module block. A context's declaration is left
/// alone: what its members' defaults mean is its own (see `AssociatedTypes`).
let private misplaced (module': Module) : Diagnostic list =
    let allowed = allDefaults module' |> List.map (fun d -> d.Value.Id) |> Set.ofList
    // A def's parameters, the input of the function type its annotation writes.
    let isParameters (written: SyntaxTree.WrittenType) (typeExpr: TypeExpr) =
        match written.As with
        | SyntaxTree.DefAnnotation _ -> parametersOf written.Type |> Option.exists (fun input -> input.Id = typeExpr.Id)
        | _ -> false
    SyntaxTree.writtenTypes module'
    |> List.filter (fun written ->
        match written.Item.Kind with
        | Def (TypeDef(_, modifiers, _, _)) -> not (List.contains Context modifiers)
        | _ -> true)
    |> List.collect (fun written ->
        typesWithin written.Type
        |> List.collect (fun typeExpr ->
            match typeExpr.Kind with
            | TypeRecord fields
            | TypeOpenRecord(fields, _) ->
                let parameters = isParameters written typeExpr
                fields
                |> List.choose (function
                    | TypeField(field, _, Some fieldType, Some value) when not (allowed.Contains value.Id) && not (parameters && isTypeParameter fieldType) && field <> LambdaDefaultSyntax.field ->
                        let optional = isOptional fieldType value
                        let what = if optional then "be marked optional with `?`" else "have a default"
                        if isPositional field && not optional then
                            let message = "Only a named field or parameter can have a default: a positional one is always given, so give this one a name, or leave its default out"
                            Some (Diagnostics.at DiagnosticCodes.PositionalFieldDefault value.Span message)
                        else
                            let message =
                                match written.As with
                                | SyntaxTree.TypeBody name when written.Type.Id = typeExpr.Id ->
                                    $"A field of '{name}' can't {what}, because '{name}' is declared in a block: declare it at the top level of its module"
                                | _ when parameters ->
                                    $"A parameter of a def in a `module` block can't {what} yet: declare the def at the top level of its module, or in a def's block"
                                | _ when optional ->
                                    $"Only a field of a type that a `type` declares, or a def's parameter, can be marked optional with `?`, since what it fills in belongs to its name: declare a type with the field `{field}?`, or write its type as `#some(T) | #none`"
                                | _ ->
                                    $"Only a field of a type that a `type` declares, or a def's parameter, can have a default, since the default belongs to its name: declare a type with the field `{field}`, and write its default there"
                            Some (Diagnostics.at DiagnosticCodes.DefaultWithoutTypeName value.Span message |> Diagnostics.about field)
                    | _ -> None)
            | _ -> []))

/// `module'` with the function that gives each default on a field of a `type` and on a parameter of a def or a context's
/// member declared (see `withDeclarations`), and the errors at the defaults written where nothing declares them.
let declare (source: string) (declared: Map<NodeId * Declarer, (Identifier * SourceSpan) list>) (module': Module) : Module * Diagnostic list =
    withDeclarations true module', misplaced module' @ lambdaErrors source declared module'

/// The source text of each default `module'` declares, its source being `source`, by the node of the default, on one
/// line: what a reader is shown of it (see `shownWithDefaults`). One marked optional, `#none`, is written nowhere, and has
/// none.
let defaultTexts (source: string) (module': Module) : Map<NodeId, string> =
    allDefaults module'
    |> List.filter (fun d -> not (SourceSpan.isNone d.Value.Span) && d.Value.Span.End <= source.Length && not (isOptional d.Type d.Value))
    |> List.map (fun d -> d.Value.Id, System.Text.RegularExpressions.Regex.Replace(SourceSpan.textIn source d.Value.Span, @"\s+", " "))
    |> Map.ofList

/// Where each default `items` declares is written.
let defaultSpans (items: Module) : SourceSpan list =
    allDefaults items |> List.map (fun d -> d.Value.Span)
/// `diagnostics` with each that says a default needs a context it can't have said so, `defaults` being where each
/// default is written (see `defaultSpans`).
let contextErrors (defaults: SourceSpan list) (diagnostics: Diagnostic list) : Diagnostic list =
    if defaults.IsEmpty then
        diagnostics
    else
        diagnostics
        |> List.map (fun diagnostic ->
            match diagnostic.Span with
            | Some at when diagnostic.Code = DiagnosticCodes.UndeclaredContext.Code && defaults |> List.exists (fun span -> SourceSpan.contains span at) ->
                let needs = diagnostic.Subject |> Option.map (fun context -> $", and this one needs '{context}'") |> Option.defaultValue ""
                let message =
                    $"A default can't need a context, since a literal or a call that leaves it out would then do what it doesn't write{needs}: make the value where the record is made or the call is written, and pass it"
                let found = Diagnostics.at DiagnosticCodes.FieldDefaultNeedsContext at message
                diagnostic.Subject |> Option.fold (fun found context -> found |> Diagnostics.about context) found
            | _ -> diagnostic)

/// The fields or parameters left out, `missing`, that each of `unknown`, given though the type or the callee has no field
/// or parameter of its name, most likely means: those a default isn't filled in for, so that the one given is reported
/// as that one misspelled (see `MisspelledFields`).
let private mostLikelyMeant (missing: string seq) (unknown: string seq) : Set<string> =
    unknown |> Seq.collect (NameSuggestions.closest missing) |> Set.ofSeq
/// `names`, fields of the record `recordTy` is, in the order it writes them.
let private inOrderOf (recordTy: Ty) (names: string list) =
    match Unifier.unalias recordTy with
    | TyRecord(_, order) -> names |> List.sortBy (fun name -> List.tryFindIndex ((=) name) order.Names |> Option.defaultValue System.Int32.MaxValue)
    | _ -> names
/// What a literal or a call fills `field` in with, its default being written as `texts` says, as it would write it:
/// `x = ` and its default, or `x? = #none` for one marked optional, which `texts` has no default of.
let private hint (texts: Map<string, string>) (field: Identifier) =
    match texts |> Map.tryFind field with
    | Some text -> $"{field} = {text}"
    | None -> $"{field}? = #none"
/// `state` with what the literal or call `origin` leaves out noted for the fixes that fill them in (see
/// `InferState.MissingFields`): of the named fields or parameters `declared`, in the order `inOrder` puts them, those not
/// in `given`, without a default if `defaulted` doesn't have them, or with the one `texts` writes, `#none` for one marked
/// optional.
let private noteMissing (state: InferState) (origin: Expression) (declared: string list) (given: Set<string>) (defaulted: Set<string>) (texts: Map<string, string>) : InferState =
    let missing = declared |> List.filter (fun name -> not (given.Contains name) && not (Seq.forall System.Char.IsDigit name))
    let required = missing |> List.filter (fun name -> not (defaulted.Contains name))
    let withDefaults = missing |> List.filter defaulted.Contains |> List.map (hint texts)
    if required.IsEmpty && withDefaults.IsEmpty then state
    else { state with MissingFields = state.MissingFields |> Map.add origin.Span (required, withDefaults) }

/// The named fields of the record `recordTy`, in the order it writes them.
let private namedFieldsOf (recordTy: Ty) : string list =
    match Unifier.unalias recordTy with
    | TyRecord(fields, _) -> fields.Keys |> List.ofSeq |> inOrderOf recordTy
    | _ -> []
/// The fields of the type `info` that a literal or a call of its constructor that gives `fields` leaves out, filled in
/// at their types in `declared`: the record type with them after the others, and `state` with a call of the function
/// that gives each default noted for the backend at `node`, its types recorded as a call's are. As it is when it leaves
/// none out.
/// The number literal the default of `field` of the type `info` is written as, `30s` or `-2.5`, if it is one.
let private literalDefault (info: TypeDefInfo) (field: Identifier) : Literal option =
    match info.DefaultTexts |> Map.tryFind field |> Option.map (parseModuleWithTrivia "" >> Result.map _.Items) with
    | Some (Ok [ { Kind = Expr value } ]) ->
        match value.Kind with
        | LiteralExpr (IntLit _ | FloatLit _ | UnitLit _ as literal) -> Some literal
        | FunctionCall(negate, _, [ { Kind = LiteralExpr (IntLit _ | FloatLit _ | UnitLit _ as literal) } ]) when negate = NegateSyntax.builtIn -> Some literal
        | _ -> None
    | _ -> None

/// `state` with the storage of `ty`, the type of `field` of the type `info` filled in by its default at `origin`, taken
/// as a number literal's where the type declares the field at a dimension alone, `timeout: Time = 30s`, which leaves it
/// a variable: the default, a function generic in the storage as the literal it gives is, settles nothing, so the
/// storage is what that literal would be written there, `int` for `30s` (#3532). A default that is no literal is taken
/// as an integer's.
let private storageAsWritten (state: InferState) (origin: Expression) (info: TypeDefInfo) (field: Identifier) (ty: Ty) : InferState =
    match Unifier.unalias (resolveSoFar state ty) with
    | TyMeasure(_, (TyVar _ as storage)) ->
        let value = literalDefault info field |> Option.defaultValue (IntLit 0I)
        let recorded: NumericLiteral = { Type = storage; Value = value; At = origin.Span; Node = None; Operator = None; Requires = None }
        { state with NumericLiterals = recorded :: state.NumericLiterals; UnsettledLiterals = recorded :: state.UnsettledLiterals }
    | _ -> state

let private fill (state: InferState) (origin: Expression) (node: NodeId) (info: TypeDefInfo) (declared: Map<string, Ty>) (fields: Map<string, Ty>) (order: FieldOrder) (recordTy: Ty) : Ty * InferState =
    let missing = info.FieldDefaults |> Map.filter (fun field _ -> not (fields.ContainsKey field))
    let misspelt = mostLikelyMeant (Map.keys missing) (fields.Keys |> Seq.filter (fun field -> not (declared.ContainsKey field)))
    let filled =
        missing
        |> Map.toList
        |> List.filter (fun (field, _) -> not (misspelt.Contains field))
        |> List.choose (fun (field, defName) -> declared |> Map.tryFind field |> Option.map (fun ty -> field, defName, ty))
    if filled.IsEmpty then
        recordTy, state
    else
        let calls = filled |> List.map (fun (field, defName, ty) -> field, Expression.from origin (FunctionCall(defName, None, [])), ty)
        let state =
            calls
            |> List.fold (fun (state: InferState) (_, call, ty) ->
                { state with
                    ExprTypes = state.ExprTypes |> Map.add call.Id ty
                    CalleeTypes = state.CalleeTypes |> Map.add call.Id (TyFunc(TypeResolution.inputTypeFromArgs [], ty, [])) }) state
        let state = filled |> List.fold (fun state (field, _, ty) -> storageAsWritten state origin info field ty) state
        let fields = calls |> List.fold (fun acc (field, _, ty) -> acc |> Map.add field ty) fields
        TyRecord(fields, FieldOrder(order.Names @ (calls |> List.map (fun (field, _, _) -> field)))),
        { state with
            FilledDefaults = state.FilledDefaults |> Map.add node (calls |> List.map (fun (field, call, _) -> field, call))
            DefaultHints = state.DefaultHints |> Map.add origin.Span (calls |> List.map (fun (field, _, _) -> field) |> inOrderOf info.Underlying |> List.map (hint info.DefaultTexts)) }

/// The definition of the type an alias names, `name`: the one in scope by that name, or else the one declared with
/// that name, as a type another module's type is made of is named, though an import's alias may not bring it in by it.
let private typeDefNamed (state: InferState) (name: string) : TypeDefInfo option =
    TypeResolution.tryFindTypeDef name state
    |> Option.orElseWith (fun () -> state.TypeDefs |> Map.tryPick (fun _ info -> if info.Name = name then Some info else None))

/// The type with defaults the literal `expr` is expected to be, if it is one, with its fields.
let private expectedWithDefaults (state: InferState) (expr: Expression) : (TypeDefInfo * Map<string, Ty>) option =
    match ExpectedLiterals.expectedOrBlockResultOf state expr |> Option.map (resolveSoFar state) with
    | Some (TyAlias(name, _, body)) ->
        match typeDefNamed state name, recordFieldsOf body with
        | Some info, Some fields when not info.FieldDefaults.IsEmpty -> Some (info, fields)
        | _ -> None
    | _ -> None

/// The type of the record literal `expr`, `recordTy`, a tuple, a record or a record with spreads, with the fields that
/// the defaults of the type expected of it fill in, and `state` with them noted for the backend. As it is when what it
/// is written in expects no type with defaults of it.
let fillLiteral (state: InferState) (expr: Expression) (recordTy: Ty) : Ty * InferState =
    // The named type it is expected to be, for completion to offer its fields.
    let state =
        match ExpectedLiterals.expectedOrBlockResultOf state expr |> Option.map (resolveSoFar state) with
        | Some (TyAlias(name, _, _)) when (typeDefNamed state name).IsSome ->
            let info = (typeDefNamed state name).Value
            let given = recordFieldsOf (Unifier.unalias (resolveSoFar state recordTy)) |> Option.map (fun fields -> fields.Keys |> Set.ofSeq) |> Option.defaultValue Set.empty
            let state = noteMissing state expr (namedFieldsOf info.Underlying) given (info.FieldDefaults.Keys |> Set.ofSeq) info.DefaultTexts
            { state with NamedLiterals = state.NamedLiterals |> Map.add expr.Id name }
        | _ -> state
    match expectedWithDefaults state expr, Unifier.unalias (resolveSoFar state recordTy) with
    | Some (info, declared), TyRecord(fields, order) -> fill state expr expr.Id info declared fields order recordTy
    | _ -> recordTy, state

/// The input `inputTy` of `expr`, a call of the constructor of the type `info` with `args`, whose input is `underlying`,
/// with the fields the type's defaults fill in, and `state` with them noted for the backend. A lone argument that is a
/// record, not a literal of one, is a record that exists already, which is never filled in.
let fillCall (state: InferState) (expr: Expression) (info: TypeDefInfo) (underlying: Ty) (args: Expression list) (inputTy: Ty) : Ty * InferState =
    let given =
        match args, Unifier.unalias (resolveSoFar state inputTy) with
        | [], _ -> Some (Map.empty, FieldOrder.none)
        | [ { Kind = RecordExpr _ | TupleExpr _ | SpreadSyntax.Call _ } ], TyRecord(fields, order) -> Some (fields, order)
        | [ _ ], (TyRecord _ | TyOpenRecord _) -> None
        | [ _ ], single -> Some (Map.ofList [ TypeResolution.tupleFieldName 0, single ], FieldOrder.none)
        | _, TyRecord(fields, order) -> Some (fields, order)
        | _ -> None
    match given, recordFieldsOf underlying with
    | Some (fields, order), Some declared ->
        let state = noteMissing state expr (namedFieldsOf underlying) (fields.Keys |> Set.ofSeq) (info.FieldDefaults.Keys |> Set.ofSeq) info.DefaultTexts
        if info.FieldDefaults.IsEmpty then inputTy, state else fill state expr expr.Id info declared fields order inputTy
    | _ -> inputTy, state

/// The type with optional fields the record literal `expr` is expected to be, if it is one.
let expectedWithOptionals (state: InferState) (expr: Expression) : TypeDefInfo option =
    expectedWithDefaults state expr |> Option.map fst |> Option.filter (fun info -> not info.OptionalFields.IsEmpty)

/// `fields`, the fields a literal or a call writes, of a type or a function whose fields or parameters `optional` are
/// marked optional, with what each gives an optional
/// field as the option it is: `x = v` as `#some(v)`, a node made up for it, and `x? = o` as `o`; and `state` with how
/// each is written noted for the backend. `x? = o` for a field that isn't optional is left as it is, an error where
/// it is inferred.
let optionalArguments (state: InferState) (optional: Set<string>) (fields: RecordField list) : RecordField list * InferState =
    if optional.IsEmpty then
        fields, state
    else
        fields
        |> List.mapFold (fun (state: InferState) field ->
            match field with
            | NamedField(name, ({ Kind = OptionalFieldSyntax.Given option } as given)) when optional.Contains name ->
                NamedField(name, option), { state with OptionalArguments = state.OptionalArguments |> Map.add given.Id None }
            | NamedField(name, ({ Kind = OptionalFieldSyntax.Given _ })) -> field, state
            | NamedField(name, value) when optional.Contains name ->
                let wrapped = Expression.from value (TagExpr("some", Some value))
                NamedField(name, wrapped), { state with OptionalArguments = state.OptionalArguments |> Map.add value.Id (Some wrapped.Id) }
            | _ -> field, state) state

/// `args`, the arguments of a call of the constructor of the type `info`, with what each gives an optional field as the
/// option it is (see `optionalArguments`): those of a record, or of a record with spreads.
let optionalCallArguments (state: InferState) (info: TypeDefInfo) (args: Expression list) : Expression list * InferState =
    match args with
    | [ { Kind = RecordExpr fields } as arg ] ->
        let fields, state = optionalArguments state info.OptionalFields fields
        [ { arg with Kind = RecordExpr fields } ], state
    | [ { Kind = SpreadSyntax.Call _ & FunctionCall(spread, span, [ { Kind = RecordExpr parts } as record ]) } as arg ] ->
        let parts, state = optionalArguments state info.OptionalFields parts
        [ { arg with Kind = FunctionCall(spread, span, [ { record with Kind = RecordExpr parts } ]) } ], state
    | _ -> args, state

/// The error for `record with (field = value)`, where `record`, typed `typedRecord`, is of a type whose `field` is
/// marked optional with `?`, and `value`, typed `typedValue`, isn't an option: `with` sets a field to what it is given,
/// as it is, so it doesn't wrap the value as a literal of the type does. None where the value may be an option.
let valueForOptional (state: InferState) (typedRecord: TypedExpr) (record: Expression) (field: Identifier) (value: Expression) (typedValue: TypedExpr) : Diagnostic option =
    let mayBeOption =
        match Unifier.unalias (resolveSoFar state typedValue.Type) with
        | TyUnion _
        | TyTag _
        | TyVar _ -> true
        | _ -> false
    match resolveSoFar state typedRecord.Type with
    | TyAlias(name, _, _) when not mayBeOption ->
        match typeDefNamed state name with
        | Some info when info.OptionalFields.Contains field ->
            let recordText = match record.Kind with IdentifierExpr written -> written | _ -> "..."
            let message =
                $"'{field}' is marked optional with `?`, so it holds `#some(...)` or `#none`, and `with` sets it to what it is given as it is: write `{field} = #some(...)`, or make the record with `{name}(...{recordText}, {field} = ...)`, which gives it the value"
            Some (Diagnostics.at DiagnosticCodes.OptionalFieldInWith value.Span message |> Diagnostics.about field)
        | _ -> None
    | _ -> None
/// The arguments `expr`, a direct call with `args` of a def or a context's member whose parameters have `defaults` and
/// whose input is `input`, is read with: what it gives an optional parameter as the option it is (see
/// `optionalArguments`), and a call of the function that gives each default it leaves out, of the type expected of it;
/// and `state` with them noted for the backend. A call whose arguments are a record with spreads is left as it is, as
/// is a lone argument that is the callee's whole input, a record that exists already.
let fillParameters (state: InferState) (expr: Expression) (defaults: NamedDefaults) (input: Ty) (args: Expression list) : Expression list * InferState =
    let takesPositional = recordFieldsOf (Unifier.unalias input) |> Option.exists (Map.containsKey (TypeResolution.tupleFieldName 0))
    let written =
        match args with
        | [] -> Some []
        | [ { Kind = RecordExpr fields } ] -> Some fields
        | [ { Kind = TupleExpr items } ] -> Some (items |> List.map PositionalField)
        | [ { Kind = SpreadSyntax.Call _ } ] -> None
        | [ single ] when takesPositional -> Some [ PositionalField single ]
        | [ _ ] -> None
        | items -> Some (items |> List.map PositionalField)
    let parameters = recordFieldsOf (Unifier.unalias input) |> Option.defaultValue Map.empty
    match written with
    | None -> args, state
    | Some fields ->
        let given = fields |> List.choose (function NamedField(name, _) -> Some name | PositionalField _ -> None) |> Set.ofList
        let state = noteMissing state expr (namedFieldsOf input) given (defaults.Defaults.Keys |> Set.ofSeq) defaults.Texts
        let missing = defaults.Defaults |> Map.filter (fun parameter _ -> not (given.Contains parameter))
        let misspelt = mostLikelyMeant (Map.keys missing) (given |> Seq.filter (fun name -> not (parameters.ContainsKey name)))
        let missing = missing |> Map.toList |> List.filter (fun (parameter, _) -> not (misspelt.Contains parameter))
        let optioned, state = optionalArguments state defaults.Optional fields
        if missing.IsEmpty && optioned = fields then
            args, state
        else
            let calls = missing |> List.map (fun (parameter, defName) -> parameter, Expression.from expr (FunctionCall(defName, None, [])))
            let inferred = Expression.from expr (RecordExpr(optioned @ (calls |> List.map NamedField)))
            // The backend is given the fields as written, which `writeFilled` gives the optional parameters as options.
            let written = { inferred with Kind = RecordExpr(fields @ (calls |> List.map NamedField)) }
            [ inferred ],
            { state with
                DefaultCalls = calls |> List.fold (fun acc (_, call) -> acc |> Set.add call.Id) state.DefaultCalls
                FilledArguments = state.FilledArguments |> Map.add expr.Id [ written ]
                DefaultHints =
                    if calls.IsEmpty then state.DefaultHints
                    else state.DefaultHints |> Map.add expr.Span (calls |> List.map fst |> inOrderOf input |> List.map (hint defaults.Texts)) }

/// The type of `call`, a call of a function that gives a parameter's default (see `fillParameters`): the type expected
/// of it, which is its parameter's, and `state` with its callee's type recorded as a call's is.
let defaultCallType (state: InferState) (call: Expression) : Ty * InferState =
    let ty, state =
        match ExpectedLiterals.expectedOrBlockResultOf state call with
        | Some ty -> ty, state
        | None -> freshVar state
    ty, { state with CalleeTypes = state.CalleeTypes |> Map.add call.Id (TyFunc(TypeResolution.inputTypeFromArgs [], ty, [])) }
/// `expr` with what inference read in the literals and calls of types and functions with defaults written in: each
/// direct call that fills in its parameters' defaults with the arguments it is read with (`arguments`, by its node), each value
/// given to an optional field as the option it is (`optional`, by the node of the value, see `optionalArguments`), and
/// each default filled in (`filled`, by the node of the literal or call) after the fields written, as the call of the
/// function that gives it.
let writeFilled (optional: Map<NodeId, NodeId option>) (filled: Map<NodeId, (Identifier * Expression) list>) (arguments: Map<NodeId, Expression list>) (expr: Expression) : Expression =
    if filled.IsEmpty && optional.IsEmpty && arguments.IsEmpty then
        expr
    else
        let rec walk (current: Expression) : Expression =
            let current = SyntaxTree.mapChildren walk current
            // A direct call, or a pipe, read with the arguments that fill in its parameters' defaults.
            let current =
                match arguments |> Map.tryFind current.Id, current.Kind with
                | Some args, FunctionCall(callee, span, _)
                | Some args, Pipe(_, callee, span, _) -> { current with Kind = FunctionCall(callee, span, List.map walk args) }
                | _ -> current
            match optional |> Map.tryFind current.Id, current.Kind with
            | Some (Some wrapper), _ -> { Kind = TagExpr("some", Some (withFilled current)); Span = current.Span; Id = wrapper }
            | Some None, OptionalFieldSyntax.Given option -> option
            | _ -> withFilled current
        and withFilled (current: Expression) : Expression =
            match filled |> Map.tryFind current.Id with
            | None -> current
            | Some calls ->
                let fields = calls |> List.map NamedField
                let record (written: RecordField list) = Expression.from current (RecordExpr(written @ fields))
                let positional (items: Expression list) = items |> List.map PositionalField
                match current.Kind with
                | RecordExpr written -> { current with Kind = RecordExpr(written @ fields) }
                | TupleExpr items -> { current with Kind = RecordExpr(positional items @ fields) }
                // A record with spreads, `(...t, x = 1)`, and a constructor's arguments, which may be one.
                | FunctionCall(callee, span, args) ->
                    let args =
                        match args with
                        | [] -> [ record [] ]
                        | [ { Kind = RecordExpr written } as arg ] -> [ { arg with Kind = RecordExpr(written @ fields) } ]
                        | [ { Kind = TupleExpr items } ] -> [ record (positional items) ]
                        | [ { Kind = SpreadSyntax.Call _ & FunctionCall(spread, spreadSpan, [ { Kind = RecordExpr parts } as partsRecord ]) } as arg ] ->
                            [ { arg with Kind = FunctionCall(spread, spreadSpan, [ { partsRecord with Kind = RecordExpr(parts @ fields) } ]) } ]
                        | items -> [ record (positional items) ]
                    { current with Kind = FunctionCall(callee, span, args) }
                | _ -> current
        walk expr
/// `ty`, a record type's shape or a def's type, made to be written for a reader with the defaults (`texts`, by field or
/// parameter) and the fields or parameters marked optional (`optional`) of its record, or its function's input: each
/// marked optional is named `x?` and of the type it wraps, and each default is a made-up field after its own, which the
/// function given back writes in the text written as ` = ` and the default, cut to `…` past `cutAt` characters if given.
let shownWithDefaults (texts: Map<string, string>) (optional: Set<string>) (cutAt: int option) (ty: Ty) : Ty * (string -> string) =
    let marker (index: int) = $"\u0002{index}"
    let markerType = TyPrimitive "\u0003"
    let shown (fields: Map<string, Ty>) (order: FieldOrder) =
        let names =
            order.Names @ (fields |> Map.keys |> Seq.filter (fun name -> not (List.contains name order.Names)) |> Seq.sort |> List.ofSeq)
            |> List.filter fields.ContainsKey
        let written, splices =
            names
            |> List.fold (fun (written, splices) name ->
                let fieldTy = fields.[name]
                let payload =
                    match Unifier.unalias fieldTy with
                    | TyUnion members when optional.Contains name -> members |> List.tryPick (function TyTag("some", Some payload) -> Some payload | _ -> None)
                    | _ -> None
                match payload, texts |> Map.tryFind name with
                | Some payload, _ -> written @ [ $"{name}?", payload ], splices
                | None, Some text ->
                    let index = List.length splices
                    let text = match cutAt with Some cut when text.Length > cut -> "…" | _ -> text
                    written @ [ name, fieldTy; marker index, markerType ], splices @ [ index, text ]
                | None, None -> written @ [ name, fieldTy ], splices) ([], [])
        TyRecord(Map.ofList written, FieldOrder.ofList written), splices
    let splice (splices: (int * string) list) (text: string) =
        splices
        |> List.fold (fun (text: string) (index, defaultText) ->
            System.Text.RegularExpressions.Regex.Replace(text, $@",\s*{marker index}: \u0003", (fun _ -> $" = {defaultText}"))) text
    if texts.IsEmpty && optional.IsEmpty then
        ty, id
    else
        match ty with
        | TyRecord(fields, order) ->
            let record, splices = shown fields order
            record, splice splices
        | TyFunc(TyRecord(fields, order), result, contexts) ->
            let record, splices = shown fields order
            TyFunc(record, result, contexts), splice splices
        | _ -> ty, id
/// The edit that writes `items` after the fields or arguments of the literal or call written at `span` in `source`, before
/// its closing bracket, after a comma if it has any already.
let fillEdit (source: string) (span: SourceSpan) (items: string list) : TextEdit =
    let close = span.End - 1
    let mutable before = close
    while before > span.Start && System.Char.IsWhiteSpace source.[before - 1] do
        before <- before - 1
    let separator = if before > span.Start && source.[before - 1] = '(' then "" else ", "
    let column = close - (source.LastIndexOf('\n', max 0 (close - 1)) + 1)
    { Span = { span with Start = close; End = close; StartLine = span.StartLine + (source.Substring(span.Start, close - span.Start) |> Seq.filter ((=) '\n') |> Seq.length); StartColumn = column }
      NewText = separator + String.concat ", " items }

/// `diagnostics` with the fixes that fill in what a literal or a call leaves out (`missing`, by where each is written)
/// on the mismatch each is reported as where it leaves out a field or parameter it must give: one that writes those, each
/// as `x = ???`, and one that writes the defaults of the others too. `source` is the module's text.
let withFillFixes (source: string) (missing: Map<SourceSpan, string list * string list>) (diagnostics: Diagnostic list) : Diagnostic list =
    if missing.IsEmpty then
        diagnostics
    else
        diagnostics
        |> List.map (fun diagnostic ->
            match diagnostic.Span |> Option.bind (fun span -> missing |> Map.tryFind span) with
            | Some (required, withDefaults) when diagnostic.Code = DiagnosticCodes.TypeMismatch.Code && not required.IsEmpty && diagnostic.Span.Value.End <= source.Length ->
                let span = diagnostic.Span.Value
                let required = required |> List.map (fun name -> $"{name} = ???")
                let fill = { Title = "Fill in the fields"; Edits = [ fillEdit source span required ] }
                let withAll = { Title = "Fill in the fields, with their defaults"; Edits = [ fillEdit source span (required @ withDefaults) ] }
                { diagnostic with Fixes = diagnostic.Fixes @ (if withDefaults.IsEmpty then [ fill ] else [ fill; withAll ]) }
            | _ -> diagnostic)