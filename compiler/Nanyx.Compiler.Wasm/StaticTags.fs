/// A tag whose payload is a constant, `#some(0)` or `#error("not found")`, is the same cell every time it is made, so it
/// lives in the module's data segment, as a string literal does, with a count of 0 that marks it as never freed: making
/// it is an `i32.const` of its address, and nothing is allocated or counted for it (see `CoreIr.MakeTag`).
module internal Transpiler.Wasm.StaticTags

open System
open Transpiler.Wasm.CoreIr

/// Whether a tag made with `payload` is static: the payload is an int, a wider sized integer or `char`, a string
/// literal or a tag without a payload. A unit payload is not one: such a tag is its code (see `CoreIrUnitPayloads`).
/// Nor is a payload a tag's value packs, a `bool` or a small integer: such a tag is a value (see `CoreIrLayout.packs`).
let isStatic (payload: Atom) =
    let constant =
        match payload with
        | AInt _
        | ASized _
        | ABool _
        | AString _
        | ATag _ -> true
        | AVar _
        | AUnit
        | AStaticClosure _
        | AStaticArray _ -> false
    constant && not (CoreIrLayout.packs (atomType payload))

/// How many bytes the static cell of a tag with `payload` takes: its count, its code and its payload.
let private bytesFor (payload: Atom) = 4 + CoreIrLayout.tagCellSize (atomType payload)

/// Where each of `tags` (a tag's name and its payload) is in the data segment, laid out from `start`, which is 4-byte
/// aligned, one after another, each padded to 4 bytes: the address of each, which is that of its code, past its count;
/// and where they end.
let layout (start: int) (tags: (string * Atom) list) : Map<string * Atom, int> * int =
    let padded (bytes: int) = (bytes + 3) &&& ~~~3
    let placed, ending = tags |> List.mapFold (fun offset tag -> (tag, offset + 4), offset + padded (bytesFor (snd tag))) start
    Map.ofList placed, ending

/// The data segment of the static cell at `address` of the tag `name` with `payload`: a count of 0, the tag's code as
/// `codeOf` gives it, and the payload as a tag's cell stores it (see `CoreIrLayout.storage`), a string as the address
/// `stringAddress` gives it and a tag as its code.
let data (codeOf: string -> int) (stringAddress: string -> int) (address: int) (name: string, payload: Atom) =
    let bits =
        match payload with
        | AInt bits
        | ASized(_, bits) -> bits
        | ABool flag -> if flag then 1L else 0L
        | AString value -> int64 (stringAddress value)
        | ATag tag -> int64 (codeOf tag)
        | other -> internalError $"'{other}' laid out as a static tag's payload"
    let little (bytes: byte array) =
        if not BitConverter.IsLittleEndian then Array.Reverse bytes
        bytes
    let payloadBytes = Array.take (CoreIrLayout.size (atomType payload)) (little (BitConverter.GetBytes bits))
    let unpadded = Array.concat [ little (BitConverter.GetBytes 0); little (BitConverter.GetBytes(codeOf name)); payloadBytes ]
    let bytes = Array.append unpadded (Array.zeroCreate ((4 - unpadded.Length % 4) % 4))
    $"""  (data (i32.const {address - 4}) "{DataSegments.escapeWasmData bytes}")"""
