module Transpiler.Wasm.CodeGen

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
open Transpiler.Wasm.Backend
open Transpiler.Wasm.FunctionTable
open Transpiler.Wasm.CodeGenContextParameters
open Transpiler.Wasm.CodeGenLowering

/// A module of just the allocator, exporting `alloc`, `free` and the memory, so that tests can drive it directly. With
/// `CheckMemory`, it is the checked allocator, and exports `retain`, `release` and the counters too; a failed check
/// writes to stderr and exits through WASI.
let allocatorModuleWat (options: WasmOptions) =
    let messageOffsets, messageData = buildStringLiteralMap MemoryChecks.messages
    let heapBase = heapBaseAfter (stringDataEnd messageData)
    let helpers = if options.CheckMemory then checkedRuntimeHelpers heapBase else runtimeHelpers heapBase
    [ yield "(module"
      if options.CheckMemory then
          yield """  (import "wasi_snapshot_preview1" "fd_write" (func $fd_write (param i32 i32 i32 i32) (result i32)))"""
          yield $"""  (import "wasi_snapshot_preview1" "proc_exit" (func ${Helpers.procExit} (param i32)))"""
      yield "  (memory 1)"
      yield """  (export "memory" (memory 0))"""
      yield $"  (global $heap_ptr (mut i32) (i32.const {heapStartOffset heapBase}))"
      yield helpers |> Map.find Helpers.alloc
      yield helpers |> Map.find Helpers.free
      yield $"""  (export "alloc" (func ${Helpers.alloc}))"""
      yield $"""  (export "free" (func ${Helpers.free}))"""
      if options.CheckMemory then
          yield renderDataSegments messageData
          yield memoryCheckFunctions heapBase (fun message -> messageOffsets |> Map.find message)
          for name in [ Helpers.retain; Helpers.release; Helpers.stringLength; Helpers.writeStderr ] do
              yield helpers |> Map.find name
          yield $"""  (export "retain" (func ${Helpers.retain}))"""
          yield $"""  (export "release" (func ${Helpers.release}))"""
          yield memoryCheckExports
      yield ")" ]
    |> String.concat "\n"

/// The functions of `files` that `typed`, built with them as `WasmOptions.ShowValuesIn`, reports entering (see
/// `ShownValues`): every one it could, for a tool to tell those it entered from those it didn't.
let shownFunctions (files: string list) (typed: TypedModule) : ShownValues.ShownFunction list =
    ShownValues.functionsIn (Set.ofList files) (allExprTypesOf typed) (snd (foreignFunctions typed))

/// Where each coverage point of `files` that `typed`, built with them as `WasmOptions.CoverageIn`, records is written, by
/// its number, then those of the functions of `parsed`, the files as written, that the build left out (see `Coverage`).
let coveragePoints (files: string list) (typed: TypedModule) (parsed: Parser.Program.Module list) : Parser.Program.SourceSpan list =
    let files = Set.ofList files
    let built = snd (foreignFunctions typed)
    Coverage.pointsIn files (allExprTypesOf typed) built |> Coverage.withSource files built parsed

/// The module's functions inlined, cut down to what the program can run, and reference counted, with the names of the
/// owning entries kept (see `CoreIrClosureEntries`).
let private optimised (options: WasmOptions) (cachedNames: Set<string>) (exported: string list) (definitionFunctions: CoreIr.Function list) (startFunction: CoreIr.Function option) =
    // Inlining, over the whole module at once, since a function is inlined as it is once calls are inlined into it.
    let definitionFunctions, startFunction =
        if options.Inline then
            let inlined = CoreIrInline.inlineCalls (startFunction |> Option.map _.Name) exported cachedNames (definitionFunctions @ Option.toList startFunction)
            List.take definitionFunctions.Length inlined, startFunction |> Option.map (fun _ -> List.last inlined)
        else definitionFunctions, startFunction

    // A second version of each function that gives a tag with a payload, for the calls that take it apart at once (see
    // `CoreIrTagReturns`), but not of a function that can stop, nor of a cached value's.
    let definitionFunctions, startFunction =
        if options.Inline then
            let machines = CoreIrSplitPoints.stateMachines CoreIrLowerInput.startFunctionName (definitionFunctions @ Option.toList startFunction)
            CoreIrTagReturns.split (machines + cachedNames) definitionFunctions startFunction
        else definitionFunctions, startFunction

    // Only what the program can run (see `CoreIrReach`): a function inlined wherever it is called is not reached.
    let startFunction = startFunction |> Option.map CoreIrReach.withoutUnreadClosures
    let definitionFunctions =
        definitionFunctions |> List.map CoreIrReach.withoutUnreadClosures |> CoreIrReach.reachedFrom startFunction exported

    // The regions of blocks that nothing can put an object on (see `CoreIrUnusedRegions`).
    let definitionFunctions, startFunction =
        let all = CoreIrUnusedRegions.withoutUnused (definitionFunctions @ Option.toList startFunction)
        List.take definitionFunctions.Length all, startFunction |> Option.map (fun _ -> List.last all)

    // Reference counting, inserted over the whole module at once, since which parameters a function owns depends on
    // the functions it calls; then drop specialisation and reuse. Each function a closure is over gets its owning entry
    // first, and keeps it only if something can call it (see `CoreIrClosureEntries`).
    let closureTargets = CoreIrClosureEntries.targets (definitionFunctions @ Option.toList startFunction)
    let owningEntries = closureTargets |> Set.map CoreIrClosureEntries.owningName
    // How each function uses its parameters, which a probe reads too (see `CoreIrEmit.EmitContext.TakesOver`).
    let definitions =
        CoreIrClosureEntries.withOwningEntries closureTargets (CoreIrClosureEntries.memberCounts (definitionFunctions @ Option.toList startFunction)) definitionFunctions
    // A record built from the fields of one that dies there takes the one apart, to reuse its block (#2209).
    let all = CoreIrReuseFields.rewrite (definitions @ Option.toList startFunction)
    let ownership = CoreIrCounting.inferOwnership all
    let counted = CoreIrCounting.insert ownership all |> CoreIrReuse.insert
    let start = startFunction |> Option.map (fun _ -> List.last counted)
    let definitionFunctions = CoreIrClosureEntries.withoutUncalled owningEntries (Option.toList start) (List.take definitions.Length counted)
    definitionFunctions, start, owningEntries, ownership

/// The functions the module's own functions need beside the runtime's, as WebAssembly text.
type private SupportFunctions =
    { Drops: string
      Equalities: string
      Orderings: string
      Hashes: string
      Arrays: string
      /// The types an equality, ordering or hash function is made for.
      Compared: CoreIr.IrType list }

/// The support functions `functions` need, with the runtime helpers they call added to `usedHelpers`.
let private supportFunctions
    (functions: CoreIr.Function list)
    (tagIdMap: Map<string, int>)
    (functionTable: FunctionTable)
    (usedHelpers: System.Collections.Generic.HashSet<string>)
    : SupportFunctions =
    // A drop and a dup function for each type on the heap the functions above use, a function for what each of their
    // closures captures, `++` for each list of elements on the heap, and a promote function for each type a value of is
    // stored where it may outlive its `memory` block. A tag no function names has no cells to drop.
    let drops, promoted = CoreIrDrop.collect functions, CoreIrPromotion.collect functions
    let renderedDrops = CoreIrDrop.render (fun name -> tagIdMap |> Map.tryFind name) drops @ CoreIrPromotion.render (fun name -> tagIdMap |> Map.tryFind name) promoted |> String.concat "\n\n"
    for helper in CoreIrDrop.helpersUsed drops @ CoreIrPromotion.helpersUsed promoted do
        usedHelpers.Add helper |> ignore
    if drops.Types |> List.exists (function CoreIr.IrFunction _ | CoreIr.IrBox -> true | _ -> false) then
        functionTable.IndirectSignatures.Add([ "i32" ], "i32") |> ignore

    // An equality function for each record, list and union of tags `==` compares, and for each of their parts that
    // needs one.
    let equalityTypes = CoreIrEquality.collect functions
    let renderedEqualities = CoreIrEquality.render (fun name -> tagIdMap |> Map.tryFind name) equalityTypes |> String.concat "\n\n"
    for helper in CoreIrEquality.helpersUsed equalityTypes do
        usedHelpers.Add helper |> ignore

    // An ordering function for each type the ordering intrinsic or an operator orders, and for each of its parts.
    let orderingTypes = CoreIrOrdering.collect functions
    let renderedOrderings = CoreIrOrdering.render (fun name -> tagIdMap |> Map.tryFind name) orderingTypes |> String.concat "\n\n"
    for helper in CoreIrOrdering.helpersUsed orderingTypes do
        usedHelpers.Add helper |> ignore

    // A hash function for each type the hash intrinsic hashes, and for each of its parts.
    let hashingTypes = CoreIrHashing.collect functions
    let renderedHashes = CoreIrHashing.render (fun name -> tagIdMap |> Map.tryFind name) hashingTypes |> String.concat "\n\n"
    for helper in CoreIrHashing.helpersUsed hashingTypes do
        usedHelpers.Add helper |> ignore

    // A function that makes an array from a list, and one that makes a list from an array, for each type of element.
    let arrayElements = CoreIrArrays.collect functions
    let renderedArrays = CoreIrArrays.render arrayElements |> String.concat "\n\n"
    for helper in CoreIrArrays.helpersUsed arrayElements do
        usedHelpers.Add helper |> ignore
    { Drops = renderedDrops
      Equalities = renderedEqualities
      Orderings = renderedOrderings
      Hashes = renderedHashes
      Arrays = renderedArrays
      Compared = equalityTypes @ orderingTypes @ hashingTypes }

/// `typed` as WebAssembly text compiled with `options`, and the functions it was compiled into.
/// The module lowered to the core IR, before it is optimised: its definitions, the functions they lowered to, the start
/// function, the top-level values built once, and the functions a component exports.
type private Prepared =
    { Lowered: LoweredModule
      DefinitionFunctions: CoreIr.Function list
      StartFunction: CoreIr.Function option
      CachedNames: Set<string>
      ExportTargets: Map<string, string> }

let private prepared (options: WasmOptions) (typed: TypedModule) : Prepared =
    let loweredModule = lowerTypedModule options typed
    let defs = loweredModule.Definitions
    let lowered = loweredModule.Lowered

    // Each definition that is not generic, followed by the specialisations of it: a generic definition has only those.
    // Then the adapters between function types that require different contexts (see `coerce` in `CoreIrLowerMembers.fs`).
    let definitionFunctions =
        let definitionNames = defs |> List.map (fun (name, _, _) -> name) |> Set.ofList
        [ yield!
              defs
              |> List.collect (fun (name, _, _) ->
                  [ yield! lowered.Roots |> Map.tryFind name |> Option.map fst |> Option.toList
                    yield! lowered.Specialisations |> Map.tryFind name |> Option.defaultValue [] |> List.map fst ])
          yield!
              lowered.Roots
              |> Map.filter (fun name _ -> not (definitionNames.Contains name) && name <> CoreIrLowerInput.startFunctionName)
              |> Map.values
              |> Seq.map fst ]

    let startFunction = lowered.Roots |> Map.tryFind CoreIrLowerInput.startFunctionName |> Option.map fst

    // The top-level values built once, read through a getter (see `CoreIrCachedValues`).
    let cachedNames =
        let values =
            defs
            |> List.choose (fun (name, _, expr) ->
                match expr.Kind with
                | Lambda _ -> None
                | _ -> Some name)
            |> Set.ofList
        definitionFunctions |> List.filter (CoreIrCachedValues.isCached values.Contains) |> List.map _.Name |> Set.ofList

    // The functions of the definitions a component exports, which the program needn't call (see `ComponentExports`).
    let exportTargets =
        options.ComponentExports
        |> List.map (fun (_, func) ->
            match lowered.Roots |> Map.tryFind func.Export.Definition with
            | Some (target, _) -> func.Export.Definition, target.Name
            | None -> CoreIr.internalError $"no function for the component's export '{func.Export.Definition}'")
        |> Map.ofList

    { Lowered = loweredModule
      DefinitionFunctions = definitionFunctions
      StartFunction = startFunction
      CachedNames = cachedNames
      ExportTargets = exportTargets }

let transpileTypedModuleWithOptions (options: WasmOptions) (typed: TypedModule) : string * BackendReport =
    let prepared = prepared options typed
    let defs = prepared.Lowered.Definitions
    let functionContextRequirements = prepared.Lowered.ContextRequirements
    let lowered = prepared.Lowered.Lowered
    let definitionFunctions = prepared.DefinitionFunctions
    let startFunction = prepared.StartFunction
    let cachedNames = prepared.CachedNames
    let exportTargets = prepared.ExportTargets

    let functionTable: FunctionTable =
        { Values = System.Collections.Generic.Dictionary<string, ContextFn>()
          NextSlot = 0
          IndirectSignatures = System.Collections.Generic.HashSet<string list * string>() }

    let recordTable: RecordTable =
        { LayoutIds = System.Collections.Generic.Dictionary<string list, int>() }

    let usedHelpers = System.Collections.Generic.HashSet<string>()

    // The name each function of a definition is written by, where a stack would show another (see `CoreIrEmit.nameMarker`):
    // of those inlining leaves out too, which the places of the code inlined from them name.
    let nameMarkers =
        if options.Places then
            definitionFunctions
            |> List.filter (fun func -> not (func.Name.StartsWith "__"))
            // By the function's name, which a frame has, and by its definition's, which a probe's entry has.
            |> List.collect (fun func ->
                let written = typed.WrittenNames |> Map.tryFind func.Source |> Option.defaultValue func.Source
                [ func.Name; func.Source ] |> List.filter ((<>) written) |> List.map (fun name -> CoreIrEmit.nameMarker name written))
            |> List.distinct
        else []
    let definitionFunctions, startFunction, owningEntries, ownership =
        optimised options cachedNames (exportTargets |> Map.values |> List.ofSeq) definitionFunctions startFunction

    // The tags, strings and dbg forms of exactly the functions emitted below.
    let facts = CoreIrFacts.collect (definitionFunctions @ Option.toList startFunction)
    // With the tags of the types a component's exports take and give, which their functions may never write.
    let exportTags = options.ComponentExports |> List.collect (fun (_, func) -> List.map snd func.Parameters @ Option.toList func.Result) |> List.collect WitType.tags
    let tagIdMap = facts.Tags @ exportTags |> List.distinct |> List.sort |> List.mapi (fun index name -> name, index + 1) |> Map.ofList
    // A checked module lays out what its memory checks write with its own literals.
    let literals =
        if options.CheckMemory then facts.Strings @ (MemoryChecks.messages |> List.except facts.Strings)
        else facts.Strings
    let stringLiteralMap, stringLiteralData = buildStringLiteralMap literals
    // The static closures go after the literals, and the free-list heads and the heap after them, however far they run.
    let staticClosureMap = staticClosureOffsets facts.StaticClosures (stringDataEnd stringLiteralData)
    // The block the host keeps its state in goes after them, 8-byte aligned, in a module whose host uses it.
    let dataEnd = stringDataEnd stringLiteralData + facts.StaticClosures.Length * staticClosureBytes
    let hostStateAddress = (dataEnd + 7) &&& ~~~7
    let hostStateEnd = if facts.UsesHostState then hostStateAddress + hostStateSize else dataEnd
    // The table of powers of five that reading a float uses goes after it, 8-byte aligned (see `PowersOfFive`).
    let powersOfFiveAddress = (hostStateEnd + 7) &&& ~~~7
    let staticEnd = if facts.UsesPowersOfFive then powersOfFiveAddress + PowersOfFive.bytes else hostStateEnd
    // The coverage block, a byte for each point, after them (see `CoverageMarks`).
    let coverageAddress, staticEnd = staticEnd, staticEnd + facts.CoveragePoints
    // The constant items of array literals after it, each 8-byte aligned (see `ArrayData`).
    let arrayDataOffsets, arrayDataSegments, staticEnd = ArrayData.layout staticEnd facts.ArrayData
    // The scratch block that writing a float uses goes just below the heap, where the helpers find it (see `FloatText`).
    let heapBase = heapBaseAfter (if facts.UsesFloatText then staticEnd + FloatText.scratchBytes else staticEnd)
    let memoryDirective = $"  (memory {initialMemoryPages (heapStartOffset heapBase)})"

    // The owning entry of each function a closure is over that something can call, which has the table slot after the
    // function's: its copy if it was kept, or the function itself if its closures capture nothing.
    let withOwningEntry =
        let calledTypes = CoreIrClosureEntries.owningCallTypes (definitionFunctions @ Option.toList startFunction)
        let all = definitionFunctions @ Option.toList startFunction
        CoreIrClosureEntries.owningEntries all
        |> Map.filter (fun name owning ->
            owning <> name || all |> List.exists (fun func -> func.Name = name && calledTypes.Contains (CoreIrClosureEntries.signatureOf func)))

    // The parameters and result of each function, which a call converts a value of no known type to and from.
    let signatures =
        definitionFunctions @ Option.toList startFunction
        |> List.map (fun func -> func.Name, (func.Params |> List.map _.Type, func.Result))
        |> Map.ofList

    // The files of the standard library's that the markers name, as they name them (see `CoreIrEmit.libraryMarker`).
    let libraryFiles = System.Collections.Generic.SortedSet<string>()


    // How many probes the module has numbered (see `EmitContext.ProbeId`).
    let probes = ref 0

    // A component's entry is lifted with the callback ABI, so its start function can stop, and is a state machine when
    // it calls one (see `ComponentCallback`); any other start function runs them to the end.
    let startCanStop = options.Component = Some CliRun || options.Component = Some HttpHandler
    // The functions that can stop and carry on later (see `TaskLowering`). The getter of a cached value runs the
    // function that builds it to the end, so it is the function that builds it that can be a state machine.
    let machines =
        definitionFunctions @ Option.toList startFunction
        |> List.map (fun func -> if cachedNames.Contains func.Name then { func with Name = CoreIrCachedValues.buildName func.Name } else func)
        |> CoreIrSplitPoints.stateMachines (if startCanStop then "" else CoreIrLowerInput.startFunctionName)
    CoreIrSplitPoints.checkFunctionValues CoreIrLowerInput.startFunctionName (definitionFunctions @ Option.toList startFunction)

    let context: CoreIrEmit.EmitContext =
        { TagId =
            fun name ->
                match tagIdMap |> Map.tryFind name with
                | Some id -> id
                | None -> CoreIr.internalError $"missing tag discriminant for `#{name}`"
          StringOffset =
            fun value ->
                match stringLiteralMap |> Map.tryFind value with
                | Some offset -> offset
                | None -> CoreIr.internalError $"missing string literal offset for {value}"
          ArrayDataOffset =
            fun data ->
                match arrayDataOffsets |> Map.tryFind data with
                | Some offset -> offset
                | None -> CoreIr.internalError "missing the data of an array literal"
          StaticClosure =
            fun name arity ->
                functionValueSlot functionTable withOwningEntry name arity |> ignore
                match staticClosureMap |> Map.tryFind name with
                | Some offset -> offset
                | None -> CoreIr.internalError $"missing static closure offset for {name}"
          RecordLayoutId = recordLayoutId recordTable
          FunctionSlot = functionValueSlot functionTable withOwningEntry
          IndirectCall = functionTable.IndirectSignatures.Add >> ignore
          Signature = fun name -> signatures |> Map.tryFind name
          HostState = hostStateAddress
          CheckMemory = options.CheckMemory
          ShownFile =
            if options.Places then
                Some(fun file ->
                    let shown = PackageModules.shownFile options.SourceRoot file
                    if CoreIrEmit.isLibraryFile file then libraryFiles.Add shown |> ignore
                    shown)
            else None
          TakesOver = fun name index -> CoreIrCounting.parameterUse ownership name index = Owned
          ProbeId = fun () -> (probes.Value <- probes.Value + 1; probes.Value)
          DbgToRuntime = options.Probes || options.DbgToEmbedder
          StateMachines = machines
          YieldAtEveryWait = options.YieldAtEveryWait
          FrameDrops = options.FrameDrops
          BorrowedIn = CoreIrCounting.borrowedIn ownership }

    let specialisations = lowered.Specialisations |> Map.values |> Seq.concat |> Seq.map (fun (func, _) -> func.Name) |> Set.ofSeq

    // Whether a function emitted below reads or writes linear memory in its own code.
    let mutable functionsTouchMemory = false

    let cachedValues = definitionFunctions |> List.filter (fun func -> cachedNames.Contains func.Name)

    // The table slot of each state machine's resume entry and the name of its drop entry (see `WasmOptions.FrameDrops`).
    let frameDrops = ResizeArray<int * string>()

    /// The indirect type of the resume entry of a state machine that gives a value of type `result` (see `TaskLowering`).
    let resumeType (result: CoreIr.IrType) =
        let valueType = CoreIrLayout.valueType result
        context.IndirectCall(TaskLowering.resumeTypeOf valueType)
        TaskLowering.resumeTypeName valueType

    /// The text of a function from the core IR, noting the helpers it calls and whether it touches memory. A cached
    /// value's is the function that builds it, then its getter under its own name.
    let fromCoreIr (func: CoreIr.Function) =
        let note (emitted: CoreIrEmit.Emitted) =
            for helper in emitted.Helpers do
                usedHelpers.Add helper |> ignore
            functionsTouchMemory <- functionsTouchMemory || emitted.UsesMemory
            emitted.FrameDrop |> Option.iter frameDrops.Add
            emitted.Text
        if cachedNames.Contains func.Name then
            let build = note (CoreIrEmit.emitFunction context { func with Name = CoreIrCachedValues.buildName func.Name } None)
            let resumes = if machines.Contains (CoreIrCachedValues.buildName func.Name) then Some (resumeType func.Result) else None
            build + "\n\n" + CoreIrCachedValues.getter context.ShownFile func (exportNameOf functionContextRequirements specialisations func) resumes
        // An owning entry is a copy of a function, never exported as well.
        elif owningEntries.Contains func.Name then note (CoreIrEmit.emitFunction context func None)
        else note (emitFromCoreIr functionContextRequirements context specialisations func)

    let renderedFunctions = definitionFunctions |> List.map fromCoreIr |> String.concat "\n\n"

    let renderedCachedGlobals = cachedValues |> List.collect CoreIrCachedValues.globals |> String.concat "\n"

    // The start function, and how the module runs it: the start directive or the component entry that runs it, or,
    // for an entry lifted with the callback ABI whose start function can stop, the entry (see `ComponentCallback`).
    let renderedStartFunction, startDirective, startEntries =
        match startFunction with
        | Some func when machines.Contains func.Name ->
            let emitted = CoreIrEmit.emitFunction context func None
            for helper in emitted.Helpers do
                usedHelpers.Add helper |> ignore
            functionsTouchMemory <- functionsTouchMemory || emitted.UsesMemory
            let entryKind = options.Component |> Option.defaultValue CliRun
            emitted.Text, "", [ ComponentCallback.startEntry entryKind func.Name (resumeType func.Result) (CoreIrCachedValues.teardown cachedValues) ]
        | Some func ->
            // A module with probes asks the runtime whether it is probing before anything else runs.
            let before =
                if facts.UsesProbes then [ $"call ${CoreIrEmitImports.probingEnabled}"; $"global.set ${CoreIrEmitImports.probing}" ] else []
            let emitted = CoreIrEmit.emitStart context func before (CoreIrCachedValues.teardown cachedValues)
            for helper in emitted.Helpers do
                usedHelpers.Add helper |> ignore
            functionsTouchMemory <- functionsTouchMemory || emitted.UsesMemory
            let directive =
                match options.Component with
                | Some entry -> ComponentAbi.entryFunction entry (Some CoreIrLowerInput.startFunctionName)
                | None when options.CheckMemory || options.ExportStart ->
                    $"""  (export "{CheckedExports.start}" (func ${CoreIrLowerInput.startFunctionName}))"""
                | None -> $"  (start ${CoreIrLowerInput.startFunctionName})"
            emitted.Text, directive, []
        | None -> "", (options.Component |> Option.map (fun entry -> ComponentAbi.entryFunction entry None) |> Option.defaultValue ""), []

    // The runtime's part of the state machines (see `TaskLowering`).
    // and the scheduler (see `WasmScheduler`), which a module that starts tasks, or runs a state machine to the end, has.
    let renderedTasks =
        if machines.IsEmpty && not (usedHelpers |> Seq.exists WasmScheduler.intrinsics.Contains) then ""
        else
            let yielding =
                if options.YieldAtEveryWait then
                    usedHelpers.Add Helpers.alloc |> ignore
                    usedHelpers.Add Helpers.free |> ignore
                    TaskLowering.yieldHelpers (context.FunctionSlot TaskLowering.Names.yieldResume 1)
                else []
            let dropping =
                if options.FrameDrops then
                    usedHelpers.Add Helpers.free |> ignore
                    [ TaskLowering.frameDrop (List.ofSeq frameDrops) ]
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
            TaskLowering.globals @ yielding @ dropping @ scheduler |> String.concat "\n"

    let support = supportFunctions (definitionFunctions @ Option.toList startFunction) tagIdMap functionTable usedHelpers


    let report =
        { Functions = [ yield! definitionFunctions |> List.map _.Name; yield! startFunction |> Option.map _.Name |> Option.toList ]
          Specialisations =
            defs
            |> List.collect (fun (name, _, _) ->
                lowered.Specialisations |> Map.tryFind name |> Option.defaultValue [] |> List.map (fun (func, _) -> func.Name, sanitizeIdentifier name)) }

    // The checked allocator and counts call the memory checks, which write to stderr and exit.
    let checksMemory =
        options.CheckMemory
        && [ Helpers.alloc; Helpers.free; Helpers.retain; Helpers.release ]
           |> List.exists (closeHelpers Set.empty (usedHelpers |> Seq.toList)).Contains
    if checksMemory then
        usedHelpers.Add Helpers.writeStderr |> ignore
        usedHelpers.Add Helpers.procExit |> ignore
    if options.Component.IsSome then
        for helper in ComponentAbi.reallocHelpers do
            usedHelpers.Add helper |> ignore
    // The functions a component exports for the program's definitions, which note the helpers they call.
    let exportFunctions =
        let target (definition: string) : ComponentExports.ExportTarget =
            let name = exportTargets.[definition]
            let func = definitionFunctions |> List.find (fun func -> func.Name = name)
            { Function = name
              Parameters = func.Params |> List.map _.Type
              Result = func.Result
              TakesOver = fun index -> CoreIrCounting.parameterUse ownership name index = Owned
              Resumes = if machines.Contains name then Some (resumeType func.Result) else None }
        let exportContext: ComponentExports.ExportContext =
            { TagCode = context.TagId >> Wat.tagCode
              RecordLayout = context.RecordLayoutId
              UseHelper = usedHelpers.Add >> ignore }
        ComponentExports.functions exportContext options.ComponentExports target, exportContext
    let (synchronousExports, exportEntries, exportReturns), exportContext = exportFunctions
    // The entries lifted with the callback ABI that can wait, and the scheduler they run (see `ComponentCallback`).
    let callbackFunctions =
        match startEntries @ exportEntries with
        | [] -> ""
        | entries -> ComponentCallback.functions entries (indirectTypeName [ "i32"; "i32" ] "i32")
    // The functions a component imports for the program's definitions that the program calls, each with the function
    // a call of it calls, which the module defines (see `ComponentImports`). Outside a component, nothing can call one.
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
        let message =
            $"'{func.Export.Definition}' imports '{func.Export.Name}' from {func.Export.Module}, which only a component built from the program can call: `nanyx build` builds one, and `nanyx run` and `nanyx test` can't run it"
        raise (BackendFailure(match span with Some span -> Diagnostics.at DiagnosticCodes.ComponentImportOutsideComponent span message | None -> Diagnostics.general DiagnosticCodes.ComponentImportOutsideComponent message))
    | _ -> ()
    let importFunctions = ComponentImports.functions exportContext componentImports
    // A crash reports its message to the runtime that runs the module, which reads its length (see `CrashReport`).
    let reportsCrashes = options.CrashToRuntime && options.Component.IsNone && usedHelpers.Contains Helpers.crashed
    if reportsCrashes then usedHelpers.Add Helpers.stringLength |> ignore
    let usedHelperSet = closeHelpers Set.empty (usedHelpers |> Seq.toList)
    // Ending a region calls what drops each of its objects' contents through the function table (see `WasmRegions`).
    if usedHelperSet.Contains WasmRegions.Names.regionExit then
        functionTable.IndirectSignatures.Add([ "i32" ], "i32") |> ignore
    // Exiting is not a stream, but its WASI import is declared with stderr's.
    let moduleUsesStandardStreams = [ Helpers.writeStderr; Helpers.procExit ] |> List.exists usedHelperSet.Contains
    // Anything that writes to stderr, or `dbg`, shares the WASI import, the memory and the newline byte. A component's
    // core module defines both of the runtime's WASI functions itself, on `wasi:cli`.
    let moduleUsesIoHelpers = facts.UsesDbgHelpers || moduleUsesStandardStreams || options.Component.IsSome
    // The WASI functions the runtime imports itself. A foreign function of one of them is the same import (see
    // `CoreIrEmitImports.importName`), so the module declares it once.
    let runtimeImports =
        [ if moduleUsesIoHelpers then CoreIrEmitImports.wasiFdWrite
          if usedHelperSet.Contains Helpers.procExit || options.Component.IsSome then CoreIrEmitImports.wasiProcExit
          if reportsCrashes then CrashReport.report
          if reportsCrashes && usedHelperSet.Contains Helpers.deferredCrash then CrashReport.deferred
          if reportsCrashes && usedHelperSet.Contains AssertMessages.compared then AssertMessages.comparedImport ]
    // The foreign functions a component's core module defines itself (see `ComponentAbi.externs`).
    let definedExterns = options.Component |> Option.map ComponentAbi.externs |> Option.defaultValue []
    let isComponentImport (declared: Extern) = componentImports |> List.exists (fst >> (=) declared)
    let foreignImports =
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
    // Everything that allocates does it through `$alloc`, and `$free` gives the top of the heap back to it.
    let moduleUsesHeap = usedHelperSet.Contains Helpers.alloc || usedHelperSet.Contains Helpers.free
    let renderedHelpers =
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
              yield synchronousExports
              yield callbackFunctions
              yield importFunctions
          | None -> ()
          if checksMemory then
              yield memoryCheckFunctions heapBase (fun message -> stringLiteralMap |> Map.find message)
              yield memoryCheckExports
          if options.CheckMemory && moduleUsesHeap then
              yield $"""  (export "{CheckedExports.heapPointer}" (global $heap_ptr))""" ]
        |> String.concat "\n"

    let dbgPrelude =
        if moduleUsesIoHelpers then
            [ match options.Component with
              | Some entry ->
                  ComponentAbi.imports entry
                  yield! exportReturns
                  if not componentImports.IsEmpty then ComponentImports.declarations componentImports
              | None -> yield! runtimeImports |> List.map CoreIrEmitImports.importDeclaration

              memoryDirective
              """  (export "memory" (memory 0))"""
              if facts.UsesDbgHelpers then
                  $"""  (data (i32.const {dbgStrNewlineOffset}) "\0a")"""
                  yield! dbgFunctions ]
            |> String.concat "\n"
        else
            ""

    // Every function body has been rendered by now, so the function-value slots are final.
    let contextPrelude = contextPrelude functionTable

    let dataSegments =
        [ renderDataSegments stringLiteralData
          yield!
              facts.StaticClosures
              |> List.map (fun (name, arity) -> staticClosureData staticClosureMap.[name] (functionValueSlot functionTable withOwningEntry name arity))
          if facts.UsesPowersOfFive then
              $"""  (global {PowersOfFive.addressGlobal} i32 (i32.const {powersOfFiveAddress}))"""
              $"""  (data (i32.const {powersOfFiveAddress}) "{escapeWasmData (PowersOfFive.data ())}")"""
          yield! arrayDataSegments ]
        |> List.filter (fun segment -> segment <> "")
        |> String.concat "\n"

    // Add memory if we have static data or anything emitted touches memory, but no dbg helpers (dbgPrelude already
    // includes memory): a function's own code, a helper it calls, a drop function, or an equality, ordering or hash
    // function of a type other than a number, a bool or unit, which reads what it compares (a tag's code among it).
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
        (not (List.isEmpty stringLiteralData && List.isEmpty facts.StaticClosures) || functionsUseMemory || facts.CoveragePoints > 0)
        && not moduleUsesIoHelpers
    let memorySection =
        if needsMemory then
            memoryDirective + "\n" + """  (export "memory" (memory 0))"""
        else
            ""

    // Add heap global if we use heap allocation
    let heapSection =
        if moduleUsesHeap then
            $"  (global $heap_ptr (mut i32) (i32.const {heapStartOffset heapBase}))"
        else
            ""

    // Imports must precede every function definition in a WebAssembly module, so the foreign functions and the prelude,
    // which imports WASI's functions, come first.
    // What a module with probes imports from the runtime, and the global it keeps whether it is probing in; and `dbg`,
    // which a module the runtime runs gives what it prints to (see `EmitContext.DbgToRuntime`).
    let probeImports =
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
    let probeGlobal =
        [ if facts.UsesProbes then $"  (global ${CoreIrEmitImports.probing} (mut i32) (i32.const 0))"
          // What a debug build's printers may still write, no limit but while a probe writes a local (see `CoreIrLowerDbg`).
          if usedHelperSet.Contains Helpers.showSpent then $"  (global ${Helpers.showBudget} (mut i32) (i32.const -1))"
          // The slots second versions of functions leave payloads in (see `CoreIrTagReturns`).
          for width in Helpers.returnSlotWidths do
              if usedHelperSet.Contains(Helpers.returnSlotSet width) || usedHelperSet.Contains(Helpers.returnSlotTake width) then
                  $"  (global ${Helpers.returnSlot width} (mut {width}) ({width}.const 0))"
          yield! CoverageMarks.declarations coverageAddress facts.CoveragePoints ]
        |> String.concat "\n"

    let allImports =
        [ if not (String.IsNullOrWhiteSpace foreignImports) then foreignImports
          if not (String.IsNullOrWhiteSpace probeImports) then probeImports
          if not (String.IsNullOrWhiteSpace dbgPrelude) then dbgPrelude
          if not (String.IsNullOrWhiteSpace memorySection) then memorySection
          if not (String.IsNullOrWhiteSpace heapSection) then heapSection
          if not (String.IsNullOrWhiteSpace probeGlobal) then probeGlobal
          if not (String.IsNullOrWhiteSpace renderedHelpers) then renderedHelpers
          if not (String.IsNullOrWhiteSpace contextPrelude) then contextPrelude ]
        |> List.filter (fun line -> not (String.IsNullOrWhiteSpace line))
        |> String.concat "\n\n"

    if String.IsNullOrWhiteSpace renderedFunctions && String.IsNullOrWhiteSpace allImports && String.IsNullOrWhiteSpace dataSegments then
        "(module)", report
    else
        let parts =
            [ if not (String.IsNullOrWhiteSpace allImports) then allImports
              if not (String.IsNullOrWhiteSpace dataSegments) then dataSegments
              if not (String.IsNullOrWhiteSpace renderedCachedGlobals) then renderedCachedGlobals
              if not (String.IsNullOrWhiteSpace renderedTasks) then renderedTasks
              if not (String.IsNullOrWhiteSpace renderedFunctions) then renderedFunctions
              if not (String.IsNullOrWhiteSpace support.Drops) then support.Drops
              if not (String.IsNullOrWhiteSpace support.Equalities) then support.Equalities
              if not (String.IsNullOrWhiteSpace support.Orderings) then support.Orderings
              if not (String.IsNullOrWhiteSpace support.Hashes) then support.Hashes
              if not (String.IsNullOrWhiteSpace support.Arrays) then support.Arrays
              if not (String.IsNullOrWhiteSpace renderedStartFunction) then renderedStartFunction
              if not (String.IsNullOrWhiteSpace startDirective) then startDirective
              if libraryFiles.Count > 0 then libraryFiles |> Seq.map CoreIrEmit.libraryMarker |> String.concat "\n"
              if not nameMarkers.IsEmpty then String.concat "\n" nameMarkers ]
        let body = String.concat "\n\n" parts
        WatUnreferenced.prune $"(module\n{body}\n)", report

/// `typed` as WebAssembly text, and the functions it was compiled into.
let transpileTypedModuleWithReport (typed: TypedModule) : string * BackendReport =
    transpileTypedModuleWithOptions WasmOptions.Default typed

let transpileTypedModuleToWat (typed: TypedModule) : string =
    transpileTypedModuleWithReport typed |> fst

/// `typed` as WebAssembly text compiled with `options`, with what the backend cannot compile reported as a diagnostic
/// at the place in the source it is written: the innermost expression it is in that has one, or else the definition.
/// It runs on a large stack (see `Nanyx.LargeStack`), as lifting, lowering and emitting recurse once per operand of a
/// chain of operators and once per branch of an `else if` chain.
let tryTranspileTypedModuleWith (options: WasmOptions) (typed: TypedModule) : Result<string, Diagnostic> =
    Nanyx.LargeStack.run <| fun () ->
    try
        Ok (transpileTypedModuleWithOptions options typed |> fst)
    with
    | BackendFailure diagnostic -> Error diagnostic
    | CoreIr.InternalError reason -> Error (internalErrorDiagnostic reason None)
    | ex -> Error (internalErrorDiagnostic ex.Message None)

/// `typed`'s core IR, as text (see `CoreIr.Print`): each function the program runs, after inlining, pruning and
/// reference counting, just before it is emitted. For working on the compiler: `nanyx wasm --ir` in a debug build.
let tryCoreIrWith (options: WasmOptions) (typed: TypedModule) : Result<string, Diagnostic> =
    Nanyx.LargeStack.run <| fun () ->
    try
        let prepared = prepared options typed
        let definitionFunctions, startFunction, _, _ =
            optimised options prepared.CachedNames (prepared.ExportTargets |> Map.values |> List.ofSeq) prepared.DefinitionFunctions prepared.StartFunction
        definitionFunctions @ Option.toList startFunction |> List.map CoreIr.Print.func |> String.concat "\n\n" |> Ok
    with
    | BackendFailure diagnostic -> Error diagnostic
    | CoreIr.InternalError reason -> Error (internalErrorDiagnostic reason None)
    | ex -> Error (internalErrorDiagnostic ex.Message None)

/// `tryTranspileTypedModuleWith` the default options.
let tryTranspileTypedModuleToWat (typed: TypedModule) : Result<string, Diagnostic> =
    tryTranspileTypedModuleWith WasmOptions.Default typed
