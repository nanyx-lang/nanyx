/// How code generation (see `CodeGen`) lowers a typed module to the core IR: its foreign functions taken out, its
/// lambdas lifted, and its definitions lowered, with the first thing that cannot be compiled reported where it is written.
module Transpiler.Wasm.CodeGenLowering

open System
open System.Text
open NyxCompiler
open Parser.Program
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.WasmAllocator
open Transpiler.Wasm.WasmRuntime
open Transpiler.Wasm.Wat
open Transpiler.Wasm.CodeGenContexts
open Transpiler.Wasm.DataSegments
open Transpiler.Wasm.LowerReads
open Transpiler.Wasm.Backend
open Transpiler.Wasm.LowerReads
open Transpiler.Wasm.FunctionTable
open Transpiler.Wasm.CodeGenContextParameters

/// The foreign functions `typed` declares (see `ExternSyntax`), and its component imports (see `ComponentImports`), by
/// name, and its items without them: each is an import of the module, not a function it defines, or a function the
/// module defines for a component import. Two that import one function with different types are an error, which
/// the type checker reports only for two in one module.
let internal foreignFunctions (typed: TypedModule) : Map<string, Extern> * TopLevelItem list =
    let typed = RootProgram.ofModule typed
    let imports = ComponentInterface.imports typed
    let declared =
        typed.Module
        |> List.choose (fun item ->
            match item.Kind with
            // A component import is a foreign function the module defines itself (see `ComponentImports`).
            | Def (ValueDef(_, name, _, ({ Kind = ComponentImportSyntax.Import _ } as value))) ->
                match imports |> List.tryFind (fun func -> func.Export.Definition = name) with
                | Some func -> Some (name, ComponentInterface.externOf func, value.Span)
                | None -> raise (BackendFailure (internalErrorDiagnostic $"the import '{name}' has a type that can't cross a component's boundary" (Some value.Span)))
            | Def (ValueDef(_, name, _, ({ Kind = ExternSyntax.Import(importModule, importName) } as value))) ->
                match typed.Types |> Map.tryFind name |> Option.bind Externs.signatureOfType with
                | Some (parameters, result) ->
                    Some (name, { Module = importModule; Name = importName; Parameters = parameters; Result = result }, value.Span)
                | None -> raise (BackendFailure (internalErrorDiagnostic $"the foreign function '{name}' has a type other than value types" (Some value.Span)))
            | _ -> None)
    match Externs.conflicts declared with
    | error :: _ -> raise (BackendFailure error)
    | [] ->
        let names = declared |> List.map (fun (name, _, _) -> name) |> Set.ofList
        let others =
            typed.Module
            |> List.filter (function
                | Kind (Def (ValueDef(_, name, _, _))) -> not (names.Contains name)
                | _ -> true)
        declared |> List.map (fun (name, declared, _) -> name, declared) |> Map.ofList, others

/// The definition a component's export, as the caller that asked for it names it, is in the program `typed`: the
/// caller reads the module as it is written, and the program knows its definitions by their names.
let internal exportedDefinition (typed: TypedModule) (export: ComponentExport) : string =
    typed.ComponentExports
    |> List.tryFind (fun own -> own.Module = export.Module && own.Name = export.Name)
    |> Option.map _.Definition
    |> Option.defaultValue export.Definition

// A specialisation is only called by the functions compiled with it; a definition that is not generic is exported,
// unless the function is one of its specialisations on known context members (see `CoreIrLowerKnown`), or the
// definition declares contexts, whose members no host could pass, or the function is a second version that gives a tag's
// parts (see `CoreIrTagReturns`) or fills a hole with its result (see `CoreIrTailCons`), which only the module's own code calls.
// `exportedAs` gives the name a definition is exported under: a definition of the root's own as the root writes it (see
// `RootNames.Written`), and any other by its name.
let internal exportNameOf (exportedAs: string -> string) (functionContextRequirements: Map<string, ContextMemberKey list>) (specialisations: Set<string>) (func: CoreIr.Function) =
    if func.TypeArguments.IsEmpty
       && not (specialisations.Contains func.Name)
       && not (functionContextRequirements.ContainsKey func.Source)
       && not (CoreIrTagReturns.isPartsName func.Name)
       && not (Nanyx.MadeFunctions.isFilling func.Name) then
        Some (exportedAs func.Source)
    else None

let internal emitFromCoreIr (exportedAs: string -> string) (functionContextRequirements: Map<string, ContextMemberKey list>) (context: CoreIrEmit.EmitContext) (specialisations: Set<string>) (func: CoreIr.Function) =
    EmitCache.emitFunction context func (exportNameOf exportedAs functionContextRequirements specialisations func)

/// The name each definition of the program `typed` is exported under (see `exportNameOf`).
let internal exportedAsOf (typed: TypedModule) : string -> string =
    match typed.Root with
    | Some root when not root.Written.IsEmpty -> fun name -> root.Written |> Map.tryFind name |> Option.defaultValue name
    | _ -> id

/// What lowering a module gives: its definitions, the keys of the context members each requires, and its functions
/// in the core IR.
type internal LoweredModule =
    { Definitions: (string * TypeExpr option * Expression) list
      ContextRequirements: Map<string, ContextMemberKey list>
      Lowered: CoreIrLowerInput.Lowered<unit> }

/// The entries of `own` and of `inlined`, a module's and those of the definitions inlined from its imports, with
/// `inlined`'s where both have one. The fewer are added to the more: a program's root is often a few definitions over
/// a program of thousands, whose table a build after an edit is given as it was (see `InlinedTypes.ofProgram`).
let private withInlined (own: Map<'K, 'V>) (inlined: Map<'K, 'V>) : Map<'K, 'V> =
    if own.Count <= inlined.Count then own |> Map.fold (fun acc key value -> if acc.ContainsKey key then acc else acc.Add(key, value)) inlined
    else inlined |> Map.fold (fun acc key value -> acc.Add(key, value)) own

/// The types of `typed`'s nodes, its own and those of the definitions inlined from its imports.
let internal allExprTypesOf (typed: TypedModule) =
    let typed = RootProgram.ofModule typed
    withInlined typed.ExprTypes typed.InlinedExprTypes.Value

/// `typed` lowered to the core IR, with the first thing that cannot be compiled reported where it is written.
let internal lowerTypedModule (options: WasmOptions) (typed: TypedModule) : LoweredModule =
    let typed = RootProgram.ofModule typed
    let contextInstances = typed.ContextInstances
    let checkedTypes = typed.ExprTypes
    let allExprTypes = allExprTypesOf typed
    let checkedNodeTypes = allExprTypes
    let externs, module' = foreignFunctions typed
    // Its coverage points, numbered before anything else is wrapped, as `coveragePoints` numbers them.
    let module', allExprTypes = Coverage.wrap (Set.ofList options.CoverageIn) allExprTypes module'
    // The values the program's own code binds and gives, each made a `dbg` of it, when it shows them.
    let module', allExprTypes = ShownValues.wrap (Set.ofList options.ShowValuesIn) allExprTypes module'
    // The definitions synthesized instances are made of are passed as function values.
    let synthesizedMembers =
        contextInstances
        |> Map.values
        |> Seq.collect (List.map (Option.map ContextInstance.unwrapped) >> List.choose (function
            | Some (InstanceSynthesized members) -> Some (List.map snd members)
            | Some (InstanceDerived members) -> Some (members |> List.map (fun (_, definition, _) -> definition))
            | _ -> None) >> List.concat)
        |> Set.ofSeq
    // Each record type's fields, in the order a record stores them, and their types, which lifting leaves as they are.
    let typeLayouts, typeFieldTypes = extractTypeLayouts module'
    // The module's types, and the contexts of the modules it imports that it doesn't name itself, which a definition
    // inlined from one of them may require (see `TypedModule.InlinedTypeDefs`).
    let typeDefs = typed.InlinedTypeDefs.Value |> Map.fold (fun acc name info -> acc |> Map.add name info) typed.TypeDefs
    match CodeGenContexts.capturingMemberNamed typeDefs typed.References module' with
    | Some (expr, what) -> raise (BackendFailure (lowerFailureDiagnostic (CoreIrLowerInput.NotYet what) (Some expr.Span)))
    | None -> ()
    match CodeGenContexts.capturingFunctionNamed typeDefs typed.Symbols typed.References allExprTypes module' with
    | Some (expr, name) ->
        let what = $"'{name}' given as a function value, which requires a context with a member that captures its continuation: write a function that calls it, as in `{{ x -> {name}(x) }}`,"
        raise (BackendFailure (lowerFailureDiagnostic (CoreIrLowerInput.NotYet what) (Some expr.Span)))
    | None -> ()
    // The members of each context, as a function value that requires the context takes them.
    let contextLayouts = contextLayoutsOf typeDefs typeLayouts (membersCalledWaiting typed module')
    // A lambda lifted out of a function that requires contexts captures the function's members it may call, by the names
    // of the parameters they come in, so that it can call them and pass them on.
    let memberCaptures =
        let defs = module' |> List.choose (function Kind (Def (ValueDef(_, name, typeOpt, expr))) -> Some(name, typeOpt, expr) | _ -> None)
        contextMemberKeys defs contextLayouts typeLayouts
    // A function that is passed context members where it is called: one whose type requires contexts, or context variables,
    // or a local function that requires contexts, whose call may be passed one the def around it has.
    let localsRequiringContexts =
        typed.LocalContexts |> Map.keys |> Seq.choose (fun symbol -> typed.Symbols |> Map.tryFind symbol |> Option.map _.Name) |> Set.ofSeq
    let requiresContexts (name: string) =
        memberCaptures.ContainsKey name
        || localsRequiringContexts.Contains name
        || match typed.Types |> Map.tryFind name |> Option.map Unifier.unalias with
           | Some (TyFunc(_, _, contexts)) -> not (Unifier.writtenContexts contexts).IsEmpty
           | _ -> false
    // A lambda is passed the members of the contexts its type requires at each call, so it does not capture them, and
    // a local function those of the contexts it requires too, which its lambda's type leaves out (see `localContextOf`).
    // Those of a parameterised context are keyed as the local writes them (`Eq_b_==`), as a lifted local has them in scope (see
    // `CoreIrLowerInstances.byWrittenKeys`), since a key needs the type variable's name: a lambda inside the local
    // captures them from it by those keys (#2813). So is a lambda's of a context at a type variable of its owner's, by
    // the name the owner's signature gives the variable (see `CoreIrLowerInstances.namedKeys`).
    let passedMembers (local: LambdaLifting.LocalDefinition option) (lambda: Expression) =
        let ofType =
            match checkedTypes |> Map.tryFind lambda.Id with
            | Some (TyFunc(_, _, contexts)) ->
                (CoreIrLowerTypes.contextMembersOf contextLayouts contexts |> List.map fst) @ CoreIrLowerInstances.namedKeys contextLayouts contexts
            | _ -> []
        let ofLocal =
            local
            |> Option.bind (fun local -> localContextOf typed checkedTypes local lambda)
            |> Option.map (fun (_, written, _, contexts) ->
                let plain = contexts |> List.filter (function FunctionContexts.PlainContext _ -> true | _ -> false)
                (CoreIrLowerTypes.contextMembersOf contextLayouts plain |> List.map fst) @ CoreIrLowerInstances.writtenKeys contextLayouts written)
            |> Option.defaultValue []
        ofType @ ofLocal |> Set.ofList
    // The lambdas of the context members nothing reads, before lifting takes them out of their `use`s.
    let unreadMembers = UnreadMembers.lambdas (contextLayouts.Plain.Keys |> Set.ofSeq) module'
    let module', liftedOrigins, functionWrappers, useKeys, useBindingContexts =
        Nanyx.Phases.step "lifting lambdas" (fun () ->
            LambdaLifting.lift (waitingMembersOf contextLayouts) (externs |> Map.map (fun _ declared -> declared.Parameters.Length)) synthesizedMembers memberCaptures requiresContexts passedMembers typed.UseContexts (typed.AmbientMembers |> List.map _.Definition) module')
    let localContexts = localContextsOf typed checkedTypes liftedOrigins
    let withLocalContexts (exprTypes: Map<NodeId, Ty>) =
        localContexts
        |> Map.fold (fun (acc: Map<NodeId, Ty>) node (_, _, lambdaTy, contexts) ->
            match Unifier.unalias lambdaTy with
            | TyFunc(input, output, own) -> acc |> Map.add node (TyFunc(input, output, own @ List.filter carried contexts |> List.distinct))
            | _ -> acc) exprTypes
    // Each name that refers to one of those functions, by its node, with the contexts it requires and its lambda's type.
    let localCallees =
        let bySymbol = localContexts |> Map.values |> Seq.map (fun (symbol, _, lambdaTy, contexts) -> symbol, (contexts, lambdaTy)) |> Map.ofSeq
        typed.References |> Map.filter (fun _ symbol -> bySymbol.ContainsKey symbol) |> Map.map (fun _ symbol -> bySymbol.[symbol])
    let defs =
        module'
        |> List.choose (function
            | Kind (Def (ValueDef(_, name, typeOpt, expr))) -> Some(name, typeOpt, expr)
            | _ -> None)

    let topLevelExprs =
        module'
        |> List.choose (function
            | Kind (Expr expr) -> Some expr
            | _ -> None)

    let shapeWrappers =
        SyntaxTree.typeDefinitions module'
        |> List.choose (function
            | TypeDef(name, _, _, body) when (match body.Kind with TypeRecord _ -> false | _ -> true) -> Some name
            | _ -> None)
        |> Set.ofList

    // The contexts each function's annotation requires (`TypeWithContext`), and the keys of their members (see
    // `contextMemberKeys`).
    let functionContextTypes =
        defs
        |> List.choose (fun (name, typeOpt, value) ->
            match extractContextTypes typeOpt value with
            | [] -> None
            | contextTypes -> Some (name, contextTypes))
        |> Map.ofList

    let functionContextRequirements = contextMemberKeys defs contextLayouts typeLayouts

    let declaredContexts = declaredContextsOf typed defs

    // The ambient context instance: the definition the type checker found for each member of an ambient context
    // (`TypedModule.AmbientMembers`) stands in for that member whenever a callee requires the context and the caller
    // has nothing else to supply.
    // This is how the runtime-provided `Console` (the members of the `Console` the host's prelude brings in) reaches the top level of a
    // module. A function that requires the context, as its type writes or as it was inferred to, is passed the members
    // of the instance where it is called: an `@entry` is passed its host's.
    // Closure conversion made a wrapper for each such function, so the member is a closure over it.
    // Lambda lifting made those wrappers only where something may need them.
    let ambientContextMembers =
        typed.AmbientMembers
        |> List.distinctBy (fun ambient -> ContextMemberKey.plain ambient.Context ambient.Member)
        |> List.filter (fun ambient -> not (functionContextRequirements.ContainsKey ambient.Definition))
        |> List.choose (fun ambient ->
            functionWrappers |> Map.tryFind ambient.Definition |> Option.map (fun wrapper -> ContextMemberKey.plain ambient.Context ambient.Member, wrapper))
        |> Map.ofList

    // The lifted lambdas of the context members nothing reads, which are lowered as traps.
    let unreadLambdas = liftedOrigins |> Map.filter (fun _ origin -> unreadMembers.Contains origin.Lambda.Id) |> Map.keys |> Set.ofSeq
    let dimensionPrinters =
        MeasuredText.attachedPrinters typed.Types
        |> List.filter (fun (_, printer) -> defs |> List.exists (fun (name, _, _) -> name = printer))
        |> Map.ofList

    // The units of the program, each a source module's definitions as the program holds them with the functions made
    // from them. A name the program holds from no module, its root's own, is no unit's.
    let unitOfName = System.Collections.Generic.Dictionary<string, string>()
    for source in typed.Sources do
        for name in source.Definitions do
            unitOfName.[name] <- source.Key
    let unitOf (name: string) : string =
        match unitOfName.TryGetValue name with
        | true, unit -> unit
        | false, _ ->
            match unitOfName.TryGetValue(Nanyx.MadeFunctions.definitionOf name) with
            | true, unit -> unit
            | false, _ -> null
    // The expressions of a definition's body, with those of the lambdas lifted out of it.
    let bodyOf (name: string) (value: Expression) = value :: LambdaLifting.liftedFrom liftedOrigins name |> List.collect SyntaxTree.expressionsWithin
    // What each unit's check found of its nodes (see `SourceNodes`): a function of a unit reads its nodes there, and
    // not in the program's tables (see D2.3 of N5 by definition, in The compiler's architecture).
    let nodesOf = System.Collections.Generic.Dictionary<string, SourceNodes>()
    for source in typed.Sources do
        match ProgramSources.nodesOf typed source with
        | Some nodes -> nodesOf.[source.Key] <- nodes
        | None -> raise (CoreIr.InternalError $"the check of '{source.Key}', which the program was gathered from, is not held")
    // Where the call at a node finds its contexts, for the function being lowered.
    let instancesAt (node: NodeId) =
        match Recording.Unit with
        | null -> contextInstances |> Map.tryFind node
        | unit -> nodesOf.[unit].Instances node
    // The types of the nodes the coverage and shown-value wrappers made, which no check has.
    let madeNodeTypes =
        if options.CoverageIn.IsEmpty && options.ShowValuesIn.IsEmpty then Map.empty
        else allExprTypes |> Map.filter (fun node _ -> not (checkedNodeTypes.ContainsKey node))
    // The function each wrapper calls.
    let wrappedBy = functionWrappers |> Map.toList |> List.map (fun (function', wrapper) -> wrapper, function') |> Map.ofList
    // The types of the closures a unit's definitions make over functions that require plain contexts, with those
    // contexts, by the closure's node (see `carryPlainContexts`, which gives the program's table the same).
    let carriedTypes = System.Collections.Generic.Dictionary<NodeId, Ty>()
    for name, _, value in defs do
        match unitOf name with
        | null -> ()
        | unit ->
            let nodes = nodesOf.[unit]
            let typeOf (node: NodeId) = madeNodeTypes |> Map.tryFind node |> Option.orElseWith (fun () -> nodes.ExprType node)
            for node, ty in carriedPlainContexts typeDefs functionContextTypes wrappedBy typeOf value do
                carriedTypes.[node] <- ty
    // The type of a node of a unit, as lowering reads it.
    let unitNodeType (unit: string) (node: NodeId) : Ty option =
        match carriedTypes.TryGetValue node with
        | true, ty -> Some ty
        | false, _ -> madeNodeTypes |> Map.tryFind node |> Option.orElseWith (fun () -> nodesOf.[unit].ExprType node)
    // What each definition of a unit shows the functions that name it, which is the engine's to work out and to keep
    // (see `BackendEngine`).
    let asked = BackendEngine.take ()
    let shownByName =
        if typed.Sources.IsEmpty then System.Collections.Generic.Dictionary<string, CoreIrLowerInput.DefinitionShown>()
        else
            Nanyx.Phases.step "what each definition shows lowering" (fun () ->
                let codeOf = System.Collections.Generic.Dictionary<string, TypeExpr option * Expression>()
                for name, written, value in defs do
                    codeOf.[name] <- (written, value)
                // The names of each unit: its definitions, the functions made from them, and those with a type or a
                // foreign declaration and no value.
                let namesOf = System.Collections.Generic.Dictionary<string, ResizeArray<string>>()
                let seen = System.Collections.Generic.HashSet<string>()
                let add (name: string) =
                    match unitOf name with
                    | null -> ()
                    | unit when seen.Add name ->
                        match namesOf.TryGetValue unit with
                        | true, names -> names.Add name
                        | false, _ -> namesOf.[unit] <- ResizeArray [ name ]
                    | _ -> ()
                for name, _, _ in defs do add name
                for name in typed.Types.Keys do add name
                for name in externs.Keys do add name

                let given (name: string) : BackendEngine.DefinitionGiven =
                    let code = match codeOf.TryGetValue name with | true, code -> Some code | false, _ -> None
                    let nodes = nodesOf.[unitOf name]
                    { Name = name
                      Code = code
                      BodyTypes =
                        (match code with
                         | Some(_, value) -> lazy (bodyTypesOf nodes.ExprType nodes.AssociatedArguments (bodyOf name value))
                         | None -> Lazy<Ty list>.CreateFromValue [])
                      OwnTypes =
                        (match code with
                         | Some(_, value) -> lazy (bodyTypesOf nodes.ExprType nodes.AssociatedArguments (SyntaxTree.expressionsWithin value))
                         | None -> Lazy<Ty list>.CreateFromValue [])
                      Prints =
                        (match code with
                         | Some(_, value) -> lazy (CoreIrLowerCallee.printsOf nodes.ExprType value)
                         | None -> Lazy<CoreIrLowerInput.Prints>.CreateFromValue { Direct = Set.empty; Closures = []; Calls = [] })
                      Type = typed.Types |> Map.tryFind name
                      Extern = externs |> Map.tryFind name
                      Declared = declaredContexts |> Map.tryFind name }
                let units =
                    typed.Sources
                    |> List.map (fun source ->
                        source.Key, source.Check, (match namesOf.TryGetValue source.Key with | true, names -> List.ofSeq names | false, _ -> []))
                BackendEngine.shownOf asked (contextLayouts, typeLayouts, typeDefs) units (given >> BackendEngine.MadeOf.ofGiven) given)
    let shownOf (name: string) =
        match shownByName.TryGetValue name with
        | true, shown -> Some shown
        | false, _ -> None
    // A table by node, whose reads by a function of a unit are of what that unit's check gives.
    let ofUnit (ofUnit: string -> NodeId -> 'V option) (table: Table<NodeId, 'V>) =
        table.OfUnit <- Some ofUnit
        table
    // A table of what definitions show other units, whose reads of another unit's definition are reads of what that
    // definition shows.
    let shownTable (name: string) (table: Map<string, 'V>) (of': CoreIrLowerInput.DefinitionShown -> 'V option) =
        let table = Table.ofMap name table
        table.ShownBy <- Some(fun key -> match unitOf key with null -> None | unit -> shownOf key |> Option.map (fun shown -> unit, box shown, of' shown))
        table
    // Every definition that is not generic, the start function, and the specialisations and lifted functions they
    // need. Each is emitted once, after the passes that optimise it (see `CodeGen.transpileTypedModuleWithOptions`): the
    // emitter fails only on a bug in the compiler, which that emit reports at the definition, so a function isn't
    // emitted here first to find out whether it can be.
    let lowered =
        let input: CoreIrLowerInput.LowerInput =
            { Definitions = defs |> List.map (fun (name, _, expr) -> name, expr)
              DefinitionSpans =
                // A def's symbol is declared at its name, on the line its `def` starts on, in the file of its value.
                let declared =
                    typed.Symbols
                    |> Map.values
                    |> Seq.filter (fun symbol -> symbol.Kind = TopLevelValue)
                    |> Seq.map (fun symbol -> (symbol.Name, symbol.Declaration.File), symbol.Declaration)
                    |> Map.ofSeq
                // A def the backend names otherwise is declared by the name it is written by (see `TypedModule.WrittenNames`).
                let writtenOf (name: string) = typed.WrittenNames |> Map.tryFind name |> Option.defaultValue name
                defs
                |> List.choose (fun (name, _, expr) ->
                    declared |> Map.tryFind (name, expr.Span.File)
                    |> Option.orElse (declared |> Map.tryFind (writtenOf name, expr.Span.File))
                    |> Option.map (fun span -> name, span))
                |> Map.ofList
                |> Table.ofMap "DefinitionSpans"
              Externs = shownTable "Externs" externs _.Extern
              ExprTypes =
                allExprTypes
                |> carryPlainContexts typeDefs functionContextTypes wrappedBy module'
                |> withLocalContexts
                |> Table.ofMap "ExprTypes"
                |> ofUnit unitNodeType
              CalleeTypes =
                withInlined typed.CalleeTypes typed.InlinedCalleeTypes.Value
                |> Table.ofMap "CalleeTypes"
                |> ofUnit (fun unit node -> nodesOf.[unit].CalleeType node)
              AssociatedArguments =
                typed.AssociatedArguments
                |> Table.ofMap "AssociatedArguments"
                |> ofUnit (fun unit node -> nodesOf.[unit].AssociatedArguments node)
              AssociatedContextVariables =
                shownTable "AssociatedContextVariables" (functionContextTypes |> Map.map (fun _ contexts -> CodeGenContexts.associatedContextVariables typeDefs contexts)) _.AssociatedContextVariables
              DefinitionTypes = shownTable "DefinitionTypes" typed.Types _.Type
              ContextParameters =
                let parameters =
                    functionContextRequirements
                    |> Map.map (fun name _ -> coreIrContextParameters defs contextLayouts functionContextTypes typeLayouts functionContextRequirements typeDefs typed.Types declaredContexts (lazy (match defs |> List.tryFind (fun (defName, _, _) -> defName = name) with Some(_, _, value) -> bodyTypesOf (fun node -> allExprTypes |> Map.tryFind node) (fun node -> typed.AssociatedArguments |> Map.tryFind node) (bodyOf name value) | None -> [])) name)
                shownTable "ContextParameters" parameters _.ContextParameters
              ContextArguments =
                let read =
                    recorded "ContextArguments" (fun (name, callId, scopeKeys, passed) ->
                        try
                            Ok (contextArguments
                                    functionContextRequirements functionContextTypes contextLayouts typeLayouts instancesAt functionWrappers
                                    ambientContextMembers scopeKeys passed name callId)
                        with Failure message -> Error message)
                fun name callId scopeKeys passed -> read (name, callId, scopeKeys, passed)
              VariableArguments =
                let read =
                    recorded "VariableArguments" (fun (callId, subst, scopeKeys: Set<ContextMemberKey>) ->
                        instancesAt callId
                        |> Option.defaultValue []
                        |> List.choose (function Some (InstanceForVariable(context, instance)) -> Some (context, instance) | _ -> None)
                        |> List.collect (fun (context, instance) ->
                            CoreIrLowerTypes.contextMembersOf contextLayouts [ CoreIrLowerTypes.substitute subst context ]
                            |> List.choose (fun (key, _) ->
                                match key with
                                | InstanceMember(_, memberName) ->
                                    match foundMember functionWrappers scopeKeys memberName instance with
                                    | Some (Choice1Of2 inScope) when scopeKeys.Contains inScope -> Some (key, CoreIrLowerInput.MemberInScope inScope)
                                    | Some (Choice2Of2 argument) -> Some (key, argument)
                                    | _ -> None
                                | _ -> None))
                        |> List.distinctBy fst
                        |> Map.ofList)
                fun callId subst scopeKeys -> read (callId, subst, scopeKeys)
              FoundMember =
                let read =
                    recorded "FoundMember" (fun (callId, index, memberName, scopeKeys) ->
                        instancesAt callId
                        |> Option.bind (List.tryItem index >> Option.flatten)
                        |> Option.bind (foundMember functionWrappers scopeKeys memberName))
                fun callId index memberName scopeKeys -> read (callId, index, memberName, scopeKeys)
              LocalCallees = localCallees |> Table.ofMap "LocalCallees"
              ContextLayouts = contextLayouts
              AmbientMembers = ambientContextMembers |> Table.ofMap "AmbientMembers"
              UseKeys = useKeys |> Table.ofMap "UseKeys"
              UseBindingContexts = useBindingContexts |> Table.ofMap "UseBindingContexts"
              MemberContexts = memberContextsOf typeDefs typed.References |> Table.ofMap "MemberContexts"
              BuiltInHoles =
                let holes = contextInstances |> Map.filter (fun _ found -> found = [ Some InstanceBuiltIn ]) |> Map.keys |> Set.ofSeq |> TableSet.ofSet "BuiltInHoles"
                holes.OfUnit <- Some(fun unit node -> nodesOf.[unit].Instances node = Some [ Some InstanceBuiltIn ])
                holes
              TopLevelReferences =
                typed.References
                |> Map.filter (fun node _ -> not (typed.ImportReferences.ContainsKey node))
                |> Map.toSeq
                |> Seq.choose (fun (node, symbol) ->
                    typed.Symbols
                    |> Map.tryFind symbol
                    |> Option.filter (fun declared -> declared.Kind = TopLevelValue)
                    |> Option.map (fun declared -> node, declared.Declaration))
                |> Map.ofSeq
                |> Table.ofMap "TopLevelReferences"
              RecordConstructors = typeLayouts.Keys |> Set.ofSeq |> TableSet.ofSet "RecordConstructors"
              ShapeWrappers = shapeWrappers |> TableSet.ofSet "ShapeWrappers"
              Lifted =
                [ yield! liftedOrigins |> Map.toList |> List.map (fun (name, origin) ->
                    let written = localContexts |> Map.tryFind origin.Lambda.Id |> Option.map (fun (_, written, _, _) -> written) |> Option.defaultValue []
                    name, CoreIrLowerInput.LiftedLambda(origin.Lambda, origin.Captured, origin.Owner, written))
                  yield! functionWrappers |> Map.toList |> List.map (fun (wrapped, wrapper) -> wrapper, CoreIrLowerInput.FunctionWrapper wrapped) ]
                |> Map.ofList
                |> Table.ofMap "Lifted"
              UnreadMembers = unreadLambdas |> TableSet.ofSet "UnreadMembers"
              TopLevel = topLevelExprs
              Exported = options.ComponentExports |> List.map (fun (_, func) -> exportedDefinition typed func.Export)
              NamedTypes =
                typed.TypeDefs
                |> Map.filter (fun _ info -> not info.IsContext)
                |> Map.map (fun _ info -> TyNominal(TypeDefInfo.nominalId info, info.Parameters |> List.map TyVar, info.Underlying, TypeDefInfo.facts info))
                |> Table.ofMap "NamedTypes"
              Dbg = if options.Release then CoreIrLowerInput.Stripped else CoreIrLowerInput.PrintedFrom options.SourceRoot
              Probes = options.Probes
              Units =
                // Without the symbols of their names, which lowering never reads and a module checked again gives anew: the
                // units are what every lowering reads of the module as a whole, which a cache of it keeps nothing past a
                // change to (see `CoreIrLowerInput.settings`).
                if defs |> List.exists (fun (name, _, _) -> name = MeasuredText.intFunction) then
                    Some (typed.Units |> Map.toList |> List.map (fun (_, unit) -> { unit with Symbol = None }))
                else None
              DimensionPrinters = dimensionPrinters |> Table.ofMap "DimensionPrinters"
              TypeIds = CoreIrTypeIds.TypeIds()
              TypeDefinitions = typeDefs |> Table.ofMap "TypeDefinitions"
              UnitOf = unitOf
              ShownOf = shownOf
              NamedOf = BackendEngine.namedOf asked
              PrintedOf = BackendEngine.printedOf asked }
        LowerCache.startBuild (box (CoreIrLowerInput.settings input))
        // What lowering reads that is made from the whole program, and so can change for a function of a module no
        // build checked again: its settings, the functions with a wrapper, which lifting makes where anything in the
        // program uses one as a value, the context members nothing in it reads, the members of its ambient contexts, and
        // the printers of its dimensions. A build keeps what the last lowered only while these are as they were (see
        // `CoreIrLowerModule.Kept`).
        let program = box (CoreIrLowerInput.settings input, functionWrappers, unreadLambdas, ambientContextMembers, dimensionPrinters)
        try Nanyx.Phases.step "lowering each definition" (fun () -> CoreIrLowerModule.lowerModuleKept typed.Sources program input CoreIrReach.namesOf)
        // What the passes after the lowering make has no place, even after a lowering that stopped part way.
        finally
            CoreIr.Places.Current <- None
            // The engine is the build's until lowering has asked it all it asks, and the next build's after.
            BackendEngine.keep asked

    // The first thing that cannot be compiled is reported where it is written.
    match lowered.Failures with
    | (_, failure, span) :: _ -> raise (BackendFailure (lowerFailureDiagnostic failure span))
    | [] -> ()

    { Definitions = defs; ContextRequirements = functionContextRequirements; Lowered = lowered }
