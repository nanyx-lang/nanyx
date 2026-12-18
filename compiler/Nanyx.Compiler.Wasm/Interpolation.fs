/// The code for an interpolated string, which `CoreIrEmit.fs` emits.
///
/// Each `{...}` hole is evaluated exactly once, up front, into a hole local (see `holeLocalName`). A length pass then
/// adds up the string's length from the text and those locals, the string is allocated, and a write pass writes the
/// text and the holes into it. Evaluating a hole in the write pass would be wrong twice over: its side effects would
/// run again, and anything it allocated would land on top of the output buffer.
module internal Transpiler.Wasm.Interpolation

open System.Text
open Parser.Program
open Transpiler.Wasm.WasmRuntime

/// What a tag's payload is, which decides how a hole prints it.
type PayloadKind =
    /// A string, printed in quotes.
    | StringPayload
    | IntPayload
    | BoolPayload

/// What a hole holds, which decides how it is measured and written.
type HoleKind =
    | StringHole
    | IntHole
    /// A `UInt64`, written as an int is but read unsigned, so it never has a sign.
    | UnsignedHole
    | BoolHole
    /// A float, formatted to a string when the hole is evaluated (formatting allocates, which the length and write
    /// passes must not), and from then on a string.
    | FloatHole
    /// A tag: each case the hole's type names, with its code and its payload's kind if it has one. It prints as
    /// `#name`, or `#name(payload)`.
    | TagHole of (string * int * PayloadKind option) list

/// The scratch locals a function that builds interpolated strings declares, besides its hole locals.
let scratchLocals =
    [ "__interp_len"
      "__interp_base"
      "__interp_cursor"
      "__interp_ptr"
      "__interp_copy_len" ]

/// The local the hole `index` of an interpolated string at nesting depth `depth` is evaluated into. A string inside a
/// hole of another is one deeper: its holes are evaluated while the outer string's earlier holes are already held,
/// so they must not share locals (#326). Sibling strings at one depth share them, as they are evaluated in turn.
let holeLocalName (depth: int) (index: int) = $"__interp_hole_{depth}_{index}"

/// The code that writes `bytes` at `$__interp_cursor`, a byte at a time.
let private staticBytes (bytes: byte array) =
    bytes
    |> Array.map (fun b ->
        $"local.get $__interp_cursor\n    i32.const {int b}\n    i32.store8\n    local.get $__interp_cursor\n    i32.const 1\n    i32.add\n    local.set $__interp_cursor")
    |> String.concat "\n    "

/// The code that adds the length of the int `exprCode` leaves to `$__interp_len`: read signed, with a `-` before a
/// negative one, or unsigned (a `UInt64`). The smallest int is its own negation: read unsigned, its magnitude is right.
let private numberLength (signed: bool) exprCode =
    $"{exprCode}\n    i32.const {(if signed then 1 else 0)}\n    call ${Helpers.intTextLength}\n    local.get $__interp_len\n    i32.add\n    local.set $__interp_len"

let intLength exprCode = numberLength true exprCode

/// The code that writes the int `exprCode` leaves at `$__interp_cursor`, read as `numberLength` reads it.
let private numberWrite (signed: bool) exprCode =
    $"local.get $__interp_cursor\n    {exprCode}\n    i32.const {(if signed then 1 else 0)}\n    call ${Helpers.intTextWrite}\n    local.set $__interp_cursor"

let intWrite exprCode = numberWrite true exprCode

let stringCopy exprCode =
    $"{exprCode}\n    local.set $__interp_ptr\n    local.get $__interp_ptr\n    i32.const {Header.infoBefore}\n    i32.sub\n    i32.load\n    local.set $__interp_copy_len\n    local.get $__interp_cursor\n    local.get $__interp_ptr\n    local.get $__interp_copy_len\n    memory.copy\n    local.get $__interp_cursor\n    local.get $__interp_copy_len\n    i32.add\n    local.set $__interp_cursor"

let boolLength exprCode =
    $"{exprCode}\n    if\n      local.get $__interp_len\n      i32.const 4\n      i32.add\n      local.set $__interp_len\n    else\n      local.get $__interp_len\n      i32.const 5\n      i32.add\n      local.set $__interp_len\n    end"

let textLength (text: string) =
    $"local.get $__interp_len\n    i32.const {Encoding.UTF8.GetByteCount text}\n    i32.add\n    local.set $__interp_len"

/// The code that writes `text` at `$__interp_cursor` a byte at a time.
let private bytesWrite (text: string) = staticBytes (Encoding.UTF8.GetBytes text)

/// Whether `textWrite` copies `text` from its string literal, which the module then holds: it does where that takes
/// fewer instructions than writing it a byte at a time.
let copiesText (text: string) = Encoding.UTF8.GetByteCount text > 1

/// The code that writes `text`, a literal part of an interpolated string, at `$__interp_cursor`: copied from its
/// string literal, at `addressOf text`, where `copiesText` says so.
let textWrite (addressOf: string -> string) (text: string) =
    if copiesText text then
        let length = Encoding.UTF8.GetByteCount text
        $"local.get $__interp_cursor\n    i32.const {addressOf text}\n    i32.const {length}\n    memory.copy\n    local.get $__interp_cursor\n    i32.const {length}\n    i32.add\n    local.set $__interp_cursor"
    else bytesWrite text

/// The text of each `bool`, which a hole of one copies from its string literal (see `textWrite`).
let boolTexts = [ "true"; "false" ]

/// The code that writes the `bool` `exprCode` leaves at `$__interp_cursor`, copied from the literal of its text.
let boolWrite (addressOf: string -> string) exprCode =
    $"{exprCode}\n    if\n      {textWrite addressOf boolTexts.[0]}\n    else\n      {textWrite addressOf boolTexts.[1]}\n    end"

/// How a tag hole prints the tag `name` without a payload.
let tagText (name: string) = "#" + name

/// What a tag hole prints before the payload of the tag `name`, and after it.
let tagOpening (name: string) = "#" + name + "("

let tagClosing = ")"

let private stringLength exprCode =
    $"{exprCode}\n    i32.const {Header.infoBefore}\n    i32.sub\n    i32.load\n    local.get $__interp_len\n    i32.add\n    local.set $__interp_len"

let private tagPayloadLength (kind: PayloadKind) payloadCode =
    match kind with
    | StringPayload ->
        let quotes = textLength "\"\""
        $"{quotes}\n    {stringLength payloadCode}"
    | IntPayload -> intLength payloadCode
    | BoolPayload -> boolLength payloadCode

let private tagPayloadWrite (addressOf: string -> string) (kind: PayloadKind) payloadCode =
    match kind with
    | StringPayload ->
        let quote = bytesWrite "\""
        $"{quote}\n    {stringCopy payloadCode}\n    {quote}"
    | IntPayload -> intWrite payloadCode
    | BoolPayload -> boolWrite addressOf payloadCode

/// Each case of a tag hole in turn: the code picks the tag at run time. Calls `Helpers.tagCode`.
let private tagHole (valueCode: string) cases (renderText: string -> string) (renderPayload: PayloadKind -> string -> string) =
    cases
    |> List.map (fun (name, code, payloadKind) ->
        let body =
            match payloadKind with
            | None -> renderText (tagText name)
            | Some kind ->
                // A `bool` is packed above the tag's code (see `CoreIrLayout.packs`); an int and a string are in its cell.
                let payloadCode =
                    match kind with
                    | BoolPayload -> $"{valueCode}\n    i32.const {packedShift}\n    i32.shr_u"
                    | IntPayload -> $"{valueCode}\n    i64.load offset={tagPayloadOffset}"
                    | StringPayload -> $"{valueCode}\n    i32.load offset={tagPayloadOffset}"
                let opening = renderText (tagOpening name)
                let closing = renderText tagClosing
                $"{opening}\n    {renderPayload kind payloadCode}\n    {closing}"
        $"{valueCode}\n    call ${Helpers.tagCode}\n    i32.const {code}\n    i32.eq\n    if\n      {body}\n    end")
    |> String.concat "\n    "

/// Adds the length of the hole `valueCode` reads to `$__interp_len`.
let holeLength (kind: HoleKind) (valueCode: string) =
    match kind with
    | StringHole
    | FloatHole -> stringLength valueCode
    | IntHole -> intLength valueCode
    | UnsignedHole -> numberLength false valueCode
    | TagHole cases -> tagHole valueCode cases textLength tagPayloadLength
    | BoolHole -> boolLength valueCode

/// Writes the hole `valueCode` reads at `$__interp_cursor`, copying the text of a `bool` or a tag's name from its
/// literal, at `addressOf` it (see `textWrite`).
let holeWrite (addressOf: string -> string) (kind: HoleKind) (valueCode: string) =
    match kind with
    | StringHole
    | FloatHole -> stringCopy valueCode
    | IntHole -> intWrite valueCode
    | UnsignedHole -> numberWrite false valueCode
    | TagHole cases -> tagHole valueCode cases (textWrite addressOf) (tagPayloadWrite addressOf)
    | BoolHole -> boolWrite addressOf valueCode

/// The string, once its holes are in their locals: the length pass, the allocation (by `Helpers.stringAlloc`) and the
/// write pass, leaving the string's pointer.
let measureAndWrite (lengthCode: string) (writeCode: string) =
    $"i32.const 0\n    local.set $__interp_len\n    {lengthCode}\n    local.get $__interp_len\n    call ${Helpers.stringAlloc}\n    local.tee $__interp_base\n    local.set $__interp_cursor\n    {writeCode}\n    local.get $__interp_base"

/// What a debug build that names its files from `root` writes when it reaches the hole at `span` that has no known type,
/// because of an error deferred to run time, and the hole did not stop the program itself: the place as a deferred
/// error's (see `PackageModules.placeOf`), then why.
let private unknownValueMessage (verb: string) (root: string option) (span: SourceSpan) =
    $"{NyxCompiler.PackageModules.placeOf root span}error: the value {verb} here has no known type, because of an error deferred from compile time\n"

let unknownHoleMessage (root: string option) (span: SourceSpan) = unknownValueMessage "interpolated" root span

/// What a debug build writes when it matches on the value at `span`, which has no known type for the same reason.
let unknownScrutineeMessage (root: string option) (span: SourceSpan) = unknownValueMessage "matched" root span
