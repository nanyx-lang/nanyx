/// The pieces code generation (see `CodeGen`) writes a module from once its functions are lowered to the core IR and
/// optimised: where its static data goes in memory, how its functions are emitted, its imports, the runtime helpers and
/// globals it declares, and the module's text put together from them.
module Transpiler.Wasm.CodeGenModule

open System
open System.Collections.Generic
open NyxCompiler
open Parser.Program
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.WasmAllocator
open Transpiler.Wasm.WasmRuntime
open Transpiler.Wasm.Wat
open Transpiler.Wasm.DataSegments
open Transpiler.Wasm.Backend
open Transpiler.Wasm.FunctionTable
open Transpiler.Wasm.CodeGenLowering
open Transpiler.Wasm.CodeGenCoreIr

/// The name each function of a definition is written by, where a stack would show another (see `CoreIrEmit.nameMarker`):
/// of those inlining leaves out too, which the places of the code inlined from them name.
let internal nameMarkers (options: WasmOptions) (typed: TypedModule) (definitionFunctions: CoreIr.Function list) =
    let typed = RootProgram.ofModule typed
    if options.Places then
        definitionFunctions
        |> List.filter (fun func -> not (func.Name.StartsWith "__" || Nanyx.MadeFunctions.isLifted func.Name))
        // By the function's name, which a frame has, and by its definition's, which a probe's entry has.
        |> List.collect (fun func ->
            let written = typed.WrittenNames |> Map.tryFind func.Source |> Option.defaultValue func.Source
            [ func.Name; func.Source ] |> List.filter ((<>) written) |> List.map (fun name -> CoreIrEmit.nameMarker name written))
        |> List.distinct
    else []

/// The discriminant of each tag of the functions emitted, numbered from 1 in order of name: those `facts` has, with the
/// tags of the types a component's exports take and give, which their functions may never write.
let internal tagIds (options: WasmOptions) (facts: CoreIrFacts.ModuleFacts) =
    let exportTags = options.ComponentExports |> List.collect (fun (_, func) -> List.map snd func.Parameters @ Option.toList func.Result) |> List.collect WitType.tags
    facts.Tags @ exportTags |> List.distinct |> List.sort |> List.mapi (fun index name -> name, index + 1) |> Map.ofList

/// Where a module's static data goes in linear memory, below the heap (see `memoryLayout`).
type internal MemoryLayout =
    { /// The address of each string literal.
      StringOffsets: Map<string, int>
      /// Each string literal, where it goes and its bytes.
      StringData: (string * int * byte array) list
      /// The address of each static closure, by the function it is over.
      StaticClosures: Map<string, int>
      /// The address of the block the host keeps its state in.
      HostState: int
      /// The address of the table of powers of five.
      PowersOfFive: int
      /// The address of the coverage block.
      Coverage: int
      /// The address of the constant items of each array literal.
      ArrayDataOffsets: Map<CoreIr.IrType * CoreIr.Atom list, int>
      /// The address of each array of constants laid out whole (see `CoreIr.AStaticArray`).
      StaticArrays: Map<CoreIr.IrType * CoreIr.Atom list, int>
      /// The data segments of the arrays of constants, and of the constant items of other array literals.
      ArrayDataSegments: string list
      /// The address of the static cell of each tag with a constant payload (see `StaticTags`).
      StaticTags: Map<string * CoreIr.Atom, int>
      /// Where the free-list heads and the heap start.
      HeapBase: int
      /// The memory's declaration, with enough pages to hold the static data and the free-list heads.
      MemoryDirective: string }

/// Where the static data of a module whose functions have `facts` goes, from the string literals up: the static
/// closures, the host's block, the powers of five, the coverage block, the items of array literals and the scratch block
/// of writing a float, each only in a module that uses it, and the free-list heads and the heap after them.
let internal memoryLayout (options: WasmOptions) (facts: CoreIrFacts.ModuleFacts) : MemoryLayout =
    // A checked module lays out what its memory checks write with its own literals.
    let literals =
        if options.CheckMemory then facts.Strings @ (MemoryChecks.messages |> List.except facts.Strings)
        else facts.Strings
    let stringLiteralMap, stringLiteralData = buildStringLiteralMap literals
    // The static closures go after the literals, and the free-list heads and the heap after them, however far they run.
    let staticClosureMap = staticClosureOffsets facts.StaticClosures (stringDataEnd stringLiteralData)
    // The block the host keeps its state in goes after them, 8-byte aligned, in a module whose host uses it.
    // The static cells of tags with constant payloads after them (see `StaticTags`).
    let staticTagMap, dataEnd =
        StaticTags.layout (stringDataEnd stringLiteralData + facts.StaticClosures.Length * staticClosureBytes) facts.StaticTags
    let hostStateAddress = (dataEnd + 7) &&& ~~~7
    let hostStateEnd = if facts.UsesHostState then hostStateAddress + hostStateSize else dataEnd
    // The table of powers of five that reading a float uses goes after it, 8-byte aligned (see `PowersOfFive`).
    let powersOfFiveAddress = (hostStateEnd + 7) &&& ~~~7
    let staticEnd = if facts.UsesPowersOfFive then powersOfFiveAddress + PowersOfFive.bytes else hostStateEnd
    // The coverage block, a byte for each point, after them (see `CoverageMarks`).
    let coverageAddress, staticEnd = staticEnd, staticEnd + facts.CoveragePoints
    // The constant items of array literals after it, each 8-byte aligned (see `ArrayData`).
    let arrayDataOffsets, arrayDataSegments, staticEnd = ArrayData.layout staticEnd facts.ArrayData
    // The arrays of constants after them.
    let staticArrays, staticArraySegments, staticEnd = ArrayData.layoutArrays staticEnd facts.StaticArrays
    // The scratch block that writing a float uses goes just below the heap, where the helpers find it (see `FloatText`).
    let heapBase = heapBaseAfter (if facts.UsesFloatText then staticEnd + FloatText.scratchBytes else staticEnd)
    { StringOffsets = stringLiteralMap
      StringData = stringLiteralData
      StaticClosures = staticClosureMap
      HostState = hostStateAddress
      PowersOfFive = powersOfFiveAddress
      Coverage = coverageAddress
      ArrayDataOffsets = arrayDataOffsets
      StaticArrays = staticArrays
      ArrayDataSegments = arrayDataSegments @ staticArraySegments
      StaticTags = staticTagMap
      HeapBase = heapBase
      MemoryDirective = $"  (memory {initialMemoryPages (heapStartOffset heapBase)})" }


/// What a token stands for (see `DataAddresses`): the address in `layout` of the static data it names, or the number
/// `functionTable` or `recordTable` has for what it names, once every function is written.
let internal addressIn (layout: MemoryLayout) (functionTable: FunctionTable) (recordTable: RecordTable) (address: DataAddresses.DataAddress) : int =
    match address with
    | DataAddresses.TableSlot name ->
        match functionTable.Values.TryGetValue name with
        | true, (_, slot, _) -> slot
        | false, _ -> CoreIr.internalError $"no table slot for {name}"
    | DataAddresses.RecordLayout fields ->
        match recordTable.LayoutIds.TryGetValue fields with
        | true, id -> id
        | false, _ -> CoreIr.internalError "a record layout with no number"
    | DataAddresses.StringLiteral value ->
        match layout.StringOffsets |> Map.tryFind value with
        | Some offset -> offset
        | None -> CoreIr.internalError $"missing string literal offset for {value}"
    | DataAddresses.ArrayData data ->
        match layout.ArrayDataOffsets |> Map.tryFind data with
        | Some offset -> offset
        | None -> CoreIr.internalError "missing the data of an array literal"
    | DataAddresses.StaticArray array ->
        match layout.StaticArrays |> Map.tryFind array with
        | Some offset -> offset
        | None -> CoreIr.internalError "missing the data of an array of constants"
    | DataAddresses.StaticClosure name ->
        match layout.StaticClosures |> Map.tryFind name with
        | Some offset -> offset
        | None -> CoreIr.internalError $"missing static closure offset for {name}"
    | DataAddresses.StaticTag tag ->
        match layout.StaticTags |> Map.tryFind tag with
        | Some offset -> offset
        | None -> CoreIr.internalError $"missing the static cell of `#{fst tag}`"
    | DataAddresses.HostState -> layout.HostState

/// The owning entry of each function a closure is over that something can call, which has the table slot after the
/// function's: its copy if it was kept, or the function itself if its closures capture nothing.
let internal calledOwningEntries (all: CoreIr.Function list) =
    let calledTypes = CoreIrClosureEntries.owningCallTypes all
    CoreIrClosureEntries.owningEntries all
    |> Map.filter (fun name owning ->
        owning <> name || all |> List.exists (fun func -> func.Name = name && calledTypes.Contains (CoreIrClosureEntries.signatureOf func)))

/// The parameters and result of each function, which a call converts a value of no known type to and from.
let internal signaturesOf (all: CoreIr.Function list) =
    all
    |> List.map (fun func -> func.Name, (func.Params |> List.map _.Type, func.Result))
    |> Map.ofList

/// The functions that can stop and carry on later (see `TaskLowering`), once it is checked that no function value can
/// (see `CoreIrSplitPoints.checkFunctionValues`). A component's entry is lifted with the callback ABI, so its start
/// function can stop, and is a state machine when it calls one (see `ComponentCallback`); any other start function runs
/// them to the end. The getter of a cached value runs the function that builds it to the end, so it is the function that
/// builds it that can be a state machine.
let internal stateMachines (options: WasmOptions) (cachedNames: Set<string>) (all: CoreIr.Function list) =
    let startCanStop = options.Component = Some CliRun || options.Component = Some HttpHandler
    let machines =
        all
        |> List.map (fun func -> if cachedNames.Contains func.Name then { func with Name = CoreIrCachedValues.buildName func.Name } else func)
        |> CoreIrSplitPoints.stateMachines (if startCanStop then "" else CoreIrLowerInput.startFunctionName)
    CoreIrSplitPoints.checkFunctionValues CoreIrLowerInput.startFunctionName all
    machines

/// What every function of the module is emitted with (see `CoreIrEmit.EmitContext`). It gives functions their slots in
/// `functionTable`, numbers record layouts in `recordTable` and probes in `probes`, and adds the standard library's
/// files the markers name to `libraryFiles`.
let internal emitContext
    (options: WasmOptions)
    (tagIdMap: Map<string, int>)
    (layout: MemoryLayout)
    (functionTable: FunctionTable)
    (recordTable: RecordTable)
    (withOwningEntry: Map<string, string>)
    (signatures: Map<string, CoreIr.IrType list * CoreIr.IrType>)
    (libraryFiles: SortedSet<string>)
    (probes: int ref)
    (ownership: CoreIrCounting.Ownership)
    (machines: Set<string>)
    : CoreIrEmit.EmitContext =
    { TagId =
        fun name ->
            match tagIdMap |> Map.tryFind name with
            | Some id -> id
            | None -> CoreIr.internalError $"missing tag discriminant for `#{name}`"
      StringAddress = DataAddresses.StringLiteral >> DataAddresses.token
      ArrayDataAddress = DataAddresses.ArrayData >> DataAddresses.token
      StaticArrayAddress = DataAddresses.StaticArray >> DataAddresses.token
      StaticTagAddress = DataAddresses.StaticTag >> DataAddresses.token
      StaticClosure =
        fun name arity ->
            functionValueSlot functionTable withOwningEntry name arity |> ignore
            DataAddresses.token (DataAddresses.StaticClosure name)
      RecordLayoutId =
        fun fields ->
            recordLayoutId recordTable fields |> ignore
            DataAddresses.token (DataAddresses.RecordLayout fields)
      FunctionSlot =
        fun name arity ->
            functionValueSlot functionTable withOwningEntry name arity |> ignore
            DataAddresses.token (DataAddresses.TableSlot name)
      IndirectCall = functionTable.IndirectSignatures.Add >> ignore
      Signature = fun name -> signatures |> Map.tryFind name
      HostState = DataAddresses.token DataAddresses.HostState
      CheckMemory = options.CheckMemory
      ShownFile =
        if options.Places then
            // Asked of each place of each function, and again of each a cached emit replays, so each file once. The
            // functions may be written several at once (see `ParallelEmit`): the files they name are a set, whatever
            // order they are added in.
            let shownFiles = System.Collections.Concurrent.ConcurrentDictionary<string, string>()
            Some(fun file ->
                let shown = shownFiles.GetOrAdd(file, fun file -> PackageModules.shownFile options.SourceRoot file)
                if CoreIrEmit.isLibraryFile file then lock libraryFiles (fun () -> libraryFiles.Add shown |> ignore)
                shown)
        else None
      TakesOver = fun name index -> CoreIrCounting.parameterUse ownership name index = Owned
      ProbeId = fun () -> (probes.Value <- probes.Value + 1; probes.Value)
      DbgToRuntime = options.Probes || options.DbgToEmbedder
      StateMachines = machines
      YieldAtEveryWait = options.YieldAtEveryWait
      FrameDrops = options.FrameDrops
      BorrowedIn = CoreIrCounting.borrowedIn ownership
      Tidy = true }

/// What emitting the module's functions has noted so far.
type internal Emission =
    { /// The runtime helpers the module calls.
      UsedHelpers: HashSet<string>
      /// Whether a function emitted reads or writes linear memory in its own code.
      mutable TouchesMemory: bool
      /// The table slot of each state machine's resume entry and the name of its drop entry (see
      /// `WasmOptions.FrameDrops`).
      FrameDrops: ResizeArray<string * string> }

/// Notes in `emission` the helpers `emitted` calls and whether it touches memory.
let private noteHelpers (emission: Emission) (emitted: CoreIrEmit.Emitted) =
    for helper in emitted.Helpers do
        emission.UsedHelpers.Add helper |> ignore
    emission.TouchesMemory <- emission.TouchesMemory || emitted.UsesMemory

/// The indirect type of the resume entry of a state machine that gives a value of type `result` (see `TaskLowering`).
let internal resumeType (context: CoreIrEmit.EmitContext) (result: CoreIr.IrType) =
    let valueType = CoreIrLayout.valueType result
    context.IndirectCall(TaskLowering.resumeTypeOf valueType)
    TaskLowering.resumeTypeName valueType

/// The text of each cached value, the function that builds it and then its getter, by the text of the first, which is
/// the object it was at the build before where the function is unchanged (see `EmitCache`), with the getter's.
let private cachedValueTexts = System.Runtime.CompilerServices.ConditionalWeakTable<string, string * string>()

/// `build`, the text of the function that builds a cached value, then `getter`, its getter's: the text they made
/// before, the same object, where they are the texts they were, so that what is kept with a function's text (see
/// `ModulePieces`) is kept for a cached value too.
let private cachedValueText (build: string) (getter: string) : string =
    match cachedValueTexts.TryGetValue build with
    | true, (before, text) when before = getter -> text
    | _ ->
        let text = build + "\n\n" + getter
        cachedValueTexts.AddOrUpdate(build, (getter, text))
        text

/// The text of a function from the core IR, noting the helpers it calls, whether it touches memory and its frame's drop
/// entry in `emission`. A cached value's is the function that builds it, then its getter under its own name.
let internal renderFunction
    (exportedAs: string -> string)
    (context: CoreIrEmit.EmitContext)
    (emission: Emission)
    (cachedNames: Set<string>)
    (machines: Set<string>)
    (owningEntries: Set<string>)
    (functionContextRequirements: Map<string, ContextMemberKey list>)
    (specialisations: Set<string>)
    (func: CoreIr.Function)
    =
    let note (emitted: CoreIrEmit.Emitted) =
        noteHelpers emission emitted
        emitted.FrameDrop |> Option.iter emission.FrameDrops.Add
        emitted.Text
    if cachedNames.Contains func.Name then
        let build = note (EmitCache.emitFunction context { func with Name = CoreIrCachedValues.buildName func.Name } None)
        let resumes = if machines.Contains (CoreIrCachedValues.buildName func.Name) then Some (resumeType context func.Result) else None
        cachedValueText build (CoreIrCachedValues.getter context.ShownFile func (exportNameOf exportedAs functionContextRequirements specialisations func) resumes)
    // An owning entry is a copy of a function, never exported as well.
    elif owningEntries.Contains func.Name then note (EmitCache.emitFunction context func None)
    else note (emitFromCoreIr exportedAs functionContextRequirements context specialisations func)

/// The start function, and how the module runs it: the start directive or the component entry that runs it, or, for an
/// entry lifted with the callback ABI whose start function can stop, the entry (see `ComponentCallback`).
let internal renderStart
    (options: WasmOptions)
    (context: CoreIrEmit.EmitContext)
    (emission: Emission)
    (facts: CoreIrFacts.ModuleFacts)
    (machines: Set<string>)
    (cachedValues: CoreIr.Function list)
    (startFunction: CoreIr.Function option)
    =
    match startFunction with
    | Some func when machines.Contains func.Name ->
        let emitted = CoreIrEmit.emitFunction context func None
        noteHelpers emission emitted
        let entryKind = options.Component |> Option.defaultValue CliRun
        emitted.Text, "", [ ComponentCallback.startEntry entryKind func.Name (resumeType context func.Result) (CoreIrCachedValues.teardown cachedValues) ]
    | Some func ->
        // A module with probes asks the runtime whether it is probing before anything else runs.
        let before =
            if facts.UsesProbes then [ $"call ${CoreIrEmitImports.probingEnabled}"; $"global.set ${CoreIrEmitImports.probing}" ] else []
        let emitted = CoreIrEmit.emitStart context func before (CoreIrCachedValues.teardown cachedValues)
        noteHelpers emission emitted
        let directive =
            match options.Component with
            | Some entry -> ComponentAbi.entryFunction entry (Some CoreIrLowerInput.startFunctionName)
            | None when options.CheckMemory || options.ExportStart ->
                $"""  (export "{CheckedExports.start}" (func ${CoreIrLowerInput.startFunctionName}))"""
            | None -> $"  (start ${CoreIrLowerInput.startFunctionName})"
        emitted.Text, directive, []
    | None -> "", (options.Component |> Option.map (fun entry -> ComponentAbi.entryFunction entry None) |> Option.defaultValue ""), []

/// The runtime's part of the state machines (see `TaskLowering`) and the scheduler (see `WasmScheduler`), which a module
/// that starts tasks, or runs a state machine to the end, has; the helpers they call are added to `emission`.
let internal renderTasks (options: WasmOptions) (context: CoreIrEmit.EmitContext) (emission: Emission) (machines: Set<string>) =
    let usedHelpers = emission.UsedHelpers
    if machines.IsEmpty && not (usedHelpers |> Seq.exists WasmScheduler.intrinsics.Contains) then ""
    else
        let yielding =
            if options.YieldAtEveryWait then
                usedHelpers.Add Helpers.alloc |> ignore
                usedHelpers.Add Helpers.free |> ignore
                TaskLowering.yieldHelpers (context.FunctionSlot TaskLowering.Names.yieldResume 1)
            else []
        // The runtime's part of resuming handlers (see `WasmHandlers`), in a module that calls it, whose frames it drops.
        let handlers, handlerDrops =
            if usedHelpers |> Seq.exists WasmHandlers.intrinsics.Contains then
                for helper in WasmHandlers.dependencies do
                    usedHelpers.Add helper |> ignore
                context.IndirectCall([ "i32"; "i64" ], "i32")
                let handleResume = context.FunctionSlot WasmHandlers.Names.handleResume 1
                let handlerResume = context.FunctionSlot WasmHandlers.Names.handlerResume 1
                WasmHandlers.helpers
                    handleResume
                    handlerResume
                    (context.FunctionSlot WasmHandlers.Names.captureResume 1)
                    (context.FunctionSlot WasmHandlers.Names.continuationDrop 1)
                    (TaskLowering.resumeTypeName "i32")
                    (indirectTypeName [ "i32"; "i32" ] "i32")
                    (indirectTypeName [ "i32"; "i64" ] "i32"),
                WasmHandlers.frameDrops handleResume handlerResume
            else [], []
        let dropping =
            if context.FrameDrops then
                usedHelpers.Add Helpers.free |> ignore
                [ TaskLowering.frameDrop (List.ofSeq emission.FrameDrops @ handlerDrops) ]
            else []
        for helper in WasmScheduler.dependencies do
            usedHelpers.Add helper |> ignore
        context.IndirectCall(TaskLowering.resumeTypeOf "i32")
        // The host's wait is a function value of an `Int32`: its closure and the timeout.
        context.IndirectCall([ "i32"; "i32" ], "i32")
        let scheduler =
            WasmScheduler.helpers
                (context.FunctionSlot WasmScheduler.Names.waitResume 1)
                (context.FunctionSlot WasmScheduler.Names.scopeExitResume 1)
                (context.FunctionSlot WasmScheduler.Names.hostWaitResume 1)
                (context.FunctionSlot WasmScheduler.Names.scopeWaitAnyResume 1)
                (context.FunctionSlot WasmScheduler.Names.cellDrop 1)
                (TaskLowering.resumeTypeName "i32")
                (indirectTypeName [ "i32"; "i32" ] "i32")
        TaskLowering.globals @ yielding @ dropping @ scheduler @ handlers |> String.concat "\n"

/// The functions `loweredModule` was compiled into, and the specialisations of its definitions.
let internal backendReport (loweredModule: LoweredModule) (definitionFunctions: CoreIr.Function list) (startFunction: CoreIr.Function option) =
    { Functions = [ yield! definitionFunctions |> List.map _.Name; yield! startFunction |> Option.map _.Name |> Option.toList ]
      Specialisations =
        loweredModule.Definitions
        |> List.collect (fun (name, _, _) ->
            loweredModule.Lowered.Specialisations |> Map.tryFind name |> Option.defaultValue [] |> List.map (fun (func, _) -> func.Name, sanitizeIdentifier name)) }

/// Whether the module checks memory: the checked allocator and counts call the memory checks, which write to stderr and
/// exit, so the helpers that do are added to `usedHelpers`.
let internal checksMemory (options: WasmOptions) (usedHelpers: HashSet<string>) =
    let checks =
        options.CheckMemory
        && [ Helpers.alloc; Helpers.free; Helpers.retain; Helpers.release ]
           |> List.exists (closeHelpers Set.empty (usedHelpers |> Seq.toList)).Contains
    if checks then
        usedHelpers.Add Helpers.writeStderr |> ignore
        usedHelpers.Add Helpers.procExit |> ignore
    checks

/// The functions a component exports for the program's definitions, which note the helpers they call in `usedHelpers`,
/// and what they are written with (see `ComponentExports`).
let internal componentExports
    (options: WasmOptions)
    (context: CoreIrEmit.EmitContext)
    (usedHelpers: HashSet<string>)
    (exportTargets: Map<string, string>)
    (definitionFunctions: CoreIr.Function list)
    (ownership: CoreIrCounting.Ownership)
    (machines: Set<string>)
    =
    let target (definition: string) : ComponentExports.ExportTarget =
        let name = exportTargets.[definition]
        let func = definitionFunctions |> List.find (fun func -> func.Name = name)
        { Function = name
          Parameters = func.Params |> List.map _.Type
          Result = func.Result
          TakesOver = fun index -> CoreIrCounting.parameterUse ownership name index = Owned
          Resumes = if machines.Contains name then Some (resumeType context func.Result) else None }
    let exportContext: ComponentExports.ExportContext =
        { TagCode = context.TagId >> Wat.tagCode
          RecordLayout = context.RecordLayoutId
          UseHelper = usedHelpers.Add >> ignore }
    ComponentExports.functions exportContext options.ComponentExports target, exportContext

/// The functions a component imports for the program's definitions that the program calls, each with the function a
/// call of it calls, which the module defines (see `ComponentImports`). Outside a component, nothing can call one, so a
/// program that calls one is reported.
let internal componentImports (options: WasmOptions) (typed: TypedModule) (facts: CoreIrFacts.ModuleFacts) =
    let typed = RootProgram.ofModule typed
    let componentImports =
        let all = ComponentInterface.imports typed |> List.map (fun func -> ComponentInterface.externOf func, func)
        all |> List.filter (fun (declared, _) -> facts.Imports |> List.contains declared)
    match options.Component, componentImports with
    | None, (_, func) :: _ ->
        let span =
            typed.Module
            |> List.tryPick (function
                | Kind (Def (ValueDef(_, name, _, value))) when name = func.Export.Definition -> Some value.Span
                | _ -> None)
        let written = typed.WrittenNames |> Map.tryFind func.Export.Definition |> Option.defaultValue func.Export.Definition
        let message =
            $"'{written}' imports '{func.Export.Name}' from {func.Export.Module}, which only a component built from the program can call: `nanyx build` builds one, and `nanyx run` and `nanyx test` can't run it"
        raise (BackendFailure(match span with Some span -> Diagnostics.at DiagnosticCodes.ComponentImportOutsideComponent span message | None -> Diagnostics.general DiagnosticCodes.ComponentImportOutsideComponent message))
    | _ -> ()
    componentImports

/// The WASI functions the runtime imports itself. A foreign function of one of them is the same import (see
/// `CoreIrEmitImports.importName`), so the module declares it once.
let internal runtimeImports (options: WasmOptions) (usedHelperSet: Set<string>) (moduleUsesIoHelpers: bool) (reportsCrashes: bool) =
    [ if moduleUsesIoHelpers then CoreIrEmitImports.wasiFdWrite
      if usedHelperSet.Contains Helpers.procExit || options.Component.IsSome then CoreIrEmitImports.wasiProcExit
      if reportsCrashes then CrashReport.report
      if reportsCrashes && usedHelperSet.Contains Helpers.deferredCrash then CrashReport.deferred
      if reportsCrashes && usedHelperSet.Contains AssertMessages.compared then AssertMessages.comparedImport ]

/// The declarations of the foreign functions the module imports: not those a component imports for the program's
/// definitions, nor those its core module defines itself (see `ComponentAbi.externs`), nor those the runtime imports
/// already. One declared with another type than the compiler or the runtime gives it is reported.
let internal foreignImports
    (options: WasmOptions)
    (facts: CoreIrFacts.ModuleFacts)
    (componentImports: (Extern * ComponentFunction) list)
    (runtimeImports: Extern list)
    =
    let definedExterns = options.Component |> Option.map ComponentAbi.externs |> Option.defaultValue []
    let isComponentImport (declared: Extern) = componentImports |> List.exists (fst >> (=) declared)
    facts.Imports
    |> List.filter (isComponentImport >> not)
    |> List.filter (fun declared ->
        match definedExterns |> List.tryFind (fun defined -> defined.Module = declared.Module && defined.Name = declared.Name) with
        | Some defined when defined = declared -> false
        | Some defined ->
            raise (BackendFailure (Diagnostics.general DiagnosticCodes.ConflictingExterns $"A foreign function imports \"{declared.Name}\" from \"{declared.Module}\" with another type than the compiler defines it with: declare it as `{CoreIrEmitImports.importDeclaration defined |> fun text -> text.Trim()}`"))
        | None -> true)
    |> List.filter (fun declared ->
        match runtimeImports |> List.tryFind (fun runtime -> runtime.Module = declared.Module && runtime.Name = declared.Name) with
        | Some runtime when runtime = declared -> false
        | Some runtime ->
            raise (BackendFailure (Diagnostics.general DiagnosticCodes.ConflictingExterns $"A foreign function imports \"{declared.Name}\" from \"{declared.Module}\" with another type than the runtime's: declare it as `{CoreIrEmitImports.importDeclaration runtime |> fun text -> text.Trim()}`"))
        | None -> true)
    |> List.map CoreIrEmitImports.importDeclaration
    |> String.concat "\n"

/// The runtime helpers the module calls, in the order the runtime emits them, then a component's own functions
/// (`componentFunctions`, after its ABI's), and a checked module's memory checks and exports.
let internal renderHelpers
    (options: WasmOptions)
    (layout: MemoryLayout)
    (usedHelperSet: Set<string>)
    (reportsCrashes: bool)
    (checksMemory: bool)
    (moduleUsesHeap: bool)
    (componentFunctions: string list)
    =
    let heapBase = layout.HeapBase
    let helpers = if options.CheckMemory then checkedRuntimeHelpers heapBase else runtimeHelpers heapBase
    let helpers =
        if reportsCrashes then
            helpers
            |> Map.add Helpers.crashed CrashReport.crashed
            |> Map.add Helpers.deferredCrash CrashReport.deferredCrash
            |> Map.add AssertMessages.compared (WatText.lines (AssertMessages.reportingCompared (CoreIrEmitImports.importName AssertMessages.comparedImport) Helpers.stringLength))
        else helpers
    [ yield!
          helperDependencies
          |> List.map fst
          |> List.filter usedHelperSet.Contains
          |> List.map (fun name -> helpers |> Map.find name)
      match options.Component with
      | Some entry ->
          yield ComponentAbi.functions entry CoreIrEmitImports.importName
          yield! componentFunctions
      | None -> ()
      if checksMemory then
          yield memoryCheckFunctions heapBase (fun message -> layout.StringOffsets |> Map.find message)
          yield memoryCheckExports
      if options.CheckMemory && moduleUsesHeap then
          yield $"""  (export "{CheckedExports.heapPointer}" (global $heap_ptr))""" ]
    |> String.concat "\n"

/// The imports, memory and functions that anything that writes to stderr, or `dbg`, shares, in a module that has any:
/// a component's ABI and the `task.return`s of its exports, or else the runtime's WASI imports; the memory and its
/// export; and `dbg`'s newline byte and functions.
let internal ioPrelude
    (options: WasmOptions)
    (facts: CoreIrFacts.ModuleFacts)
    (layout: MemoryLayout)
    (moduleUsesIoHelpers: bool)
    (runtimeImports: Extern list)
    (exportReturns: string list)
    (componentImports: (Extern * ComponentFunction) list)
    =
    if moduleUsesIoHelpers then
        [ match options.Component with
          | Some entry ->
              ComponentAbi.imports entry
              yield! exportReturns
              if not componentImports.IsEmpty then ComponentImports.declarations componentImports
          | None -> yield! runtimeImports |> List.map CoreIrEmitImports.importDeclaration

          layout.MemoryDirective
          """  (export "memory" (memory 0))"""
          if facts.UsesDbgHelpers then
              $"""  (data (i32.const {dbgStrNewlineOffset}) "\0a")"""
              yield! dbgFunctions ]
        |> String.concat "\n"
    else
        ""

/// The module's static data: its string literals, its static closures, its static tags, the table of powers of five and
/// the items of array literals, where `layout` puts them.
let internal renderStaticData
    (facts: CoreIrFacts.ModuleFacts)
    (layout: MemoryLayout)
    (tagIdMap: Map<string, int>)
    (functionTable: FunctionTable)
    (withOwningEntry: Map<string, string>)
    =
    [ renderDataSegments layout.StringData
      yield!
          facts.StaticClosures
          |> List.map (fun (name, arity) -> staticClosureData layout.StaticClosures.[name] (functionValueSlot functionTable withOwningEntry name arity))
      yield!
          facts.StaticTags
          |> List.map (fun tag -> StaticTags.data (fun name -> Wat.tagCode tagIdMap.[name]) (fun value -> layout.StringOffsets.[value]) layout.StaticTags.[tag] tag)
      if facts.UsesPowersOfFive then
          $"""  (global {PowersOfFive.addressGlobal} i32 (i32.const {layout.PowersOfFive}))"""
          $"""  (data (i32.const {layout.PowersOfFive}) "{escapeWasmData (PowersOfFive.data ())}")"""
      yield! layout.ArrayDataSegments ]
    |> List.filter (fun segment -> segment <> "")
    |> String.concat "\n"

/// The memory's declaration and export, in a module that has static data or anything emitted that touches memory, but no
/// dbg helpers (`ioPrelude` declares the memory then): a function's own code, a helper it calls, a drop function, or an
/// equality, ordering or hash function of a type other than a number, a bool or unit, which reads what it compares (a
/// tag's code among it).
let internal memorySection
    (facts: CoreIrFacts.ModuleFacts)
    (layout: MemoryLayout)
    (functionsTouchMemory: bool)
    (usedHelperSet: Set<string>)
    (support: SupportFunctions)
    (moduleUsesIoHelpers: bool)
    =
    let computedOnValue (ty: CoreIr.IrType) =
        match ty with
        | CoreIr.IrInt
        | CoreIr.IrSized _
        | CoreIr.IrBool
        | CoreIr.IrUnit -> true
        | _ -> false
    // A foreign function deals in addresses in the module's memory, so a module that imports one exports it.
    let functionsUseMemory =
        functionsTouchMemory
        || not facts.Imports.IsEmpty
        || usedHelperSet |> Set.exists touchesMemory
        || support.Drops <> ""
        || support.Compared |> List.exists (computedOnValue >> not)
    let needsMemory =
        (not (List.isEmpty layout.StringData && List.isEmpty facts.StaticClosures && List.isEmpty facts.StaticTags && List.isEmpty facts.StaticArrays) || functionsUseMemory || facts.CoveragePoints > 0)
        && not moduleUsesIoHelpers
    if needsMemory then
        layout.MemoryDirective + "\n" + """  (export "memory" (memory 0))"""
    else
        ""

/// What a module with probes imports from the runtime; and `dbg`, which a module the runtime runs gives what it prints
/// to (see `EmitContext.DbgToRuntime`).
let internal probeImports (options: WasmOptions) (facts: CoreIrFacts.ModuleFacts) =
    [ if facts.UsesProbes then
          $"""  (import "{CoreIrEmitImports.probeModule}" "enabled" (func ${CoreIrEmitImports.probingEnabled} (result i32)))"""
          $"""  (import "{CoreIrEmitImports.probeModule}" "probe" (func ${CoreIrEmitImports.probeCall} (param i32) (result i32)))"""
          $"""  (import "{CoreIrEmitImports.probeModule}" "local" (func ${CoreIrEmitImports.probeLocal} (param i32 i32)))"""
          $"""  (import "{CoreIrEmitImports.probeModule}" "written" (func ${CoreIrEmitImports.probeWritten}))"""
      if facts.UsesDbgHelpers && (options.Probes || options.DbgToEmbedder) then
          $"""  (import "{CoreIrEmitImports.probeModule}" "dbg" (func ${CoreIrEmitImports.dbgImport} (param i32 i32 i32 i32) (result i32)))"""
      if facts.UsesShownValues && (options.Probes || options.DbgToEmbedder) then
          $"""  (import "{CoreIrEmitImports.probeModule}" "value" (func ${CoreIrEmitImports.valueImport} (param i32 i32 i32 i32) (result i32)))"""
      if facts.UsesEnteredFunctions && (options.Probes || options.DbgToEmbedder) then
          $"""  (import "{CoreIrEmitImports.probeModule}" "entered" (func ${CoreIrEmitImports.enteredImport} (param i32 i32 i32)))""" ]
    |> String.concat "\n"

/// The runtime's globals the module uses: the one a module with probes keeps whether it is probing in, a debug build's
/// printing budget, the return slots and the coverage block's.
let internal runtimeGlobals (facts: CoreIrFacts.ModuleFacts) (layout: MemoryLayout) (usedHelperSet: Set<string>) =
    [ if facts.UsesProbes then $"  (global ${CoreIrEmitImports.probing} (mut i32) (i32.const 0))"
      // What a debug build's printers may still write, no limit but while a probe writes a local (see `CoreIrLowerDbg`).
      if usedHelperSet.Contains Helpers.showSpent then $"  (global ${Helpers.showBudget} (mut i32) (i32.const -1))"
      // The slots second versions of functions leave payloads in (see `CoreIrTagReturns`).
      for width in Helpers.returnSlotWidths do
          if usedHelperSet.Contains(Helpers.returnSlotSet width) || usedHelperSet.Contains(Helpers.returnSlotTake width) then
              $"  (global ${Helpers.returnSlot width} (mut {width}) ({width}.const 0))"
      yield! CoverageMarks.declarations layout.Coverage facts.CoveragePoints ]
    |> String.concat "\n"

/// The pieces of a module's text.
type internal ModuleText =
    { /// What comes before every function, in order: imports must precede every function definition in a WebAssembly
      /// module, so the foreign functions, the probes' imports and the prelude, which imports WASI's functions, come
      /// first, then the memory, the heap, the globals, the runtime helpers and the context prelude.
      Declarations: string list
      StaticData: string
      CachedGlobals: string
      Tasks: string
      /// The text of each of the program's functions, in order.
      Functions: string list
      Support: SupportFunctions
      Start: string
      StartDirective: string
      /// The files of the standard library's that the markers name, as they name them.
      LibraryFiles: SortedSet<string>
      NameMarkers: string list }

/// The module `text` makes, without what nothing references (see `WatUnreferenced`): its pieces in order, each that has
/// anything, or `(module)` when none of its declarations, functions and data has. The functions are left apart from
/// the rest (see `ModulePieces`), which is pruned by what they refer to.
let internal assemble (text: ModuleText) : ModulePieces.Module =
    let allImports =
        text.Declarations
        |> List.filter (fun line -> not (String.IsNullOrWhiteSpace line))
        |> String.concat "\n\n"
    let noFunctions = text.Functions |> List.forall String.IsNullOrWhiteSpace

    if noFunctions && String.IsNullOrWhiteSpace allImports && String.IsNullOrWhiteSpace text.StaticData then
        { Rest = "(module)"; Functions = [] }
    else
        let parts =
            [ if not (String.IsNullOrWhiteSpace allImports) then allImports
              if not (String.IsNullOrWhiteSpace text.StaticData) then text.StaticData
              if not (String.IsNullOrWhiteSpace text.CachedGlobals) then text.CachedGlobals
              if not (String.IsNullOrWhiteSpace text.Tasks) then text.Tasks
              if not noFunctions then ModulePieces.functionsField
              if not (String.IsNullOrWhiteSpace text.Support.Drops) then text.Support.Drops
              if not (String.IsNullOrWhiteSpace text.Support.Equalities) then text.Support.Equalities
              if not (String.IsNullOrWhiteSpace text.Support.Orderings) then text.Support.Orderings
              if not (String.IsNullOrWhiteSpace text.Support.Hashes) then text.Support.Hashes
              if not (String.IsNullOrWhiteSpace text.Support.Arrays) then text.Support.Arrays
              if not (String.IsNullOrWhiteSpace text.Start) then text.Start
              if not (String.IsNullOrWhiteSpace text.StartDirective) then text.StartDirective
              if text.LibraryFiles.Count > 0 then text.LibraryFiles |> Seq.map CoreIrEmit.libraryMarker |> String.concat "\n"
              if not text.NameMarkers.IsEmpty then String.concat "\n" text.NameMarkers ]
        let body = String.concat ModulePieces.separator parts
        let functions = if noFunctions then [] else text.Functions
        { Rest = WatUnreferenced.pruneWith (functions |> Seq.collect WatUnreferenced.referencesIn) $"(module\n{body}\n)"
          Functions = functions }
