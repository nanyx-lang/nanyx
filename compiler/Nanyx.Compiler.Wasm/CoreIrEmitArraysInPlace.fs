/// The intrinsics the standard library writes an array in place with when nothing else refers to it ("Functional but in
/// place", in `docs/src/content/deep-dives/memory-management.md`), which `CoreIrEmit` writes out where they are used. An
/// array is a block of its length and then its elements (see `CoreIrArrays`), with its count before it.
module internal Transpiler.Wasm.CoreIrEmitArraysInPlace

open NyxCompiler
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.WasmRuntime
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrEmitIntrinsics

/// What the code of these intrinsics needs of the function it is in (see `CoreIrEmit`).
type Tools =
    { /// `code`, which reads or writes linear memory.
      Touching: string -> string
      /// A new local of a value type, named from a prefix.
      FreshLocal: string -> string -> string
      /// A runtime helper's name, which the module then has.
      Helper: string -> string
      /// The code that gives up the value of a type on top of the stack.
      DropValue: IrType -> string }

/// The intrinsics written here.
let intrinsics =
    set [
        Intrinsics.arrayExclusive
        Intrinsics.arraySet
        Intrinsics.arrayTruncate
        Intrinsics.arrayFits
        Intrinsics.arrayTake
        Intrinsics.arrayReplace
        Intrinsics.arrayRetyped ]

let private join (parts: string seq) = parts |> Seq.filter (fun part -> part <> "") |> String.concat "\n    "

/// The address the element of `element`s at an index is at, less its offset in the block (see
/// `CoreIrLayout.arrayElementOffset`), from the code of the array and of the index, an int.
let private elementBase (array: string) (index: string) (element: IrType) =
    join [ array; index; "i32.wrap_i64"; $"i32.const {CoreIrLayout.size element}"; "i32.mul"; "i32.add" ]

/// The code that takes one more reference to the element on the stack, when it is on the heap.
let private dup (element: IrType) = if CoreIrDrop.isHeapType element then $"call ${CoreIrDrop.dupName element}" else ""

/// The array, `array`'s code, if the reference it takes over is the only one, and otherwise a copy of it, each element
/// with a reference of the copy's own, once it has given up that reference. An immortal array's count is 0, so it is
/// copied.
let private exclusive (tools: Tools) (array: string) (ty: IrType) =
    let element = arrayElement ty
    let size = CoreIrLayout.size element
    let first = CoreIrLayout.arrayElementOffset element 0
    let held = tools.FreshLocal "__exclusive" "i32"
    let copy = tools.FreshLocal "__copy" "i32"
    let from = tools.FreshLocal "__from" "i32"
    let into = tools.FreshLocal "__into" "i32"
    let left = tools.FreshLocal "__left" "i32"
    join [
        array
        $"local.tee ${held}"
        $"i32.const {CoreIrLayout.headerSize ty}\n    i32.sub"
        tools.Touching "i32.load"
        "i32.const 1\n    i32.eq"
        "if (result i32)"
        $"local.get ${held}"
        "else"
        $"local.get ${held}\n    i32.load offset={CoreIrLayout.arrayLengthOffset}\n    local.tee ${left}"
        $"i32.const {size}\n    i32.mul\n    i32.const {first}\n    i32.add"
        $"call ${tools.Helper Helpers.newCell}"
        $"local.tee ${copy}"
        $"local.get ${left}\n    i32.store offset={CoreIrLayout.arrayLengthOffset}"
        $"local.get ${held}\n    local.set ${from}"
        $"local.get ${copy}\n    local.set ${into}"
        $"block ${into}_done"
        $"loop ${into}_copy"
        $"local.get ${left}\n    i32.eqz\n    br_if ${into}_done"
        $"local.get ${into}\n    local.get ${from}\n    {CoreIrLayout.load element first}"
        dup element
        CoreIrLayout.store element first
        $"local.get ${into}\n    i32.const {size}\n    i32.add\n    local.set ${into}"
        $"local.get ${from}\n    i32.const {size}\n    i32.add\n    local.set ${from}"
        $"local.get ${left}\n    i32.const 1\n    i32.sub\n    local.set ${left}"
        $"br ${into}_copy"
        "end"
        "end"
        $"local.get ${held}\n    {tools.DropValue ty}"
        $"local.get ${copy}"
        "end" ]

/// The array, `array`'s code, with the elements from the index `length`'s code gives on given up, and that as its
/// length. Its block keeps its size, which the allocator frees it by.
let private truncate (tools: Tools) (array: string) (length: string) (ty: IrType) =
    let element = arrayElement ty
    let size = CoreIrLayout.size element
    let first = CoreIrLayout.arrayElementOffset element 0
    let held = tools.FreshLocal "__truncated" "i32"
    let kept = tools.FreshLocal "__kept" "i32"
    let at = tools.FreshLocal "__at" "i32"
    let ending = tools.FreshLocal "__end" "i32"
    let dropped =
        if CoreIrDrop.isHeapType element then
            [ $"local.get ${held}\n    local.get ${kept}\n    i32.const {size}\n    i32.mul\n    i32.add\n    local.set ${at}"
              $"local.get ${held}\n    local.get ${held}\n    i32.load offset={CoreIrLayout.arrayLengthOffset}\n    i32.const {size}\n    i32.mul\n    i32.add\n    local.set ${ending}"
              $"block ${at}_done"
              $"loop ${at}_drop"
              $"local.get ${at}\n    local.get ${ending}\n    i32.ge_u\n    br_if ${at}_done"
              $"local.get ${at}\n    {CoreIrLayout.load element first}\n    {tools.DropValue element}"
              $"local.get ${at}\n    i32.const {size}\n    i32.add\n    local.set ${at}"
              $"br ${at}_drop"
              "end"
              "end" ]
        else []
    join [
        array
        $"local.set ${held}"
        length
        $"i32.wrap_i64\n    local.set ${kept}"
        yield! dropped
        $"local.get ${held}\n    local.get ${kept}"
        tools.Touching $"i32.store offset={CoreIrLayout.arrayLengthOffset}"
        "i32.const 0" ]

/// The code of the intrinsic `name`, one of `intrinsics`, on `args`, whose code `atoms` gives.
let emit (tools: Tools) (atoms: Atom list -> string) (name: string) (args: Atom list) : string =
    let load (ty: IrType) (offset: int) = tools.Touching (CoreIrLayout.load ty offset)
    let store (ty: IrType) (offset: int) = tools.Touching (CoreIrLayout.store ty offset)
    match args with
    | [ array ] when name = Intrinsics.arrayExclusive -> exclusive tools (atoms [ array ]) (atomType array)
    // An element changed in place gives up the one it held, as a mutable array's does.
    | [ array; index; value ] when name = Intrinsics.arraySet ->
        let element = arrayElement (atomType array)
        let offset = CoreIrLayout.arrayElementOffset element 0
        let slot = tools.FreshLocal "__slot" "i32"
        let held = tools.FreshLocal "__set" (CoreIrLayout.valueType element)
        join [
            elementBase (atoms [ array ]) (atoms [ index ]) element
            $"local.set ${slot}"
            atoms [ value ]
            $"local.set ${held}"
            (if CoreIrDrop.isHeapType element then $"local.get ${slot}\n    {load element offset}\n    {tools.DropValue element}" else "")
            $"local.get ${slot}\n    local.get ${held}\n    {store element offset}"
            "i32.const 0" ]
    | [ array; length ] when name = Intrinsics.arrayTruncate -> truncate tools (atoms [ array ]) (atoms [ length ]) (atomType array)
    // Whether `array.map` can write `f`'s results into the array's slots, each taking the room an element does: known
    // from the types, so neither is read. Whether nothing else refers to the array is `arrayExclusive`'s to say, since
    // it takes over the reference it counts.
    | [ array; f ] when name = Intrinsics.arrayFits ->
        let element = arrayElement (atomType array)
        let result =
            match IrType.unfold (atomType f) with
            | IrFunction(_, result, _, _) -> result
            | other -> internalError $"'{name}' given '{IrType.show other}', which is not a function"
        if CoreIrLayout.size result = CoreIrLayout.size element then "i32.const 1" else "i32.const 0"
    // The element is taken out of its slot with the slot's reference, and `arrayReplace` writes over it.
    | [ array; index ] when name = Intrinsics.arrayTake ->
        let element = arrayElement (atomType array)
        join [ elementBase (atoms [ array ]) (atoms [ index ]) element; load element (CoreIrLayout.arrayElementOffset element 0) ]
    // `array.map` writes over an element only where `arrayFits` holds, so where a value takes other room than an element,
    // the code is never run, though it is compiled for the types `array.map` is used at. Its operands are still written,
    // where each temporary among them is used.
    | [ array; _; value ] when name = Intrinsics.arrayReplace && CoreIrLayout.size (atomType value) <> CoreIrLayout.size (arrayElement (atomType array)) ->
        join [ atoms args; "unreachable" ]
    | [ array; index; value ] when name = Intrinsics.arrayReplace ->
        let element = arrayElement (atomType array)
        let written = atomType value
        let slot = tools.FreshLocal "__slot" "i32"
        let held = tools.FreshLocal "__replaced" (CoreIrLayout.valueType written)
        join [
            elementBase (atoms [ array ]) (atoms [ index ]) element
            $"local.set ${slot}"
            atoms [ value ]
            $"local.set ${held}"
            $"local.get ${slot}\n    local.get ${held}\n    {store written (CoreIrLayout.arrayElementOffset written 0)}"
            "i32.const 0" ]
    // The same block, now holding what `arrayReplace` wrote in each slot.
    | [ array ] when name = Intrinsics.arrayRetyped -> atoms [ array ]
    | _ -> internalError $"the array intrinsic '{name}' with {args.Length} arguments"
