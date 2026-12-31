/// Where a function's static data is in the module's memory, as the emitter writes it (see `CoreIrEmit`): not the address
/// itself, which moves whenever a string literal before it in the data segment changes, but a token that names the data,
/// which `resolve` turns into its address once the module's layout is known (see `CodeGenModule.memoryLayout`). So a
/// function's text depends only on the function, and a function an edit didn't touch comes out the same text.
module internal Transpiler.Wasm.DataAddresses

open System
open System.Collections.Concurrent
open System.Text
open Transpiler.Wasm.CoreIr

/// A piece of static data a function names by its address, or something of the module's a function names by the
/// number the module gives it once every function is written: a function's slot in the table, or a record layout.
type DataAddress =
    /// A string literal's bytes.
    | StringLiteral of string
    /// The constant items of an array literal of this element type (see `CodeGenModule.ArrayData`).
    | ArrayData of (IrType * Atom list)
    /// The array of these constants, of this element type (see `CoreIr.AStaticArray`).
    | StaticArray of (IrType * Atom list)
    /// The static closure over the function of this name.
    | StaticClosure of string
    /// The static cell of the tag of this name with this constant payload (see `StaticTags`).
    | StaticTag of (string * Atom)
    /// The block the module sets aside for its host (see `WasmRuntime.hostStateSize`).
    | HostState
    /// The slot in the function table of the function of this name (see `FunctionTable.functionValueSlot`).
    | TableSlot of string
    /// The number of the record layout with these fields, in the order they are stored (see
    /// `FunctionTable.recordLayoutId`).
    | RecordLayout of string list

/// What sets a token apart from the text around it: a control character, which no WebAssembly text the emitter writes has.
let private mark = '\u0001'

// Each piece of data's number, the same in every module the process compiles, and the data of each number.
let private numbers = ConcurrentDictionary<DataAddress, int>()
let private named = ResizeArray<DataAddress>()

/// The token that stands for `address`'s address in a function's text, until `resolve` puts the address in its place.
let token (address: DataAddress) : string =
    let number =
        numbers.GetOrAdd(address, fun address ->
            lock named (fun () ->
                named.Add address
                named.Count - 1))
    $"{mark}{number}{mark}"

/// `text` with each token (see `token`) replaced by the address `addressOf` gives the data it names, with the data its
/// tokens name, in order, and the address each was given.
let private resolving (addressOf: DataAddress -> int) (text: string) : DataAddress array * int array * string =
    let first = text.IndexOf mark
    if first < 0 then
        [||], [||], text
    else
        let resolved = StringBuilder(text.Length)
        let data = ResizeArray<DataAddress>()
        let addresses = ResizeArray<int>()
        let mutable start = 0
        let mutable at = first
        while at >= 0 do
            let closing = text.IndexOf(mark, at + 1)
            let number = Int32.Parse(text.AsSpan(at + 1, closing - at - 1))
            let address = lock named (fun () -> named[number])
            let placed = addressOf address
            data.Add address
            addresses.Add placed
            resolved.Append(text, start, at - start).Append(placed) |> ignore
            start <- closing + 1
            at <- text.IndexOf(mark, start)
        data.ToArray(), addresses.ToArray(), resolved.Append(text, start, text.Length - start).ToString()

/// `text` with each token (see `token`) replaced by the address `addressOf` gives the data it names.
let resolve (addressOf: DataAddress -> int) (text: string) : string =
    let _, _, resolved = resolving addressOf text
    resolved

/// What `resolve` made of each text, kept with the text, with the data it names and the addresses they had.
let private resolvedBefore = System.Runtime.CompilerServices.ConditionalWeakTable<string, DataAddress array * int array * string>()

/// `resolve addressOf text`, for a text that may be the object it was at the build before, as an unchanged function's
/// is (see `EmitCache`): where each piece of data it names is at the address it was, the text made then is given, the
/// same object, and nothing is written.
let resolveKept (addressOf: DataAddress -> int) (text: string) : string =
    match resolvedBefore.TryGetValue text with
    | true, (data, addresses, resolved) when Array.forall2 (fun named address -> addressOf named = address) data addresses -> resolved
    | _ ->
        let made = resolving addressOf text
        resolvedBefore.AddOrUpdate(text, made)
        let _, _, resolved = made
        resolved
