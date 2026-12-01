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

/// The function that gives the default `value` of the field `field` of the type `typeName`, declared at `fieldType`.
let private declaration (typeName: Identifier) (field: Identifier) (fieldType: TypeExpr) (value: Expression) : TopLevelItem =
    let span = value.Span
    let signature = TypeExpr.at span (TypeFunc(TypeExpr.at span TypeUnit, fieldType))
    TopLevelItem.at span (Def (ValueDef(false, FieldDefaultSyntax.defName typeName field, Some signature, Expression.at span (Lambda([], value, false)))))

/// `items` with the functions that give the defaults of each `type` among them declared after it, in module blocks too.
let rec private withDeclarations (items: Module) : Module =
    items
    |> List.collect (fun item ->
        match item.Kind with
        | Def (TypeDef(name, modifiers, _, body)) when not (List.contains Context modifiers) ->
            item :: (namedDefaults body |> List.map (fun (field, fieldType, value) -> declaration name field fieldType value))
        | ModuleBlock(name, blockItems) -> [ { item with Kind = ModuleBlock(name, withDeclarations blockItems) } ]
        | _ -> [ item ])

/// The defaults the `type`s of `items` declare, in module blocks too, by the node of each default's value.
let rec private declared (items: Module) : Set<NodeId> =
    items
    |> List.collect (fun item ->
        match item.Kind with
        | Def (TypeDef(_, modifiers, _, body)) when not (List.contains Context modifiers) ->
            namedDefaults body |> List.map (fun (_, _, value) -> value.Id)
        | ModuleBlock(_, blockItems) -> declared blockItems |> List.ofSeq
        | _ -> [])
    |> Set.ofList

/// Each type within `root`, `root` among them.
let rec private typesWithin (root: TypeExpr) : TypeExpr list =
    root :: (TypeExpr.children root |> List.collect typesWithin)

/// An error at each default in `module'` that no `type` declares: one on a positional field, one in a type no `type`
/// names, such as a field's type or a record a def's annotation writes, and one on a field of a type declared in a block.
/// A context's declaration is left alone: what its members' defaults mean is its own (see `AssociatedTypes`). So are a
/// def's parameters, whose defaults are a stage of their own (#3514).
let private misplaced (module': Module) : Diagnostic list =
    let allowed = declared module'
    // A def's parameters, the input of the function type its annotation writes.
    let rec parameters (annotation: TypeExpr) =
        match annotation.Kind with
        | TypeWithContext(_, body) -> parameters body
        | TypeFunc(input, _) -> Some input.Id
        | _ -> None
    let isParameters (written: SyntaxTree.WrittenType) (typeExpr: TypeExpr) =
        match written.As with
        | SyntaxTree.DefAnnotation _ -> parameters written.Type = Some typeExpr.Id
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
                    | TypeField(field, _, Some fieldType, Some value) when not (allowed.Contains value.Id) ->
                        let isOptional = match fieldType, Some value with OptionalFieldSyntax.Declared _ -> true | _ -> false
                        if parameters && not isOptional then None
                        elif isOptional then
                            let message =
                                match written.As with
                                | SyntaxTree.TypeBody name when written.Type.Id = typeExpr.Id ->
                                    $"A field of '{name}' can't be marked optional with `?`, because '{name}' is declared in a block: declare it at the top level of its module"
                                | _ when parameters -> "A parameter can't be marked optional with `?` yet: take `#some(T) | #none`, and pass `#none` where there is nothing to give"
                                | _ ->
                                    $"Only a field of a type that a `type` declares can be marked optional with `?`, since what it fills in belongs to the type's name: declare a type with the field `{field}?`, or write its type as `#some(T) | #none`"
                            Some (Diagnostics.at DiagnosticCodes.DefaultWithoutTypeName value.Span message |> Diagnostics.about field)
                        elif isPositional field then
                            let message = "Only a named field can have a default: a positional field is always given, so give this one a name, or leave its default out"
                            Some (Diagnostics.at DiagnosticCodes.PositionalFieldDefault value.Span message)
                        else
                            let message =
                                match written.As with
                                | SyntaxTree.TypeBody name when written.Type.Id = typeExpr.Id ->
                                    $"A field of '{name}' can't have a default, because '{name}' is declared in a block: declare it at the top level of its module"
                                | _ ->
                                    $"Only a field of a type that a `type` declares can have a default, since the default belongs to the type's name: declare a type with the field `{field}`, and write its default there"
                            Some (Diagnostics.at DiagnosticCodes.DefaultWithoutTypeName value.Span message |> Diagnostics.about field)
                    | _ -> None)
            | _ -> []))

/// `module'` with the function that gives each default on a field of a `type` declared after the type, and the errors
/// at the defaults written where no `type` declares them.
let declare (module': Module) : Module * Diagnostic list =
    withDeclarations module', misplaced module'

/// Where each default the `type`s of `items` declare is written, in module blocks too.
let rec private defaultSpans (items: Module) : SourceSpan list =
    items
    |> List.collect (fun item ->
        match item.Kind with
        | Def (TypeDef(_, modifiers, _, body)) when not (List.contains Context modifiers) ->
            namedDefaults body |> List.map (fun (_, _, value) -> value.Span)
        | ModuleBlock(_, blockItems) -> defaultSpans blockItems
        | _ -> [])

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
                    $"A default can't need a context, since a literal that leaves its field out would then do what it doesn't write{needs}: make the value where the record is made, and pass it"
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

/// `fields`, the fields a literal or a constructor call of the type `info` writes, with what each gives an optional
/// field as the option it is: `x = v` as `#some(v)`, a node made up for it, and `x? = o` as `o`; and `state` with how
/// each is written noted for the backend. `x? = o` for a field that isn't optional is left as it is, an error where
/// it is inferred.
let optionalArguments (state: InferState) (info: TypeDefInfo) (fields: RecordField list) : RecordField list * InferState =
    if info.OptionalFields.IsEmpty then
        fields, state
    else
        fields
        |> List.mapFold (fun (state: InferState) field ->
            match field with
            | NamedField(name, ({ Kind = OptionalFieldSyntax.Given option } as given)) when info.OptionalFields.Contains name ->
                NamedField(name, option), { state with OptionalArguments = state.OptionalArguments |> Map.add given.Id None }
            | NamedField(name, ({ Kind = OptionalFieldSyntax.Given _ })) -> field, state
            | NamedField(name, value) when info.OptionalFields.Contains name ->
                let wrapped = Expression.from value (TagExpr("some", Some value))
                NamedField(name, wrapped), { state with OptionalArguments = state.OptionalArguments |> Map.add value.Id (Some wrapped.Id) }
            | _ -> field, state) state

/// `args`, the arguments of a call of the constructor of the type `info`, with what each gives an optional field as the
/// option it is (see `optionalArguments`): those of a record, or of a record with spreads.
let optionalCallArguments (state: InferState) (info: TypeDefInfo) (args: Expression list) : Expression list * InferState =
    match args with
    | [ { Kind = RecordExpr fields } as arg ] ->
        let fields, state = optionalArguments state info fields
        [ { arg with Kind = RecordExpr fields } ], state
    | [ { Kind = SpreadSyntax.Call _ & FunctionCall(spread, span, [ { Kind = RecordExpr parts } as record ]) } as arg ] ->
        let parts, state = optionalArguments state info parts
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
/// `expr` with what inference read in the literals and constructor calls of types with defaults written in: each value
/// given to an optional field as the option it is (`optional`, by the node of the value, see `optionalArguments`), and
/// each default filled in (`filled`, by the node of the literal or call) after the fields written, as the call of the
/// function that gives it.
let writeFilled (optional: Map<NodeId, NodeId option>) (filled: Map<NodeId, (Identifier * Expression) list>) (expr: Expression) : Expression =
    if filled.IsEmpty && optional.IsEmpty then
        expr
    else
        let rec walk (current: Expression) : Expression =
            let current = SyntaxTree.mapChildren walk current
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