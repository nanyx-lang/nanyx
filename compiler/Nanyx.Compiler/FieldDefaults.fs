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
let private defDefaults (name: Identifier) (annotation: TypeExpr) : Default list =
    parametersOf annotation
    |> Option.map namedDefaults
    |> Option.defaultValue []
    |> List.filter (fun (_, fieldType, _) -> not (isTypeParameter fieldType))
    |> List.map (fun (field, fieldType, value) -> { Name = ParameterDefaultSyntax.defName name field; Field = field; Type = fieldType; Value = value })

/// The defaults of the parameters of each member of the context `name`, whose members `body` declares, with each
/// member's name.
let private memberDefaults (name: Identifier) (body: TypeExpr) : (Identifier * Default list) list =
    match body.Kind with
    | TypeRecord fields ->
        fields
        |> List.choose (function
            | TypeField(memberName, _, Some memberType, _) ->
                match defDefaults $"{name}.{memberName}" memberType with
                | [] -> None
                | defaults -> Some (memberName, defaults)
            | _ -> None)
    | _ -> []

/// The defaults on the fields of the type `name`, whose body is `body`.
let private typeDefaults (name: Identifier) (body: TypeExpr) : Default list =
    namedDefaults body |> List.map (fun (field, fieldType, value) -> { Name = FieldDefaultSyntax.defName name field; Field = field; Type = fieldType; Value = value })

/// The defaults a top-level item declares itself: on the fields of a `type`, on the parameters of a def's annotation, or
/// on the parameters of a context's members.
let private ownDefaults (item: TopLevelItem) : Default list =
    match item.Kind with
    | Def (TypeDef(name, modifiers, _, body)) when List.contains Context modifiers -> memberDefaults name body |> List.collect snd
    | Def (TypeDef(name, _, _, body)) -> typeDefaults name body
    | Def (ValueDef(_, name, Some annotation, _)) -> defDefaults name annotation
    | _ -> []

/// The local defs with annotations written in `item`'s expressions, each with its value.
let private localDefs (item: TopLevelItem) : (Identifier * TypeExpr * Expression) list =
    SyntaxTree.ofItem item
    |> List.collect SyntaxTree.expressionsWithin
    |> List.collect (fun expr ->
        match expr.Kind with
        | Block statements ->
            statements |> List.choose (fun statement ->
                match statement.Kind with
                | DefStatement(_, name, Some annotation, value) -> Some (name, annotation, value)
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
        | _ -> ownDefaults item @ (localDefs item |> List.collect (fun (name, annotation, _) -> defDefaults name annotation)))

/// The defaults of the parameters each def and context's member of `module'` declares, by the node of the def's value,
/// or of the context's body and the member's name, for its symbol to take (see `InferState.DeclaredParameterDefaults`).
let parameterDefaultsOf (module': Module) : Map<NodeId * string, NamedDefaults> =
    let named (defaults: Default list) =
        { Defaults = defaults |> List.map (fun d -> d.Field, d.Name) |> Map.ofList
          Optional = defaults |> List.filter (fun d -> isOptional d.Type d.Value) |> List.map _.Field |> Set.ofList }
    module'
    |> List.collect (fun item ->
        let own =
            match item.Kind with
            | Def (TypeDef(name, modifiers, _, body)) when List.contains Context modifiers ->
                memberDefaults name body |> List.map (fun (memberName, defaults) -> (body.Id, memberName), named defaults)
            | Def (ValueDef(_, name, Some annotation, value)) ->
                match defDefaults name annotation with
                | [] -> []
                | defaults -> [ (value.Id, ""), named defaults ]
            | _ -> []
        let local =
            localDefs item
            |> List.choose (fun (name, annotation, value) ->
                match defDefaults name annotation with
                | [] -> None
                | defaults -> Some ((value.Id, ""), named defaults))
        own @ local)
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
            | DefStatement(_, name, Some annotation, _) ->
                defDefaults name annotation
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
                    | TypeField(field, _, Some fieldType, Some value) when not (allowed.Contains value.Id) && not (parameters && isTypeParameter fieldType) ->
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
let declare (module': Module) : Module * Diagnostic list =
    withDeclarations true module', misplaced module'

/// Where each default `items` declares is written.
let private defaultSpans (items: Module) : SourceSpan list =
    allDefaults items |> List.map (fun d -> d.Value.Span)
/// `diagnostics`, of `module'`, with each that says a default needs a context it can't have said so.
let contextErrors (module': Module) (diagnostics: Diagnostic list) : Diagnostic list =
    let defaults = if diagnostics.IsEmpty then [] else defaultSpans module'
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

/// The fields of the type `info` that a literal or a call of its constructor that gives `fields` leaves out, filled in
/// at their types in `declared`: the record type with them after the others, and `state` with a call of the function
/// that gives each default noted for the backend at `node`, its types recorded as a call's are. As it is when it leaves
/// none out.
let private fill (state: InferState) (origin: Expression) (node: NodeId) (info: TypeDefInfo) (declared: Map<string, Ty>) (fields: Map<string, Ty>) (order: FieldOrder) (recordTy: Ty) : Ty * InferState =
    let filled =
        info.FieldDefaults
        |> Map.toList
        |> List.filter (fun (field, _) -> not (fields.ContainsKey field))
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
        let fields = calls |> List.fold (fun acc (field, _, ty) -> acc |> Map.add field ty) fields
        TyRecord(fields, FieldOrder(order.Names @ (calls |> List.map (fun (field, _, _) -> field)))),
        { state with FilledDefaults = state.FilledDefaults |> Map.add node (calls |> List.map (fun (field, call, _) -> field, call)) }

/// The type with defaults the literal `expr` is expected to be, if it is one, with its fields.
let private expectedWithDefaults (state: InferState) (expr: Expression) : (TypeDefInfo * Map<string, Ty>) option =
    match ExpectedLiterals.expectedOrBlockResultOf state expr |> Option.map (resolveSoFar state) with
    | Some (TyAlias(name, _, body)) ->
        match TypeResolution.tryFindTypeDef name state, recordFieldsOf body with
        | Some info, Some fields when not info.FieldDefaults.IsEmpty -> Some (info, fields)
        | _ -> None
    | _ -> None

/// The type of the record literal `expr`, `recordTy`, a tuple, a record or a record with spreads, with the fields that
/// the defaults of the type expected of it fill in, and `state` with them noted for the backend. As it is when what it
/// is written in expects no type with defaults of it.
let fillLiteral (state: InferState) (expr: Expression) (recordTy: Ty) : Ty * InferState =
    match expectedWithDefaults state expr, Unifier.unalias (resolveSoFar state recordTy) with
    | Some (info, declared), TyRecord(fields, order) -> fill state expr expr.Id info declared fields order recordTy
    | _ -> recordTy, state

/// The input `inputTy` of `expr`, a call of the constructor of the type `info` with `args`, whose input is `underlying`,
/// with the fields the type's defaults fill in, and `state` with them noted for the backend. A lone argument that is a
/// record, not a literal of one, is a record that exists already, which is never filled in.
let fillCall (state: InferState) (expr: Expression) (info: TypeDefInfo) (underlying: Ty) (args: Expression list) (inputTy: Ty) : Ty * InferState =
    let given =
        match args, Unifier.unalias (resolveSoFar state inputTy) with
        | _ when info.FieldDefaults.IsEmpty -> None
        | [], _ -> Some (Map.empty, FieldOrder.none)
        | [ { Kind = RecordExpr _ | TupleExpr _ | SpreadSyntax.Call _ } ], TyRecord(fields, order) -> Some (fields, order)
        | [ _ ], (TyRecord _ | TyOpenRecord _) -> None
        | [ _ ], single -> Some (Map.ofList [ TypeResolution.tupleFieldName 0, single ], FieldOrder.none)
        | _, TyRecord(fields, order) -> Some (fields, order)
        | _ -> None
    match given, recordFieldsOf underlying with
    | Some (fields, order), Some declared -> fill state expr expr.Id info declared fields order inputTy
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
        match TypeResolution.tryFindTypeDef name state with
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
    match written with
    | None -> args, state
    | Some fields ->
        let given = fields |> List.choose (function NamedField(name, _) -> Some name | PositionalField _ -> None) |> Set.ofList
        let missing = defaults.Defaults |> Map.toList |> List.filter (fun (parameter, _) -> not (given.Contains parameter))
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
                FilledArguments = state.FilledArguments |> Map.add expr.Id [ written ] }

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