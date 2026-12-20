/// The equality functions of a module: for each type `==` compares values of that is not a number, a bool or unit, one
/// that compares two values of it by their structure. Records and tuples compare field by field, lists element by
/// element, tags by their code and then their payload, strings by their bytes, and floats as IEEE 754 numbers. Every
/// type is concrete, so each function knows how to compare each of its parts. Functions have no equality, and never
/// reach here. An equality function only reads its operands: it borrows them, as every runtime helper does.
module Transpiler.Wasm.CoreIrEquality

open System.Collections.Generic
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.WasmRuntime
open Transpiler.Wasm.Wat
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.WatText

/// The name of the equality function of `ty`.
let equalsName (ty: IrType) = "__nanyx_equals_" + sanitizeIdentifier (IrType.mangle ty)

/// Whether comparing values of `ty` needs an equality function of its own, rather than an instruction or a helper.
let private needsFunction (ty: IrType) =
    match ty with
    | IrRecord _
    | IrList _
    | IrArray _
    | IrTags _
    | IrRecursive _ -> true
    | IrInt
    | IrSized _
    | IrBool
    | IrUnit
    | IrFloat
    | IrF32
    | IrString
    | IrFunction _
    | IrBox
    | IrError
    | IrSelf _
    | IrWord -> false

/// The types of the first operands of the calls to the runtime helper `helper` in `func`, in the order the calls are
/// met, each object once.
let private operandsOf (helper: string) (func: Function) : IrType[] =
    let operands = ResizeArray<IrType>()
    let met = HashSet<IrType>(HashIdentity.Reference)
    // The expression's own call, then the expressions inside it (see `Expr.children`), the last in tail position, so
    // that a chain as long as a function takes no stack to walk.
    let rec expr (e: Expr) =
        match e.Kind with
        | CallRuntime(name, first :: _, _) when name = helper ->
            let ty = atomType first
            if met.Add ty then operands.Add ty
        | _ -> ()
        match Expr.children e with
        | [] -> ()
        | children ->
            for child in List.take (children.Length - 1) children do
                expr child
            expr (List.last children)
    expr func.Body
    operands.ToArray()

/// `operandsOf` each function, kept with the function, by the helper: a build after an edit is given most of its
/// functions as the objects the build before had (see `FunctionMemo`), and reads the bodies of the others alone.
let private operandsKept = System.Collections.Concurrent.ConcurrentDictionary<string, FunctionMemo.Memo<IrType[]>>()

/// The types of the (first) operands of the calls to the runtime helper `helper` in `functions`, and the parts of those types
/// (`parts` gives a type's own), each once, in the order they are first needed, where `needsFunction` holds: the types
/// a module needs a function of its own of, each written by its operands' structure.
let collectFor (helper: string) (needsFunction: IrType -> bool) (parts: IrType -> IrType list) (functions: Function list) : IrType list =
    let types = ResizeArray<IrType>()
    let seen = HashSet<IrType>()

    // The same type is asked of at most places as the same object, which is told without reading the type through.
    let asked = HashSet<IrType>(HashIdentity.Reference)
    let rec add (ty: IrType) =
        if asked.Add ty && needsFunction ty && seen.Add ty then
            types.Add ty
            parts ty |> List.iter add

    // A type a function asks for again changes nothing, so each function's operands, each once, ask as its calls did.
    let operands = operandsKept.GetOrAdd(helper, fun helper -> FunctionMemo.Memo(operandsOf helper))
    for func in functions do
        for ty in operands.Of func do
            add ty
    List.ofSeq types

/// The types whose equality functions the functions of a module call, in the order they are first needed: each type
/// `==` compares at, and the parts of those types that need a function of their own too.
let collect (functions: Function list) : IrType list =
    let parts (ty: IrType) =
        match IrType.unfold ty with
        | IrList element
        | IrArray element -> [ element ]
        | IrRecord fields -> fields |> List.map snd
        | IrTags tags -> tags |> List.choose snd
        | _ -> []
    collectFor Helpers.valueEquals needsFunction parts functions

/// The code that compares the two values `loadA` and `loadB` leave on the stack, as values of type `ty`, and leaves 1
/// when they are equal.
let private compare (ty: IrType) (loadA: string list) (loadB: string list) : string list =
    match ty with
    | IrInt -> loadA @ loadB @ [ "i64.eq" ]
    | IrSized _ -> loadA @ loadB @ [ $"{CoreIrLayout.valueType ty}.eq" ]
    | IrBool
    | IrUnit -> loadA @ loadB @ [ "i32.eq" ]
    | IrFloat -> loadA @ loadB @ [ "f64.eq" ]
    | IrF32 -> loadA @ loadB @ [ "f32.eq" ]
    | IrString -> loadA @ loadB @ [ $"call ${Helpers.stringEquals}" ]
    | IrRecord _
    | IrList _
    | IrArray _
    | IrTags _
    | IrRecursive _ -> loadA @ loadB @ [ $"call ${equalsName ty}" ]
    | IrFunction _
    | IrBox
    | IrError
    | IrSelf _
    | IrWord -> internalError $"an equality of '{IrType.show ty}', which has none"

/// Returns 0 from the function unless the code before it left 1.
let private orReturnFalse = [ "i32.eqz"; "if"; "  i32.const 0"; "  return"; "end" ]


/// The body of the equality function of `ty`, which compares `$a` and `$b` and leaves 1 when they are equal.
let private equalsBody (tagId: string -> int option) (ty: IrType) : string list =
    match IrType.unfold ty with
    | IrRecord fields ->
        [ yield!
              fields
              |> List.mapi (fun slot (_, fieldTy) ->
                  let field var = [ $"local.get ${var}"; CoreIrLayout.load fieldTy (CoreIrLayout.fieldOffset fields slot) ]
                  compare fieldTy (field "a") (field "b") @ orReturnFalse)
              |> List.concat
          "i32.const 1" ]
    | IrArray element ->
        // Of the same length, and element by element. An array the program writes is compared by the `==` derived for
        // it (see `StructuralInstances`): this one only compares those inside the store of a map (see `Maps.storeOf`).
        let size = CoreIrLayout.size element
        let first var = [ $"local.get ${var}"; CoreIrLayout.load element (CoreIrLayout.arrayElementOffset element 0) ]
        let next var = [ $"local.get ${var}"; $"i32.const {size}"; "i32.add"; $"local.set ${var}" ]
        [ "(local $n i32)"
          "local.get $a"
          "i32.load"
          "local.tee $n"
          "local.get $b"
          "i32.load"
          "i32.ne"
          "if"
          "  i32.const 0"
          "  return"
          "end"
          "block $done"
          "  loop $next"
          "    local.get $n"
          "    i32.eqz"
          "    br_if $done"
          yield! compare element (first "a") (first "b") @ orReturnFalse @ next "a" @ next "b" |> indent |> indent
          "    local.get $n"
          "    i32.const 1"
          "    i32.sub"
          "    local.set $n"
          "    br $next"
          "  end"
          "end"
          "i32.const 1" ]
    | IrList element ->
        // Cell by cell along both lists, so that a long list takes no stack. The empty list is 0.
        [ "block $done"
          "  loop $next"
          "    local.get $a"
          "    i32.eqz"
          "    local.get $b"
          "    i32.eqz"
          "    i32.or"
          "    br_if $done"
          yield!
              compare element [ "local.get $a"; CoreIrLayout.load element 0 ] [ "local.get $b"; CoreIrLayout.load element 0 ] @ orReturnFalse
              |> indent
              |> indent
          "    local.get $a"
          $"    i32.load offset={CoreIrLayout.tailOffset element}"
          "    local.set $a"
          "    local.get $b"
          $"    i32.load offset={CoreIrLayout.tailOffset element}"
          "    local.set $b"
          "    br $next"
          "  end"
          "end"
          // One list ran out: they are equal when both did.
          "local.get $a"
          "local.get $b"
          "i32.eq" ]
    | IrTags tags ->
        // A tag without a payload is its code, which is odd; one with a payload is a pointer to a cell that holds its
        // code and then its payload. When either is a code, they are equal only when both are the same code.
        let payloads = tags |> List.choose (fun (name, payload) -> payload |> Option.map (fun payloadTy -> name, payloadTy))
        let comparePayload payloadTy =
            let payload var = [ $"local.get ${var}"; CoreIrLayout.load payloadTy CoreIrLayout.payloadOffset ]
            compare payloadTy (payload "a") (payload "b")
        let payloadsEqual =
            match payloads |> List.map snd |> List.distinct with
            | [] -> [ "i32.const 1" ]
            | [ single ] -> comparePayload single
            | _ ->
                // Each tag's payload by its own type, picked by the code both cells hold.
                [ yield!
                      payloads
                      |> List.choose (fun (name, payloadTy) -> tagId name |> Option.map (fun id -> id, payloadTy))
                      |> List.collect (fun (id, payloadTy) ->
                          [ "local.get $a"
                            "i32.load"
                            $"i32.const {tagCode id}"
                            "i32.eq"
                            "if"
                            yield! comparePayload payloadTy |> List.map (fun line -> "  " + line)
                            "  return"
                            "end" ])
                  "i32.const 1" ]
        [ "local.get $a"
          "local.get $b"
          "i32.or"
          "i32.const 1"
          "i32.and"
          "if"
          "  local.get $a"
          "  local.get $b"
          "  i32.eq"
          "  return"
          "end"
          "local.get $a"
          "i32.load"
          "local.get $b"
          "i32.load"
          "i32.ne"
          "if"
          "  i32.const 0"
          "  return"
          "end"
          yield! payloadsEqual ]
    | _ -> internalError $"an equality function for '{IrType.show ty}', which needs none"

/// The runtime helpers the equality functions of `types` call.
let helpersUsed (types: IrType list) : string list =
    let comparesStrings =
        types
        |> List.exists (IrType.unfold >> function
            | IrRecord fields -> fields |> List.exists (snd >> (=) IrString)
            | IrList element -> element = IrString
            | IrTags tags -> tags |> List.exists (snd >> (=) (Some IrString))
            | _ -> false)
    [ if comparesStrings then Helpers.stringEquals ]

/// The equality functions of `types`, as WebAssembly text. `tagId` gives the number of each tag the module numbers; a
/// tag it does not is never made, so no value of it is compared.
let render (tagId: string -> int option) (types: IrType list) : string list =
    types
    |> List.map (fun ty ->
        [ $"(func ${equalsName ty} (param $a i32) (param $b i32) (result i32)"
          $"  ;; {IrType.show ty}"
          yield! equalsBody tagId ty |> indent
          ")" ]
        |> indent
        |> String.concat "\n")
