/// How a module lays out its static data: the string literals and the static closures in its data segments.
module Transpiler.Wasm.DataSegments

open System
open System.Text
open Transpiler.Wasm.WasmRuntime

let internal escapeWasmData (bytes: byte array) =
    let sb = StringBuilder()
    for b in bytes do
        let c = char b
        if b >= 0x20uy && b <= 0x7Euy && c <> '"' && c <> '\\' then
            sb.Append c |> ignore
        else
            sb.Append(sprintf "\\%02x" b) |> ignore
    sb.ToString()

/// Where each string literal is in the data segment, and the segment's bytes. A literal is laid out as a string on the
/// heap is (see `WasmRuntime.runtimeHelpers`), with a count of 0 so that it is never freed, and padded so that the
/// next one is 4-byte aligned. The heap starts after them (see `stringDataEnd`).
let internal buildStringLiteralMap (literals: string list) =
    let mutable offset = stringDataBaseOffset
    let entries =
        literals
        |> List.map (fun value ->
            let bytes = Encoding.UTF8.GetBytes value
            let countBytes = BitConverter.GetBytes 0
            let lengthBytes = BitConverter.GetBytes bytes.Length
            let unpadded = countBytes.Length + lengthBytes.Length + bytes.Length + 1
            let padding = Array.zeroCreate ((4 - unpadded % 4) % 4)
            let dataBytes = Array.concat [ countBytes; lengthBytes; bytes; [| 0uy |]; padding ]
            let currentOffset = offset
            offset <- offset + dataBytes.Length
            value, currentOffset, dataBytes)
    let map = entries |> List.map (fun (value, baseOffset, _) -> value, baseOffset + Header.withInfo) |> Map.ofList
    map, entries

/// Where the string literals laid out as `entries` (see `buildStringLiteralMap`) end.
let internal stringDataEnd (entries: (string * int * byte array) list) =
    entries |> List.fold (fun dataEnd (_, offset, bytes) -> max dataEnd (offset + bytes.Length)) stringDataBaseOffset

/// How many bytes a static closure (see `CoreIr.AStaticClosure`) takes in the data segment: its header, then its
/// function's table slot.
let internal staticClosureBytes = 8 + CoreIrLayout.closureSize []

/// Where each of `closures` (by its function's name) is in the data segment, laid out from `start`, which is 4-byte
/// aligned.
let internal staticClosureOffsets (closures: (string * int) list) (start: int) =
    closures |> List.mapi (fun index (name, _) -> name, start + index * staticClosureBytes + 8) |> Map.ofList

/// The data segment of the static closure at `offset` over the function in the table slot `slot`. It is laid out as a
/// closure on the heap is (see `CoreIrEmit`'s `MakeClosure`), with a count of 0 so that it is never freed, and an
/// info word of 0, since nothing ever drops it.
let internal staticClosureData (offset: int) (slot: int) =
    let bytes = Array.concat [ BitConverter.GetBytes 0; BitConverter.GetBytes 0; BitConverter.GetBytes slot ]
    $"""  (data (i32.const {offset - 8}) "{escapeWasmData bytes}")"""

/// The data segments that lay out `entries` (see `buildStringLiteralMap`).
let internal renderDataSegments (entries: (string * int * byte array) list) =
    entries
    |> List.map (fun (_, offset, bytes) -> $"""  (data (i32.const {offset}) "{escapeWasmData bytes}")""")
    |> String.concat "\n"
