/// What code generation (see `CodeGen`) does with the module's functions once they are lowered to the core IR: optimises
/// them, and finds the support functions they need beside the runtime's.
module Transpiler.Wasm.CodeGenCoreIr

open Transpiler.Wasm.Backend
open Transpiler.Wasm.FunctionTable

/// Each function with its tags' unit payloads taken off (see `CoreIrUnitPayloads`), kept with the function: the passes
/// after this one keep what they made of a function by the function itself (see `FunctionMemo`), so one that an edit
/// didn't touch must come out of here as the object it came out as before.
let private withoutUnitPayloads = FunctionMemo.Memo CoreIrUnitPayloads.eraseIn

/// The module's functions inlined, cut down to what the program can run, and reference counted, with the names of the
/// owning entries kept (see `CoreIrClosureEntries`).
let internal optimised (options: WasmOptions) (cachedNames: Set<string>) (exported: string list) (definitionFunctions: CoreIr.Function list) (startFunction: CoreIr.Function option) =
    // Each pass's functions checked, when the IR is (see `CoreIrCheck`).
    let checkedAfter (pass: string) (definitionFunctions: CoreIr.Function list, startFunction: CoreIr.Function option) =
        CoreIrCheck.after pass (definitionFunctions @ Option.toList startFunction) |> ignore
        definitionFunctions, startFunction
    // Each pass is a step of its own in `--timings` (see `Nanyx.Phases.step`).
    let step = Nanyx.Phases.step
    // A tag with a unit payload is its code (see `CoreIrUnitPayloads`).
    let definitionFunctions = step "taking unit payloads off tags" (fun () -> definitionFunctions |> List.map withoutUnitPayloads.Of)
    let startFunction = startFunction |> Option.map withoutUnitPayloads.Of
    let definitionFunctions, startFunction = checkedAfter "lowering" (definitionFunctions, startFunction)
    // A function that puts the result of a call of itself into a new object fills it in a loop instead (see
    // `CoreIrTailCons`): before inlining, which can then inline the function, as it no longer calls itself there. Not an
    // optimisation to turn off with inlining, since the library's walks rely on it to use no stack.
    let definitionFunctions =
        step "filling holes in loops" (fun () -> CoreIrTailCons.rewrite cachedNames CoreIrLowerInput.startFunctionName definitionFunctions startFunction)
    let definitionFunctions, startFunction = checkedAfter "filling holes in loops" (definitionFunctions, startFunction)

    // Inlining, over the whole module at once, since a function is inlined as it is once calls are inlined into it.
    let definitionFunctions, startFunction =
        if options.Inline then
            let inlined =
                step "inlining" (fun () ->
                    CoreIrInline.inlineCalls (not options.Release) (startFunction |> Option.map _.Name) exported cachedNames (definitionFunctions @ Option.toList startFunction))
            checkedAfter "inlining" (List.take definitionFunctions.Length inlined, startFunction |> Option.map (fun _ -> List.last inlined))
        else definitionFunctions, startFunction

    // A second version of each function that gives a tag with a payload, for the calls that take it apart at once (see
    // `CoreIrTagReturns`), but not of a function that can stop, nor of a cached value's.
    let definitionFunctions, startFunction =
        if options.Inline then
            step "splitting tag returns" (fun () ->
                let all = definitionFunctions @ Option.toList startFunction
                let machines = CoreIrSplitPoints.stateMachines CoreIrLowerInput.startFunctionName all
                // A development build gives each function its second version whoever calls it, but for one a closure
                // is over, which is called as every function value is, and whose result may hold a tag its type
                // doesn't name, as an adapter's does.
                let values = if options.Release then Set.empty else CoreIrClosureEntries.targets all
                checkedAfter "splitting tag returns" (CoreIrTagReturns.split (not options.Release) (machines + cachedNames + values) definitionFunctions startFunction))
        else definitionFunctions, startFunction

    // Only what the program can run (see `CoreIrReach`): a function inlined wherever it is called is not reached.
    let startFunction = startFunction |> Option.map CoreIrReach.withoutUnreadClosures
    let definitionFunctions =
        step "finding what the program reaches" (fun () ->
            definitionFunctions |> List.map CoreIrReach.withoutUnreadClosures |> CoreIrReach.reachedFrom startFunction exported)

    // The captured `mut`s and the `MRef`s that nothing outside their function can reach any more (see `CoreIrLocalBoxes`).
    let definitionFunctions, startFunction =
        let all = step "keeping boxes in locals" (fun () -> CoreIrLocalBoxes.inLocals (definitionFunctions @ Option.toList startFunction))
        checkedAfter "keeping boxes in locals" (List.take definitionFunctions.Length all, startFunction |> Option.map (fun _ -> List.last all))

    // The mutable arrays that stay in the `memory` block they are made in, which need no region (see `CoreIrBlockArrays`).
    let definitionFunctions, startFunction =
        let all =
            step "keeping arrays in their blocks" (fun () ->
                let functions = definitionFunctions @ Option.toList startFunction
                CoreIrBlockArrays.inBlocks (CoreIrSplitPoints.stateMachines CoreIrLowerInput.startFunctionName functions) functions)
        checkedAfter "keeping arrays in their blocks" (List.take definitionFunctions.Length all, startFunction |> Option.map (fun _ -> List.last all))

    // The regions of blocks that nothing can put an object on (see `CoreIrUnusedRegions`).
    let definitionFunctions, startFunction =
        let all = step "leaving out unused regions" (fun () -> CoreIrUnusedRegions.withoutUnused (definitionFunctions @ Option.toList startFunction))
        checkedAfter "pruning and regions" (List.take definitionFunctions.Length all, startFunction |> Option.map (fun _ -> List.last all))

    // The overflow checks that can't fail (see `CoreIrIntRanges`). A debug build keeps them, since it is compiled again after
    // every edit and leaving them out makes a program only a little faster.
    let definitionFunctions, startFunction =
        if options.Release then
            step "leaving out overflow checks" (fun () ->
                checkedAfter "leaving out overflow checks" (definitionFunctions |> List.map CoreIrIntRanges.withoutNeedlessChecks, startFunction |> Option.map CoreIrIntRanges.withoutNeedlessChecks))
        else definitionFunctions, startFunction

    // Reference counting, inserted over the whole module at once, since which parameters a release build's function
    // owns depends on the functions it calls and on who calls it; then drop specialisation and reuse. Each function a closure is over gets its owning entry
    // first, and keeps it only if something can call it (see `CoreIrClosureEntries`).
    let closureTargets = step "closures' owning entries" (fun () -> CoreIrClosureEntries.targets (definitionFunctions @ Option.toList startFunction))
    let owningEntries = closureTargets |> Set.map CoreIrClosureEntries.owningName
    // How each function uses its parameters, which a probe reads too (see `CoreIrEmit.EmitContext.TakesOver`).
    let definitions =
        step "closures' owning entries" (fun () ->
            CoreIrClosureEntries.withOwningEntries closureTargets (CoreIrClosureEntries.memberCounts (definitionFunctions @ Option.toList startFunction)) definitionFunctions)
    // A record built from the fields of one that dies there takes the one apart, to reuse its block (#2209).
    let all = step "reusing records' fields" (fun () -> CoreIrReuseFields.rewrite (definitions @ Option.toList startFunction) |> CoreIrCheck.after "reusing fields")
    let ownership = step "working out who owns each parameter" (fun () -> CoreIrCounting.inferOwnership options.Release all)
    let counted =
        step "reference counting" (fun () -> CoreIrCounting.insert ownership all |> CoreIrCheck.after "reference counting")
        |> fun counted -> step "reusing blocks" (fun () -> CoreIrReuse.insert counted |> CoreIrCheck.after "reuse")
    let start = startFunction |> Option.map (fun _ -> List.last counted)
    let definitionFunctions =
        step "closures' owning entries" (fun () -> CoreIrClosureEntries.withoutUncalled owningEntries (Option.toList start) (List.take definitions.Length counted))
    definitionFunctions, start, owningEntries, ownership

/// The functions the module's own functions need beside the runtime's, as WebAssembly text.
type internal SupportFunctions =
    { Drops: string
      Equalities: string
      Orderings: string
      Hashes: string
      Arrays: string
      /// The types an equality, ordering or hash function is made for.
      Compared: CoreIr.IrType list }

/// The support functions `functions` need, with the runtime helpers they call added to `usedHelpers`.
let internal supportFunctions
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
