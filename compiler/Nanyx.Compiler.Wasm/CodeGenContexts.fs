/// How code generation (see `CodeGen`) finds the contexts a definition requires: the members of each context in the
/// order they are stored, the keys of the members each definition requires, and where a call finds each of them.
module internal Transpiler.Wasm.CodeGenContexts

open NyxCompiler
open Parser.Program
open Transpiler.Wasm.Identifiers

/// The contexts the def whose annotation is `typeExpr` and whose value is `value` requires (see
/// `Contexts.extractDefContexts`).
let extractContextTypes (typeExpr: TypeExpr option) (value: Expression) : TypeExpr list =
    fst (Contexts.extractDefContexts typeExpr value) |> Option.defaultValue []

/// The type the def whose annotation is `typeExpr` and whose value is `value` declares, without the contexts it
/// requires (see `Contexts.extractDefContexts`).
let unwrapContextType (typeExpr: TypeExpr option) (value: Expression) : TypeExpr option =
    snd (Contexts.extractDefContexts typeExpr value)

/// The members of the context `name` in `typeLayouts`, in the order they are stored. A context an import names under its
/// alias (`c.Console`) has the layout of its own name, which the type definition the import brings in keeps.
let layoutOf (typeLayouts: Map<string, string list>) (name: string) : string list option =
    match typeLayouts |> Map.tryFind name with
    | Some layout -> Some layout
    | None when name.Contains '.' -> typeLayouts |> Map.tryFind (name.Substring(name.LastIndexOf '.' + 1))
    | None -> None

/// The keys of the members of the context `ctxType` names, in the order `layouts` stores them: of a context without
/// parameters, each member's version that waits after it, where it has one (see `WaitingMember`).
let layoutKeys (layouts: ContextLayouts) (typeLayouts: Map<string, string list>) (ctxType: TypeExpr) : ContextMemberKey list =
    let baseName =
        match ctxType.Kind with
        | TypeName n
        | TypeApply(n, _) -> n
        | _ -> "unknown"
    let plain =
        layouts.Plain
        |> Map.tryFind baseName
        |> Option.orElse (if baseName.Contains '.' then layouts.Plain |> Map.tryFind (baseName.Substring(baseName.LastIndexOf '.' + 1)) else None)
        |> Option.defaultValue []
        |> List.map fst
    layoutOf typeLayouts baseName
    |> Option.defaultValue []
    |> List.collect (fun memberName ->
        match contextMemberKey (Some ctxType) memberName with
        | PlainMember _ as key when (ContextMemberKey.waiting key) |> Option.exists (fun waits -> List.contains waits plain) ->
            key :: Option.toList (ContextMemberKey.waiting key)
        | key -> [ key ])

/// The closures each definition's value makes over a wrapper, kept with the value (see `closuresWithin`).
let private closuresMade = System.Runtime.CompilerServices.ConditionalWeakTable<Expression, (NodeId * string) list>()

/// The closures `value` and everything within it make, each by its node with the function it is over. They are kept
/// with `value`, as `SyntaxTree.typeDefinitions` keeps what it finds: only the definitions of the modules an edit
/// reached are walked for them.
let private closuresWithin (value: Expression) : (NodeId * string) list =
    closuresMade.GetValue(value, fun value ->
        SyntaxTree.expressionsWithin value
        |> List.choose (fun expr ->
            match expr.Kind with
            | ClosureSyntax.Closure(target, _) -> Some (expr.Id, target)
            | _ -> None))

/// The type of each function `value` names as a value, a closure over its wrapper, that requires contexts without
/// parameters, by the closure's node, with those contexts (see `carryPlainContexts`). `typeOf` gives a node's type.
let carriedPlainContexts
    (typeDefs: Map<string, TypeDefInfo>)
    (contextTypes: Map<string, TypeExpr list>)
    (wrapped: Map<string, string>)
    (typeOf: NodeId -> Ty option)
    (value: Expression)
    : (NodeId * Ty) list =
    let plainContexts (name: string) =
        contextTypes
        |> Map.tryFind name
        |> Option.defaultValue []
        |> List.choose (fun context ->
            match context.Kind with
            | TypeName contextName when typeDefs |> Map.tryFind contextName |> Option.exists (fun info -> info.IsContext && info.Parameters.IsEmpty) ->
                Some (TyApply(contextName, []))
            | _ -> None)
    closuresWithin value
    |> List.choose (fun (node, target) ->
        match wrapped |> Map.tryFind target |> Option.map plainContexts, typeOf node with
        | Some (_ :: _ as plain), Some (TyFunc(input, output, own)) -> Some (node, TyFunc(input, output, own @ plain |> List.distinct))
        | _ -> None)

/// `exprTypes` with the type of each function `module'` names as a value (a closure over its wrapper: `wrapped` gives
/// the function each wrapper calls) requiring the contexts without parameters that the function requires
/// (`contextTypes`), as the value of a function whose type writes them already does (see
/// `ContextVariables.ofNamedValue`): its callers pass their members. A function that does not write its type is named
/// at a type without the ambient contexts it was inferred to require, and this is how they reach it from where it is
/// called, as the host's `use` reaches an `@entry`.
let carryPlainContexts
    (typeDefs: Map<string, TypeDefInfo>)
    (contextTypes: Map<string, TypeExpr list>)
    (wrapped: Map<string, string>)
    (module': Module)
    (exprTypes: Map<NodeId, Ty>)
    : Map<NodeId, Ty> =
    module'
    |> List.collect (function
        | Kind (Def (ValueDef(_, _, _, value))) | Kind (Expr value) ->
            carriedPlainContexts typeDefs contextTypes wrapped (fun node -> exprTypes |> Map.tryFind node) value
        | _ -> [])
    |> List.fold (fun (acc: Map<NodeId, Ty>) (node, ty) -> acc |> Map.add node ty) exprTypes

/// Each type an annotation writes, matched to the type in the same place in the type it annotates: the type
/// variables it names, as inference may have merged a written variable with another and dropped its name, and
/// the types a context's arguments write that are neither variables nor primitives (`Word`, `list(int)`).
let rec matchAnnotation (annotation: TypeExpr) (ty: Ty) : (TypeExpr * Ty) list =
    let within =
        match annotation.Kind, ty with
        // A type alias's arguments, `a` in `W(a)`, which its definition may not show: a field at a dimension alone,
        // `timeout: Time`, makes the type generic in its storage (#3986).
        | TypeApply(applied, items), TyAlias(applied', items', _) when applied = applied' && items.Length = items'.Length ->
            List.map2 matchAnnotation items items' |> List.concat
        | _ ->
        match annotation.Kind, Unifier.unalias ty with
        | TypeFunc(input, output), TyFunc(input', output', _) -> matchAnnotation input input' @ matchAnnotation output output'
        // A function type written with the contexts it requires, `[c] a -> b`.
        | TypeWithContext(_, inner), _ -> matchAnnotation inner ty
        | TypeTuple items, TyRecord(fields, _) ->
            items |> List.mapi (fun index item -> fields |> Map.tryFind (string index) |> Option.map (matchAnnotation item) |> Option.defaultValue []) |> List.concat
        | TypeApply(applied, items), TyApply(applied', items') when applied = applied' && items.Length = items'.Length ->
            List.map2 matchAnnotation items items' |> List.concat
        // A measured type's storage, `a` in `Time(a)`, which an inferred def's type writes too (#3986).
        | TypeApply(_, [ storage ]), TyMeasure(_, storage') -> matchAnnotation storage storage'
        // A record's fields, whether either is open: an unannotated def that reads `v.name` is given `(name: a, ..)`.
        | (TypeRecord written | TypeOpenRecord(written, _)), (TyRecord(fields, _) | TyOpenRecord(fields, _)) ->
            written
            |> List.collect (function
                | TypeField(fieldName, _, Some fieldType, _) ->
                    fields |> Map.tryFind fieldName |> Option.map (matchAnnotation fieldType) |> Option.defaultValue []
                | _ -> [])
        // A tag's payload, and each tag of a union by its name, as the union's tags need not be in the same order.
        | TypeTag(tag, Some payload), TyTag(tag', Some payload') when tag = tag' -> matchAnnotation payload payload'
        | TypeUnion written, TyUnion items ->
            written
            |> List.collect (fun item ->
                match item.Kind with
                | TypeTag(tag, Some _) ->
                    items
                    |> List.tryFind (function TyTag(tag', Some _) -> tag = tag' | _ -> false)
                    |> Option.map (matchAnnotation item)
                    |> Option.defaultValue []
                | _ -> [])
        | _ -> []
    (annotation, ty) :: within

/// The type `argument`, written in an annotation as a context's argument, stands for: a primitive, a type variable by
/// its name (in `named`, or where the annotation writes it, in `annotated`, see `matchAnnotation`), or another type
/// where the annotation writes it in place of one (`[ToText(Word)] Word -> int`), or a list, tuple or record of those,
/// `list(p)` in `[Show(list(p))] p -> string` (#4009).
let rec writtenArgumentType (named: (string * Ty) list) (annotated: (TypeExpr * Ty) list) (argument: TypeExpr) : Ty option =
    let annotatedVars =
        annotated
        |> List.choose (fun (written, ty) ->
            match written.Kind, Unifier.unalias ty with
            | (TypeName varName | TypeVar varName), TyVar _ -> Some (varName, ty)
            | _ -> None)
    let vars = named @ annotatedVars |> Map.ofList
    let writtenTy (argument: TypeExpr) =
        annotated |> List.tryFind (fun (written, _) -> written = argument) |> Option.map snd
    match argument.Kind with
    | TypeName ("int" | "string" | "bool" | "unit" | "float" as primitive) -> Some (TyPrimitive primitive)
    | TypeName varName ->
        vars
        |> Map.tryFind varName
        |> Option.orElse (if SizedNumber.isName varName || varName = Chars.name then Some (TyPrimitive varName) else None)
        |> Option.orElse (writtenTy argument)
    | TypeVar varName -> vars |> Map.tryFind varName
    // A tag, or a union of them, as an associated type is fixed with: `FromString(a, failure = #invalidInt)`.
    | TypeTag(tag, None) -> Some (TyTag(tag, None))
    | TypeUnion items ->
        let tags = items |> List.choose (fun item -> match item.Kind with TypeTag(tag, None) -> Some (TyTag(tag, None)) | _ -> None)
        if tags.Length = items.Length then Some (TyUnion tags) else writtenTy argument
    | _ when (writtenTy argument).IsSome -> writtenTy argument
    | TypeApply(name, [ element ]) when Lists.isTypeName name ->
        writtenArgumentType named annotated element |> Option.map Lists.ofType
    | TypeTuple items ->
        let tys = items |> List.choose (writtenArgumentType named annotated)
        if tys.Length = items.Length then Some (TyRecord(tys |> List.mapi (fun index ty -> string index, ty) |> Map.ofList, FieldOrder.none))
        else None
    | TypeRecord fields ->
        let tys =
            fields
            |> List.choose (function
                | TypeField(fieldName, _, Some fieldType, _) -> writtenArgumentType named annotated fieldType |> Option.map (fun ty -> fieldName, ty)
                | _ -> None)
        if tys.Length = fields.Length then Some (TyRecord(Map.ofList tys, FieldOrder.ofList tys)) else None
    | _ -> None


/// The keys of the members of the contexts each definition in `defs` requires, by the definition's name, from the
/// members of each context in `typeLayouts`. For a parameterised context the key is the instance's member (`toString`
/// of `ToString(a)`), and for a plain one it is the member's name (`println`), with its version that waits after it
/// where it has one (see `layoutKeys`).
let contextMemberKeys (defs: (string * TypeExpr option * Expression) list) (layouts: ContextLayouts) (typeLayouts: Map<string, string list>) : Map<string, ContextMemberKey list> =
    defs
    |> List.choose (fun (name, typeOpt, value) ->
        let keys = extractContextTypes typeOpt value |> List.collect (layoutKeys layouts typeLayouts)
        if keys.IsEmpty then None else Some (name, keys))
    |> Map.ofList

/// The member of an instance built from attached definitions that is the definition `definition`: a function, passed as
/// a closure over its wrapper, or a value, passed as it is.
let private synthesizedMember (functionWrappers: Map<string, string>) (definition: string) =
    match functionWrappers |> Map.tryFind definition with
    | Some wrapper -> CoreIrLowerInput.ClosureOverWrapper wrapper
    | None -> CoreIrLowerInput.DefinitionValue definition

/// Where a call finds the member `memberName` of a parameterised context that the type checker found as `instance`
/// (see `TypedModule.ContextInstances`), given the keys of the members in scope there (`scopeKeys`), and the key of the
/// member in scope it is, if it is one: none for an instance found any other way.
let rec foundMember
    (functionWrappers: Map<string, string>)
    (scopeKeys: Set<ContextMemberKey>)
    (memberName: string)
    (instance: ContextInstance)
    : (Choice<ContextMemberKey, CoreIrLowerInput.ContextArgument>) option =
    match instance with
    // An instance in scope, as written where it is: the members of a `use` or of the context a function's type
    // declares. A `use` of a record value, which the type checker found to be the instance by its shape, binds its
    // members by their names alone.
    | InstanceInScope(written, _) ->
        let writtenKey = contextMemberKey (Some written) memberName
        Some (Choice1Of2 (if not (scopeKeys.Contains writtenKey) && scopeKeys.Contains (NamedMember memberName) then NamedMember memberName else writtenKey))
    // An instance built from the attached definitions: each member is one of them, a function passed as a closure over
    // its wrapper, or a value passed as it is.
    | InstanceSynthesized members ->
        let definition = members |> List.find (fun (n, _) -> n = memberName) |> snd
        Some (Choice2Of2 (synthesizedMember functionWrappers definition))
    // A member of an instance derived from the parts of a type with variables in it, or built from definitions that
    // require instances of their own: a closure over its definition and the instances the definition requires. One
    // whose definition requires none is passed as a synthesized instance's is.
    | InstanceDerived members ->
        match members |> List.find (fun (n, _, _) -> n = memberName) with
        | _, definition, Some at ->
            match functionWrappers |> Map.tryFind definition with
            | Some wrapper -> Some (Choice2Of2 (CoreIrLowerInput.DerivedClosure(wrapper, at)))
            | None -> CoreIr.internalError $"the derived definition '{definition}' has no wrapper"
        | _, definition, None -> Some (Choice2Of2 (synthesizedMember functionWrappers definition))
    | InstanceBuiltIn -> None
    | InstanceForVariable(_, instance) -> foundMember functionWrappers scopeKeys memberName instance

/// Where a call to `name`, the call at node `callId`, finds each member of the contexts the callee requires, in the
/// order it requires them, given the keys of the members in scope there (`scopeKeys`). Each is found where the type
/// checker found its context: an instance in scope (a `use`, or a context the caller's type declares), or one built
/// from attached definitions. One the type checker left to be found by name is the member of that key in scope, or a
/// compatible one (the same context and member, at other type arguments), or else the ambient instance's member, or else
/// none (`Unfound`). One of the keys in `passed` is not found: the callers of the function's value pass it.
let contextArguments
    (requirements: Map<string, ContextMemberKey list>)
    (contextTypes: Map<string, TypeExpr list>)
    (layouts: ContextLayouts)
    (typeLayouts: Map<string, string list>)
    (instancesAt: NodeId -> ContextInstance option list option)
    (functionWrappers: Map<string, string>)
    (ambientMembers: Map<ContextMemberKey, string>)
    (scopeKeys: Set<ContextMemberKey>)
    (passed: Set<ContextMemberKey>)
    (name: string)
    (callId: NodeId)
    : CoreIrLowerInput.ContextArgument list =
    let required = requirements |> Map.tryFind name |> Option.defaultValue []

    // A member of the same context at other type arguments, not already passed: a required `toString` of
    // `ToString(a)` can be an available one of `ToString(int)`. The first by its key's text is taken.
    let findCompatible (used: Set<ContextMemberKey>) (requiredKey: ContextMemberKey) : ContextMemberKey option =
        scopeKeys
        |> Seq.sortBy ContextMemberKey.text
        |> Seq.tryFind (fun availableKey -> not (used.Contains availableKey) && ContextMemberKey.sameMember requiredKey availableKey)

    // The member in scope, else, for a context without parameters, the one a `use` of a record binds by its name, else
    // the ambient instance's, else another such context's of its name (see `ContextMemberKey.otherPlain`), else none
    // (see `ContextArgument.Unfound`).
    let memberFor (requiredKey: ContextMemberKey) (resolvedKey: ContextMemberKey) =
        if scopeKeys.Contains resolvedKey then CoreIrLowerInput.MemberInScope resolvedKey
        else
            match ContextMemberKey.recordNamed scopeKeys resolvedKey, ambientMembers |> Map.tryFind resolvedKey, ContextMemberKey.otherPlain scopeKeys resolvedKey with
            | Some named, _, _ -> CoreIrLowerInput.MemberInScope named
            | None, Some wrapper, _ -> CoreIrLowerInput.ClosureOverWrapper wrapper
            | None, None, Some other -> CoreIrLowerInput.MemberInScope other
            | None, None, None -> CoreIrLowerInput.Unfound requiredKey

    // Where the type checker found each context the callee requires, as each required member's instance, in the order
    // of `required`: none for a call it found nothing for. A function that does not write its type may also require
    // ambient contexts, after the parameterised ones its type is given (see `ContextInference`): the call has found no
    // instance of those, which are found by their members' names. A member's version that waits is found by its key.
    let instances =
        match instancesAt callId, contextTypes |> Map.tryFind name with
        | Some found, Some types ->
            let found = if found.Length >= types.Length then List.truncate types.Length found else found @ List.replicate (types.Length - found.Length) None
            List.zip types found
            |> List.collect (fun (contextType, instance) ->
                layoutKeys layouts typeLayouts contextType
                |> List.map (function
                    | NamedMember memberName
                    | PlainMember(_, memberName)
                    | InstanceMember(_, memberName) -> memberName, instance
                    | WaitingMember(_, memberName) -> memberName, None))
            |> fun (perMember: (string * ContextInstance option) list) -> if perMember.Length = required.Length then Some perMember else None
        | _ -> None

    required
    |> List.mapi (fun index requiredKey -> requiredKey, instances |> Option.map (fun perMember -> perMember.[index]))
    |> List.fold (fun (acc: CoreIrLowerInput.ContextArgument list, used: Set<ContextMemberKey>) (requiredKey, instance) ->
        // A member its value's callers pass.
        if passed.Contains requiredKey then acc @ [ CoreIrLowerInput.PassedByCaller ], used
        else
        match instance |> Option.bind (fun (memberName, found) -> found |> Option.bind (foundMember functionWrappers scopeKeys memberName)) with
        | Some (Choice1Of2 key) -> acc @ [ memberFor requiredKey key ], used.Add key
        | Some (Choice2Of2 argument) -> acc @ [ argument ], used
        | None ->
            let resolvedKey =
                if scopeKeys.Contains requiredKey then requiredKey
                else findCompatible used requiredKey |> Option.defaultValue requiredKey
            acc @ [ memberFor requiredKey resolvedKey ], used.Add resolvedKey) ([], Set.empty)
    |> fst

let extractTypeLayouts (module': Module) : Map<string, string list> * Map<string, Map<string, string>> =
    let rec typeExprToTypeString (t: TypeExpr) : string =
        match t.Kind with
        | TypeName name -> name
        | TypeFunc(param, ret) -> $"({typeExprToTypeString param}) -> ({typeExprToTypeString ret})"
        | TypeUnit -> "()"
        | TypeTuple items -> items |> List.map typeExprToTypeString |> String.concat ", " |> sprintf "(%s)"
        | _ -> "unknown"
    let results =
        SyntaxTree.typeDefinitions module'
        |> List.choose (function
            | TypeDef(name, _, _, Kind (TypeRecord fields)) ->
                let fieldInfo =
                    fields
                    |> List.choose (function
                        | TypeField(fieldName, _, typeOpt, _) ->
                            let typeName =
                                match typeOpt with
                                | Some t -> typeExprToTypeString t
                                | _ -> "unknown"
                            Some (fieldName, typeName)
                        | TypeFieldAttribute _ -> None)
                let sortedFieldNames = fieldInfo |> List.map fst |> List.sort
                let fieldTypeMap = fieldInfo |> Map.ofList
                Some (name, sortedFieldNames, fieldTypeMap)
            | _ -> None)
    let layouts = results |> List.map (fun (n, fields, _) -> (n, fields)) |> Map.ofList
    let fieldTypes = results |> List.map (fun (n, _, types) -> (n, types)) |> Map.ofList
    layouts, fieldTypes

/// The members of each context in `typeDefs`, each with its declared type, in the order `typeLayouts` stores them (see
/// `ContextLayouts`): of one without parameters by key, its own type variables boxed
/// (`CoreIrLowerTypes.boxOwnVariables`), each followed by its version that waits where it has one, and of a
/// parameterised one by name, in its parameters. `calledWaiting` gives, for the names `Async` is known by, the members
/// that need a version that waits (see `membersCalledWaiting`).
/// The names of the members `module'` calls with a function that can wait, as the type checker found each call's callee
/// (`CalleeTypes` of `typed`): one whose type requires `Async`, by a name of it among `waiting`, or a context variable of
/// the def the call is in, or of a local function in it, which may hold it where the function is used (#3966). Any other context variable, as a lambda's
/// that nothing constrains, holds nothing. Only these need a version that waits (see `WaitingMember`), so a program
/// whose workflows never wait has none, and no state machine for one.
/// The names each definition calls with a function that can wait, kept with the definition by its module's check and
/// the names `Async` is known by (see `membersCalledWaiting`).
let private calledWaiting = KeptFacts.Kept<int64 * Set<string>, Set<string>>()

let membersCalledWaiting (typed: TypedModule) (module': Module) (waiting: Set<string>) : Set<string> =
    let typed = RootProgram.ofModule typed
    // A node's callee's type: an inlined definition's node has it from the module it is from.
    let calleeType (node: NodeId) =
        typed.InlinedCalleeTypes.Value |> Map.tryFind node |> Option.orElseWith (fun () -> typed.CalleeTypes |> Map.tryFind node)
    let rec mayWait (generic: Map<int, string option>) (ty: Ty) =
        match ty with
        | TyFunc(input, output, contexts) ->
            FunctionContexts.flatten contexts
            |> List.exists (function
                | TyVar v -> generic.ContainsKey v.Id
                | TyApply(name, []) -> waiting.Contains name
                | _ -> false)
            || mayWait generic input
            || mayWait generic output
        | _ -> Ty.exists (mayWait generic) ty
    // Whether a function `callee` takes, or gives, can wait: the callee's own contexts are its caller's to wait for.
    let passesWaiting (generic: Map<int, string option>) (callee: Ty) =
        match Unifier.unalias callee with
        | TyFunc(input, output, _) -> mayWait generic input || mayWait generic output
        | _ -> false
    // The names one top-level item calls so.
    let calledIn (item: TopLevelItem) : Set<string> =
        match item with
        | Kind (Def (ValueDef(_, name, _, value))) ->
            let within = SyntaxTree.expressionsWithin value
            // A local function generic in a context variable of its own may be used where it holds `Async` too.
            let ofLocals =
                within
                |> List.collect (fun expr ->
                    match expr.Kind with
                    | Block statements -> statements |> List.choose (function Kind (DefStatement(_, _, _, (Kind (Lambda _) as lambda))) -> Some lambda | _ -> None)
                    | _ -> [])
                |> List.choose (fun lambda -> typed.ExprTypes |> Map.tryFind lambda.Id |> Option.orElse (typed.InlinedExprTypes.Value |> Map.tryFind lambda.Id))
            let generic =
                (typed.Types |> Map.tryFind name |> Option.toList) @ ofLocals
                |> List.fold (fun acc ty -> FunctionContexts.variablesIn ty |> Map.fold (fun acc id varName -> acc |> Map.add id varName) acc) Map.empty
            within |> List.map (fun expr -> generic, expr)
        | Kind (Expr value) -> SyntaxTree.expressionsWithin value |> List.map (fun expr -> Map.empty, expr)
        | _ -> []
        |> List.choose (fun (generic, expr) ->
            match expr.Kind, calleeType expr.Id with
            | FunctionCall(name, _, _), Some callee when passesWaiting generic callee -> Some name
            | _ -> None)
        |> Set.ofList
    if waiting.IsEmpty then Set.empty
    else
        // A definition's calls are read from its nodes' types, which are its module's check's: they are kept with the
        // definition for as long as that check stands, and the names that wait are the same (see `KeptFacts`).
        let checks = KeptFacts.checksOf typed
        module'
        |> List.map (fun item ->
            match item with
            | Kind (Def (ValueDef(_, name, _, _))) ->
                match checks.TryGetValue name with
                | true, check -> calledWaiting.Of(item, (check, waiting), fun () -> calledIn item)
                | false, _ -> calledIn item
            | _ -> calledIn item)
        |> Set.unionMany

/// The capturing members of `info`, a context, that the backend compiles (see `ResumingUses.isCompiled` and
/// `WasmHandlers`).
let resumingMembers (info: TypeDefInfo) : Identifier list =
    if not info.IsContext then [] else info.FieldAttributes |> Map.keys |> Seq.filter (ResumingUses.isCompiled info) |> List.ofSeq

/// The type the member `memberName` of `info`, declared at `ty`, is laid out at: a capturing member's is the type it is
/// called at (see `Resumes.calledAs`), a function that requires `Resuming`, so that a call of it is one that can stop.
/// An instance is given such a member by the prelude's `__resuming` functions.
let calledType (info: TypeDefInfo) (memberName: Identifier) (ty: Ty) : Ty =
    if not (List.contains memberName (resumingMembers info)) then ty
    else
        match Resumes.calledAs ty with
        | Some (TyFunc(input, output, contexts)) -> TyFunc(input, output, contexts @ [ TyApply(ResumesSyntax.resuming, []) ])
        | _ -> ty

let contextLayoutsOf (typeDefs: Map<string, TypeDefInfo>) (typeLayouts: Map<string, string list>) (calledWaiting: Set<string> -> Set<string>) : ContextLayouts =
    let declared (parameterised: bool) =
        typeDefs
        |> Map.filter (fun _ info -> info.IsContext && info.Parameters.IsEmpty <> parameterised)
        |> Map.toList
        |> List.choose (fun (name, info) ->
            match Unifier.unalias info.Underlying, layoutOf typeLayouts name with
            | TyRecord(members, _), Some layout ->
                Some (name, info, layout |> List.choose (fun memberName -> members |> Map.tryFind memberName |> Option.map (fun ty -> memberName, calledType info memberName ty)))
            | _ -> None)
    let capturing = typeDefs |> Map.filter (fun _ info -> not (resumingMembers info).IsEmpty) |> Map.keys |> Set.ofSeq
    // `Resuming` marks a capturing member's function, so it is a context that waits wherever there is one.
    let waiting =
        typeDefs
        |> Map.filter (fun _ info ->
            info.IsContext
            && ((info.Name = "Async" && info.Home = StandardLibraryModule ModuleOrigin.asyncName)
                || (not capturing.IsEmpty && info.Name = ResumesSyntax.resuming && info.Home = StandardLibraryModule ModuleOrigin.preludeName)))
        |> Map.keys
        |> Set.ofSeq
        |> Set.union (if capturing.IsEmpty then Set.empty else Set.singleton ResumesSyntax.resuming)
    // A member generic in a context variable of its own is followed by its version that waits (see `WaitingMember`),
    // where something calls it with a function that can wait (`calledWaiting`, see `membersCalledWaiting`).
    let calledWaiting = calledWaiting waiting
    let withWaiting (context: string) (memberName: string, ty: Ty) =
        let laidOut = CoreIrLowerTypes.boxOwnVariables ty
        let waitingVersion =
            if calledWaiting.Contains memberName then CoreIrLowerTypes.waitingMemberType waiting laidOut else None
        let key = ContextMemberKey.plain context memberName
        (key, laidOut) :: (waitingVersion |> Option.map (fun waits -> (ContextMemberKey.waiting key).Value, waits) |> Option.toList)
    { Plain = declared false |> List.map (fun (name, _, members) -> name, members |> List.collect (withWaiting name)) |> Map.ofList
      Parameterised = declared true |> List.map (fun (name, info, members) -> name, (info.Parameters, members)) |> Map.ofList
      Waiting = waiting
      Capturing = capturing }


/// The members of each context without parameters in `layouts` that have a version that waits (see `WaitingMember`),
/// by the context's name.
let waitingMembersOf (layouts: ContextLayouts) : Map<string, Set<string>> =
    layouts.Plain
    |> Map.map (fun _ members -> members |> List.choose (function WaitingMember(_, memberName), _ -> Some memberName | _ -> None) |> Set.ofList)
    |> Map.filter (fun _ names -> not names.IsEmpty)

/// The version that waits of each member of the context `name` that has one, with its type, as `layouts` lays it out.
let waitingVersionsOf (layouts: ContextLayouts) (name: string) : (ContextMemberKey * Ty option) list =
    layouts.Plain |> Map.tryFind name |> Option.defaultValue [] |> List.choose (function WaitingMember _ as key, ty -> Some (key, Some ty) | _ -> None)

/// The contexts each of `defs`, the top-level functions, declares, as the type checker found them
/// (`TypedModule.ContextTypes`), by the function's name, its symbol being declared in the file of its value.
let declaredContextsOf (typed: TypedModule) (defs: (string * TypeExpr option * Expression) list) : Map<string, Ty list> =
    let typed = RootProgram.ofModule typed
    let bySymbol =
        typed.Symbols
        |> Map.values
        |> Seq.filter (fun symbol -> symbol.Kind = TopLevelValue)
        |> Seq.choose (fun symbol -> typed.ContextTypes |> Map.tryFind symbol.Id |> Option.map (fun contexts -> (symbol.Name, symbol.Declaration.File), contexts))
        |> Map.ofSeq
    defs
    |> List.choose (fun (name, _, value) -> bySymbol |> Map.tryFind (name, value.Span.File) |> Option.orElse (typed.DeclaredContexts |> Map.tryFind name) |> Option.map (fun contexts -> name, contexts))
    |> Map.ofList

/// The type the argument at `argumentIndex` of the context at `contextIndex` is, among the `count` contexts a function's
/// annotation writes, as the type checker found them (`declared`, see `declaredContextsOf`), where it names no type
/// variable: a type the annotation writes only there, `Item` in `[Pushed(Item)] int -> ()`, which nothing else in the
/// annotation says the type of (see `writtenArgumentType`).
let declaredContextArgument (declared: Ty list option) (count: int) (contextIndex: int) (argumentIndex: int) : Ty option =
    declared
    |> Option.filter (fun found -> found.Length = count)
    |> Option.bind (List.item contextIndex >> function
        | TyAlias(_, args, _)
        | TyApply(_, args) -> List.tryItem argumentIndex args
        | _ -> None)
    |> Option.filter (TypeEnv.freeTyVars >> Set.isEmpty)

/// The context without parameters among `typeDefs` whose member each name the type checker resolved to one names, by
/// the name's node (see `LowerInput.MemberContexts`), by the name it declares itself under.
let memberContextsOf (typeDefs: Map<string, TypeDefInfo>) (references: Map<NodeId, SymbolId>) : Map<NodeId, string> =
    let contextOf =
        typeDefs
        |> Map.values
        |> Seq.filter (fun info -> info.IsContext && info.Parameters.IsEmpty)
        |> Seq.collect (fun info -> info.Members.Values |> Seq.map (fun symbol -> symbol, info.Name))
        |> Map.ofSeq
    references |> Map.toSeq |> Seq.choose (fun (node, symbol) -> contextOf |> Map.tryFind symbol |> Option.map (fun context -> node, context)) |> Map.ofSeq

/// The first name in `module'` the type checker resolved to a capturing member of a context among `typeDefs` that the
/// backend doesn't compile yet, with the member's name and what it is: one that may resume its continuation more
/// than once, whose frames would be copied, or one of more arguments than the prelude's functions take (see `Resumes`,
/// `ResumingUses.isCompiled` and `WasmHandlers`).
let capturingMemberNamed (typeDefs: Map<string, TypeDefInfo>) (references: Map<NodeId, SymbolId>) (module': TopLevelItem list) : (Expression * string) option =
    let notCompiled =
        typeDefs
        |> Map.values
        |> Seq.filter _.IsContext
        |> Seq.collect (fun info ->
            info.Members
            |> Map.toSeq
            |> Seq.choose (fun (memberName, symbol) ->
                match Resumes.resumption info memberName with
                | Some _ when ResumingUses.isCompiled info memberName -> None
                | Some Resumption.Many -> Some (symbol, $"a call of '{memberName}', a member that resumes its continuation more than once,")
                | Some _ -> Some (symbol, $"a call of '{memberName}', a member that captures its continuation and takes more than three arguments,")
                | None -> None))
        |> Map.ofSeq
    if notCompiled.IsEmpty then None
    else
        module'
        |> Seq.collect SyntaxTree.ofItem
        |> Seq.collect SyntaxTree.expressionsWithin
        |> Seq.tryPick (fun expr -> references |> Map.tryFind expr.Id |> Option.bind (fun symbol -> notCompiled |> Map.tryFind symbol) |> Option.map (fun what -> expr, what))

/// The first name in `module'` that gives, as a function value, a top-level def that requires a context with a
/// capturing member, where the value's type among `exprTypes` doesn't require the context: the instance is found where
/// the def is named, so nothing in the value's type says that a call of it can stop, and what it is given to would
/// carry on past a call that stopped. With the def's name. A lambda that calls the def requires the context, and is
/// compiled.
let capturingFunctionNamed (typeDefs: Map<string, TypeDefInfo>) (symbols: Map<SymbolId, Symbol>) (references: Map<NodeId, SymbolId>) (exprTypes: Map<NodeId, Ty>) (module': TopLevelItem list) : (Expression * string) option =
    let capturing =
        typeDefs
        |> Map.filter (fun _ info -> info.IsContext && info.Members |> Map.exists (fun memberName _ -> (Resumes.resumption info memberName).IsSome))
    let isCapturing (context: TypeExpr) =
        match context.Kind with
        | TypeName name
        | TypeApply(name, _) -> capturing.ContainsKey name
        | _ -> false
    let requiring =
        module'
        |> List.choose (function
            | Kind (Def (ValueDef(_, name, typeOpt, value))) when extractContextTypes typeOpt value |> List.exists isCapturing -> Some name
            | _ -> None)
        |> Set.ofList
    let requiresOne (ty: Ty) =
        match Unifier.unalias ty with
        | TyFunc(_, _, contexts) ->
            contexts |> List.exists (fun context -> match Unifier.unalias context with TyApply(name, _) | TyAlias(name, _, _) -> capturing.ContainsKey name | _ -> false)
        | _ -> false
    if capturing.IsEmpty || requiring.IsEmpty then None
    else
        module'
        |> Seq.collect SyntaxTree.ofItem
        |> Seq.collect SyntaxTree.expressionsWithin
        |> Seq.tryPick (fun expr ->
            match expr.Kind with
            | IdentifierExpr name when requiring.Contains name ->
                let isTopLevel = references |> Map.tryFind expr.Id |> Option.bind (fun symbol -> symbols |> Map.tryFind symbol) |> Option.exists (fun symbol -> symbol.Kind = TopLevelValue)
                if isTopLevel && not (exprTypes |> Map.tryFind expr.Id |> Option.exists requiresOne) then Some (expr, name) else None
            | _ -> None)

/// The names `contexts`, the contexts a definition's signature requires, give the associated contexts of each, `effect`
/// in `[Walk(c, effect), effect]` (see `LowerInput.AssociatedContextVariables`).
let associatedContextVariables (typeDefs: Map<string, TypeDefInfo>) (contexts: TypeExpr list) : string list =
    contexts
    |> List.collect (fun ctxType ->
        match ctxType.Kind with
        | TypeApply(baseName, arguments) ->
            match typeDefs |> Map.tryFind baseName with
            | Some info when not info.AssociatedContexts.IsEmpty && info.Parameters.Length = arguments.Length ->
                List.zip info.AssociatedTypes (List.skip (arguments.Length - info.AssociatedTypes.Length) arguments)
                |> List.choose (fun (associated, arg) ->
                    match arg.Kind with
                    | TypeVar varName when List.contains associated info.AssociatedContexts -> Some varName
                    | _ -> None)
            | _ -> []
        | _ -> [])
    |> List.distinct
