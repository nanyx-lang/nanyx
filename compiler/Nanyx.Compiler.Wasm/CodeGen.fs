module Transpiler.Wasm.CodeGen

open System
open NyxCompiler
open Parser.Program
open Transpiler.Wasm.WasmAllocator
open Transpiler.Wasm.WasmRuntime
open Transpiler.Wasm.Wat
open Transpiler.Wasm.DataSegments
open Transpiler.Wasm.Backend
open Transpiler.Wasm.FunctionTable
open Transpiler.Wasm.CodeGenLowering
open Transpiler.Wasm.CodeGenCoreIr
open Transpiler.Wasm.CodeGenModule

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
    let typed = RootProgram.ofModule typed
    ShownValues.functionsIn (Set.ofList files) (allExprTypesOf typed) (snd (foreignFunctions typed))

/// Where each coverage point of `files` that `typed`, built with them as `WasmOptions.CoverageIn`, records is written, by
/// its number, then those of the functions of `parsed`, the files as written, that the build left out (see `Coverage`).
let coveragePoints (files: string list) (typed: TypedModule) (parsed: Parser.Program.Module list) : Parser.Program.SourceSpan list =
    let typed = RootProgram.ofModule typed
    let files = Set.ofList files
    let built = snd (foreignFunctions typed)
    Coverage.pointsIn files (allExprTypesOf typed) built |> Coverage.withSource files built parsed

/// The module lowered to the core IR, before it is optimised: its definitions, the functions they lowered to, the start
/// function, the top-level values built once, and the functions a component exports.
type private Prepared =
    { Lowered: LoweredModule
      DefinitionFunctions: CoreIr.Function list
      StartFunction: CoreIr.Function option
      CachedNames: Set<string>
      ExportTargets: Map<string, string> }

let private prepared (options: WasmOptions) (typed: TypedModule) : Prepared =
    let typed = RootProgram.ofModule typed
    let loweredModule = Nanyx.Phases.step "laying out the module to lower" (fun () -> lowerTypedModule options typed)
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
        let identities = definitionFunctions |> List.filter CoreIrCachedValues.isIdentity |> List.map _.Name |> Set.ofList
        definitionFunctions |> List.filter (CoreIrCachedValues.isCached values.Contains identities.Contains) |> List.map _.Name |> Set.ofList

    // The functions of the definitions a component exports, which the program needn't call (see `ComponentExports`).
    let exportTargets =
        options.ComponentExports
        |> List.map (fun (_, func) ->
            match lowered.Roots |> Map.tryFind (exportedDefinition typed func.Export) with
            | Some (target, _) -> func.Export.Definition, target.Name
            | None -> CoreIr.internalError $"no function for the component's export '{func.Export.Definition}'")
        |> Map.ofList

    { Lowered = loweredModule
      DefinitionFunctions = definitionFunctions
      StartFunction = startFunction
      CachedNames = cachedNames
      ExportTargets = exportTargets }

/// The module's text written whole from its functions, once they are through the passes, in the pieces it is written
/// in (see `ModulePieces`), with what the next build of a process that keeps its builds is given of it (see
/// `KeptTail`).
let private writtenWhole
    (options: WasmOptions)
    (typed: TypedModule)
    (prepared: Prepared)
    (given: KeptTail.Given)
    (definitionFunctions: CoreIr.Function list)
    (startFunction: CoreIr.Function option)
    (ownership: CoreIrCounting.Ownership)
    : KeptTail.Kept =
    // Each stage is a step of its own in `--timings` (see `Nanyx.Phases.step`).
    let step = Nanyx.Phases.step
    let functionContextRequirements = given.ContextRequirements
    let specialisations = given.Specialisations
    let cachedNames = given.CachedNames
    let owningEntries = given.OwningEntries
    let exportTargets = prepared.ExportTargets
    let functionTable: FunctionTable =
        { Values = System.Collections.Generic.Dictionary<string, ContextFn>()
          NextSlot = 0
          IndirectSignatures = System.Collections.Generic.HashSet<string list * string>() }

    let recordTable: RecordTable =
        { LayoutIds = System.Collections.Generic.Dictionary<string list, int>() }

    let emission: Emission =
        { UsedHelpers = System.Collections.Generic.HashSet<string>()
          TouchesMemory = false
          FrameDrops = ResizeArray<string * string>() }
    let usedHelpers = emission.UsedHelpers

    let all = definitionFunctions @ Option.toList startFunction
    // Those inlined away too, whose names the places of their code have, and those made since (see `CoreIrTailCons`).
    let nameMarkers = nameMarkers options typed (prepared.DefinitionFunctions @ (definitionFunctions |> List.filter (fun func -> Nanyx.MadeFunctions.isFilling func.Name)))
    Nanyx.Phases.nextStep "the module's tables, imports and memory"

    // The tags, strings and dbg forms of exactly the functions emitted below.
    let facts = step "the module's tags, strings and layout" (fun () -> CoreIrFacts.collect all)
    let tagIdMap = tagIds options facts
    let layout = memoryLayout options facts
    let withOwningEntry = calledOwningEntries all
    let signatures = signaturesOf all

    // The files of the standard library's that the markers name, as they name them (see `CoreIrEmit.libraryMarker`).
    let libraryFiles = System.Collections.Generic.SortedSet<string>()
    // How many probes the module has numbered (see `EmitContext.ProbeId`).
    let probes = ref 0
    // A continuation dropped before it is resumed drops its frames, so a module with resuming handlers has drop entries.
    let options = if WasmHandlers.calledIn all then { options with FrameDrops = true } else options
    let machines = stateMachines options cachedNames all
    let context =
        emitContext options tagIdMap layout functionTable recordTable withOwningEntry signatures libraryFiles probes ownership machines

    let cachedValues = definitionFunctions |> List.filter (fun func -> cachedNames.Contains func.Name)

    // Where each definition is written, by name, which a broken invariant met emitting a function lowered from it is
    // reported at: the emitter fails only on a bug in the compiler, never on what it can't compile yet.
    let definitionSpans =
        prepared.Lowered.Definitions
        |> List.choose (fun (name, _, expr) -> if Parser.Program.SourceSpan.isNone expr.Span then None else Some(name, expr.Span))
        |> Map.ofList
    let exportedAs = exportedAsOf typed
    let renderWith (context: CoreIrEmit.EmitContext) (emission: Emission) (func: CoreIr.Function) =
        try
            renderFunction exportedAs context emission cachedNames machines owningEntries functionContextRequirements specialisations func
        with CoreIr.InternalError reason ->
            raise (BackendFailure (internalErrorDiagnostic reason (definitionSpans |> Map.tryFind func.Source)))
    let renderInto = renderWith context
    // Each function's text, with what writing it noted counted for the next build (see `KeptTail.Users`).
    let users = KeptTail.noUsers ()
    let renderedFunctions =
        step "writing each function's text" (fun () ->
            // Several at once where they can be. A process that keeps each function's text between builds writes the
            // few an edit changed (see `KeptTail`), and comes here for its first build of a program, and for one an
            // edit changed too much of: each text is then kept as it is written (see `EmitCache`), whichever thread
            // writes it.
            let apart =
                if options.Probes then None
                else ParallelEmit.render context renderWith definitionFunctions
            let texts =
                match apart with
                | Some texts -> texts
                | None ->
                    definitionFunctions
                    |> List.map (fun func ->
                        let noted = KeptTail.noted ()
                        renderInto noted func, noted)
            texts
            |> List.map (fun (text, noted) ->
                KeptTail.using users noted text
                usedHelpers.UnionWith noted.UsedHelpers
                emission.TouchesMemory <- emission.TouchesMemory || noted.TouchesMemory
                emission.FrameDrops.AddRange noted.FrameDrops
                text))
    let renderedCachedGlobals = cachedValues |> List.collect CoreIrCachedValues.globals |> String.concat "\n"
    let renderedStartFunction, startDirective, startEntries = renderStart options context emission facts machines cachedValues startFunction
    let renderedTasks = renderTasks options context emission machines
    let support = step "support functions" (fun () -> supportFunctions all tagIdMap functionTable usedHelpers)
    let report = backendReport prepared.Lowered definitionFunctions startFunction

    let checksMemory = checksMemory options usedHelpers
    if options.Component.IsSome then
        for helper in ComponentAbi.reallocHelpers do
            usedHelpers.Add helper |> ignore
    let (synchronousExports, exportEntries, exportReturns), exportContext =
        componentExports options context usedHelpers exportTargets definitionFunctions ownership machines
    // The entries lifted with the callback ABI that can wait, and the scheduler they run (see `ComponentCallback`).
    let callbackFunctions =
        match startEntries @ exportEntries with
        | [] -> ""
        | entries -> ComponentCallback.functions entries (indirectTypeName [ "i32"; "i32" ] "i32")
    let componentImports = componentImports options typed facts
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
    let runtimeImports = runtimeImports options usedHelperSet moduleUsesIoHelpers reportsCrashes
    let foreignImports = foreignImports options facts componentImports runtimeImports
    // Everything that allocates does it through `$alloc`, and `$free` gives the top of the heap back to it.
    let moduleUsesHeap = usedHelperSet.Contains Helpers.alloc || usedHelperSet.Contains Helpers.free
    let renderedHelpers =
        step "the runtime's helpers" (fun () ->
            renderHelpers options layout usedHelperSet reportsCrashes checksMemory moduleUsesHeap [ synchronousExports; callbackFunctions; importFunctions ])
    let dbgPrelude = ioPrelude options facts layout moduleUsesIoHelpers runtimeImports exportReturns componentImports

    // Every function body has been rendered by now, so the function-value slots are final.
    let contextPrelude = contextPrelude functionTable
    let staticData = step "static data" (fun () -> renderStaticData facts layout tagIdMap functionTable withOwningEntry)
    let memorySection = memorySection facts layout emission.TouchesMemory usedHelperSet support moduleUsesIoHelpers
    // The heap's pointer, in a module that allocates.
    let heapSection =
        if moduleUsesHeap then
            $"  (global $heap_ptr (mut i32) (i32.const {heapStartOffset layout.HeapBase}))"
        else
            ""

    let text =
        { Declarations =
            [ foreignImports
              probeImports options facts
              dbgPrelude
              memorySection
              heapSection
              runtimeGlobals facts layout usedHelperSet
              renderedHelpers
              contextPrelude ]
          StaticData = staticData
          CachedGlobals = renderedCachedGlobals
          Tasks = renderedTasks
          Functions = renderedFunctions
          Support = support
          Start = renderedStartFunction
          StartDirective = startDirective
          LibraryFiles = libraryFiles
          NameMarkers = nameMarkers }
    // Every function's data is laid out by now, so the tokens that stand for its addresses are put in their places.
    let pruned = step "pruning the text" (fun () -> assemble text)
    let placedAt = addressIn layout functionTable recordTable
    let placed: ModulePieces.Module =
        step "placing data addresses" (fun () ->
            { Rest = DataAddresses.resolve placedAt pruned.Rest
              Functions = pruned.Functions |> List.map (DataAddresses.resolveKept placedAt) })
    { Given = given
      Functions = definitionFunctions
      Render = renderInto
      Numbered =
        fun () ->
            [ functionTable.NextSlot
              functionTable.Values.Count
              functionTable.IndirectSignatures.Count
              recordTable.LayoutIds.Count
              libraryFiles.Count
              probes.Value ]
      Rendered = renderedFunctions
      Users = users
      Placed = placedAt
      Pieces = placed
      Report = report }
/// `typed` as WebAssembly text compiled with `options`, in the pieces it is written in (see `ModulePieces`), and the
/// functions it was compiled into.
let private transpiledPieces (options: WasmOptions) (typed: TypedModule) : ModulePieces.Module * BackendReport =
    let typed = RootProgram.ofModule typed
    InlineCache.startBuild ()
    EmitCache.startBuild ()
    // Each stage is a step of its own in `--timings` (see `Nanyx.Phases.step`).
    let step = Nanyx.Phases.step
    let prepared = prepared options typed
    let lowered = prepared.Lowered.Lowered
    // Which tests this build's changes reach, for a test build that is built again and again (see `TestChanges`).
    step "finding the tests a change reaches" (fun () ->
        TestChanges.note options typed (fun name -> lowered.Roots |> Map.tryFind name |> Option.map fst) prepared.DefinitionFunctions prepared.StartFunction)
    let definitionFunctions, startFunction, owningEntries, ownership =
        optimised options prepared.CachedNames (prepared.ExportTargets |> Map.values |> List.ofSeq) prepared.DefinitionFunctions prepared.StartFunction
    let given: KeptTail.Given =
        { Options = options
          Written = (match typed.Root with Some root -> root.Written | None -> Map.empty)
          WrittenNames = typed.WrittenNames
          ContextRequirements = prepared.Lowered.ContextRequirements
          Specialisations = lowered.Specialisations |> Map.values |> Seq.concat |> Seq.map (fun (func, _) -> func.Name) |> Set.ofSeq
          CachedNames = prepared.CachedNames
          OwningEntries = owningEntries
          Lowered = prepared.DefinitionFunctions
          Start = startFunction }
    // A process that keeps its builds writes only the functions an edit changed, where the rest of the module is what
    // the build before wrote (see `KeptTail`). A release build, whose functions' use of their parameters follows from
    // who calls them, a component and a build with probes, which are numbered as they are written, are written whole.
    let keeps = EmitCache.Enabled && not options.Release && not options.Probes && options.Component.IsNone && options.ComponentExports.IsEmpty
    let fast =
        if keeps then
            KeptTail.take ()
            |> Option.bind (fun kept -> step "writing the functions an edit changed" (fun () -> KeptTail.fast kept given definitionFunctions))
        else None
    let written =
        match fast with
        | Some written -> written
        | None -> writtenWhole options typed prepared given definitionFunctions startFunction ownership
    if keeps then KeptTail.keep written
    written.Pieces, written.Report
/// `typed` as WebAssembly text compiled with `options`, and the functions it was compiled into.
let transpileTypedModuleWithOptions (options: WasmOptions) (typed: TypedModule) : string * BackendReport =
    let pieces, report = transpiledPieces options typed
    Nanyx.Phases.step "joining the text" (fun () -> ModulePieces.join pieces), report

/// Keeps each function's lowering, what inlining makes of it and its emitted text from one compile to the next in this
/// process (see `LowerCache`, `InlineCache` and `EmitCache`), and what the last build of each program gave (see
/// `LastBuild`): for a process that compiles the same program again and
/// again, as the compile server and `--watch` do.
let cacheBetweenBuilds () =
    LowerCache.Enabled <- true
    InlineCache.Enabled <- true
    EmitCache.Enabled <- true
    LastBuild.Enabled <- true
    BackendEngine.Enabled <- true

/// `typed` as WebAssembly text, and the functions it was compiled into.
let transpileTypedModuleWithReport (typed: TypedModule) : string * BackendReport =
    let typed = RootProgram.ofModule typed
    transpileTypedModuleWithOptions WasmOptions.Default typed

let transpileTypedModuleToWat (typed: TypedModule) : string =
    let typed = RootProgram.ofModule typed
    transpileTypedModuleWithReport typed |> fst

/// `typed` as WebAssembly text compiled with `options`, with what the backend cannot compile reported as a diagnostic
/// at the place in the source it is written: the innermost expression it is in that has one, or else the definition.
/// It runs on a large stack (see `Nanyx.LargeStack`), as lifting, lowering and emitting recurse once per operand of a
/// chain of operators and once per branch of an `else if` chain. A process that keeps builds gives what it gave before
/// for the same module and options (see `LastBuild`).
let tryTranspileTypedModuleWith (options: WasmOptions) (typed: TypedModule) : Result<string, Diagnostic> =
    let typed = RootProgram.ofModule typed
    Nanyx.Phases.time Nanyx.Phases.Emitting <| fun () ->
    LastBuild.transpiled options typed <| fun () ->
    Nanyx.LargeStack.run <| fun () ->
    try
        Ok (transpileTypedModuleWithOptions options typed |> fst)
    with
    | BackendFailure diagnostic -> Error diagnostic
    | CoreIr.InternalError reason -> Error (internalErrorDiagnostic reason None)
    | ex -> Error (internalErrorDiagnostic ex.Message None)

/// `tryTranspileTypedModuleWith`, giving the text in its pieces and not joined (see `ModulePieces`), for a build that
/// is assembled from them (see `WasmBinary.assembleEditedPieces`). Nothing is kept here: the build keeps what it makes.
let internal tryTranspilePiecesWith (options: WasmOptions) (typed: TypedModule) : Result<ModulePieces.Module, Diagnostic> =
    let typed = RootProgram.ofModule typed
    Nanyx.Phases.time Nanyx.Phases.Emitting <| fun () ->
    Nanyx.LargeStack.run <| fun () ->
    try
        Ok (transpiledPieces options typed |> fst)
    with
    | BackendFailure diagnostic -> Error diagnostic
    | CoreIr.InternalError reason -> Error (internalErrorDiagnostic reason None)
    | ex -> Error (internalErrorDiagnostic ex.Message None)

/// `typed`'s core IR, as text (see `CoreIr.Print`): each function the program runs, after inlining, pruning and
/// reference counting, just before it is emitted. For working on the compiler: `nanyx wasm --ir` in a debug build.
let tryCoreIrWith (options: WasmOptions) (typed: TypedModule) : Result<string, Diagnostic> =
    let typed = RootProgram.ofModule typed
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
    let typed = RootProgram.ofModule typed
    tryTranspileTypedModuleWith WasmOptions.Default typed
