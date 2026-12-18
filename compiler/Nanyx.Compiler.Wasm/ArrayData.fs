/// The constant items of an array literal, laid out in the module's data segment and copied into the array with one
/// `memory.copy` (#4001, see `CoreIr.WriteArrayData`), rather than each written by code of its own: a table written
/// as a literal costs about its size in data, not many times that in code.
module internal Transpiler.Wasm.ArrayData

open System
open Transpiler.Wasm.CoreIr

/// The fewest constant items next to each other that are copied from data rather than each written.
let fewest = 2

/// Whether `atom` is a constant an array of `element` holds as data: an int, a sized integer or `char`, or a `bool`,
/// of the element's type.
let isData (element: IrType) (atom: Atom) =
    match atom with
    | AInt _
    | ASized _
    | ABool _ -> atomType atom = element
    | _ -> false

/// The bytes of `values`, each as an element of `element` is stored in an array (see `CoreIrLayout.storage`): its low
/// bytes, as many as the element takes, least significant first.
let bytesOf (element: IrType) (values: Atom list) : byte array =
    let width = CoreIrLayout.size element
    values
    |> List.map (fun value ->
        let bits =
            match value with
            | AInt bits
            | ASized(_, bits) -> bits
            | ABool flag -> if flag then 1L else 0L
            | other -> internalError $"'{other}' laid out as an array's data"
        let bytes = BitConverter.GetBytes bits
        if not BitConverter.IsLittleEndian then Array.Reverse bytes
        Array.take width bytes)
    |> Array.concat

/// Where each of `blocks` (an array's element type and its constant items) is in the data segment, laid out from
/// `start` one after another, each 8-byte aligned; the data segments that hold them; and where they end.
let layout (start: int) (blocks: (IrType * Atom list) list) : Map<IrType * Atom list, int> * string list * int =
    let aligned (offset: int) = (offset + 7) &&& ~~~7
    let placed, ending =
        blocks
        |> List.mapFold
            (fun offset (element, values) ->
                let at = aligned offset
                let bytes = bytesOf element values
                ((element, values), at, bytes), at + bytes.Length)
            start
    let offsets = placed |> List.map (fun (key, at, _) -> key, at) |> Map.ofList
    let segments = placed |> List.map (fun (_, at, bytes) -> $"""  (data (i32.const {at}) "{DataSegments.escapeWasmData bytes}")""")
    offsets, segments, ending
