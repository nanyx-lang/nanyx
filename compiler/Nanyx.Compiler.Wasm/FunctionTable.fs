/// The module's function table and the numbering of its record layouts, shared by every function of a module as
/// it is emitted.
module Transpiler.Wasm.FunctionTable

open System
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.Wat

type internal ContextFn = string * int * int

/// The module's function table (`$ctx_table`), as far as functions used as values are concerned: a top-level
/// function referenced without being called, or a lifted lambda, gets a slot here and is called through
/// `call_indirect`. Shared by every function of a module and read when the table is rendered.
type internal FunctionTable =
    { /// Function name -> (WebAssembly name, slot, arity).
      Values: System.Collections.Generic.Dictionary<string, ContextFn>
      /// The next free slot.
      mutable NextSlot: int
      /// The parameters and result of every indirect call made through a local, so a type exists for each (see
      /// `Wat.indirectTypeName`).
      IndirectSignatures: System.Collections.Generic.HashSet<string list * string> }

/// The record layouts the module allocates, each numbered as the functions are emitted. Every record carries its
/// layout's number.
type internal RecordTable =
    { /// Field names in storage order -> the layout's number.
      LayoutIds: System.Collections.Generic.Dictionary<string list, int> }

let private ctxFnName (name: string, _, _) = name
let private ctxFnSlot (_, slot: int, _) = slot
let private ctxFnArity (_, _, arity: int) = arity

/// The function-table slot of a top-level function used as a value, assigning one on first use. A function in
/// `owningEntries` has the owning entry it names in the slot after it (see `CoreIrClosureEntries`).
let internal functionValueSlot (table: FunctionTable) (owningEntries: Map<string, string>) (name: string) (arity: int) : int =
    match table.Values.TryGetValue name with
    | true, ctxFn -> ctxFnSlot ctxFn
    | _ ->
        let slot = table.NextSlot
        table.NextSlot <- slot + 1
        table.Values.[name] <- (sanitizeIdentifier name, slot, arity)
        match owningEntries |> Map.tryFind name with
        | Some owning ->
            table.NextSlot <- slot + 2
            table.Values.[CoreIrClosureEntries.owningName name] <- (sanitizeIdentifier owning, slot + 1, arity)
        | None -> ()
        slot

/// The number of the record layout with `fieldNames` (in storage order), numbering it if it is new.
let internal recordLayoutId (table: RecordTable) (fieldNames: string list) =
    let layouts = table.LayoutIds
    match layouts.TryGetValue fieldNames with
    | true, id -> id
    | _ ->
        let id = layouts.Count + 1
        layouts.[fieldNames] <- id
        id

/// The function table and the types of the indirect calls through it.
let internal contextPrelude (functionTable: FunctionTable) =
    let contextFnList = functionTable.Values.Values |> Seq.toList

    // A type for every indirect call, and one of `i32`s for the arity of each function in the table.
    let contextTypeDefs =
        (contextFnList |> List.map (fun ctxFn -> List.replicate (ctxFnArity ctxFn) "i32", "i32")) @ (functionTable.IndirectSignatures |> Seq.toList)
        |> Set.ofList
        |> Set.toList
        |> List.sortBy (fun (parameters, result) -> parameters.Length, indirectTypeName parameters result)
        |> List.map (fun (parameters, result) ->
            let name = indirectTypeName parameters result
            match parameters with
            | [] -> $"  (type ${name} (func (result {result})))"
            | _ -> $"""  (type ${name} (func (param {String.concat " " parameters}) (result {result})))""")
        |> String.concat "\n"

    // A `call_indirect` needs a table to validate, even in a module that never makes a closure to put in it
    // (a function that only calls the closures it is given).
    let contextTable =
        if contextFnList.IsEmpty && Seq.isEmpty functionTable.IndirectSignatures then
            ""
        else
            $"  (table $ctx_table {contextFnList.Length} funcref)"

    let contextElem =
        if contextFnList.IsEmpty then
            ""
        else
            let ordered = contextFnList |> List.sortBy ctxFnSlot
            let elems = ordered |> List.map (fun ctxFn -> $"${ctxFnName ctxFn}") |> String.concat " "
            $"  (elem (i32.const 0) {elems})"

    [ contextTypeDefs; contextTable; contextElem ]
    |> List.filter (fun line -> not (String.IsNullOrWhiteSpace line))
    |> String.concat "\n"
