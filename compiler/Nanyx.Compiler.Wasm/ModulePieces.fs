/// A module's WebAssembly text in the pieces it is written in: each of the program's functions, and the rest. A
/// program of 10,000 lines is 18 million characters of text, nearly all of it its functions, and an edit changes a few
/// of them. A build that joined the pieces first and then pruned the text, placed its data's addresses and read it to
/// assemble it went through all of it four times for every edit. The pieces are kept apart instead: each function's
/// text is the object it was at the build before where the function is unchanged (see `EmitCache`), so what is made of
/// it is kept with it, the functions it refers to (`WatUnreferenced.referencesIn`), its text with its data's addresses
/// (`DataAddresses.resolveKept`) and what it reads as (`WatSyntax.readPieces`). The text is still joined, once, since
/// the text is what the backend gives; the assembler finds the pieces it was joined from by the text itself.
module internal Transpiler.Wasm.ModulePieces

open System
open System.Runtime.CompilerServices

/// What stands in the rest of the text where the functions go: a field of the module's, on a line of its own, that
/// nothing writes.
let functionsField = "  (__nanyx_functions_here)"

/// The atom `functionsField` reads as.
let functionsAtom = "__nanyx_functions_here"

/// A module's text in pieces: `Functions`, the text of each of the program's functions, and `Rest`, everything else,
/// with `functionsField` where the functions go if it has any.
type Module =
    { Rest: string
      Functions: string list }

/// What separates two functions, and two parts of the module, in its text.
let separator = "\n\n"

/// The pieces each text `join` gave was joined from.
let private joined = ConditionalWeakTable<string, Module>()

/// The module's text: the rest, with the functions, a blank line between each two, where `functionsField` is.
let join (pieces: Module) : string =
    let text =
        match pieces.Rest.IndexOf(functionsField, StringComparison.Ordinal) with
        | -1 -> pieces.Rest
        | at ->
            let length = pieces.Rest.Length - functionsField.Length + (pieces.Functions |> List.sumBy (fun text -> text.Length + separator.Length))
            let text = Text.StringBuilder(length)
            text.Append(pieces.Rest, 0, at) |> ignore
            pieces.Functions |> List.iteri (fun index func ->
                if index > 0 then text.Append separator |> ignore
                text.Append func |> ignore)
            text.Append(pieces.Rest, at + functionsField.Length, pieces.Rest.Length - at - functionsField.Length).ToString()
    joined.AddOrUpdate(text, pieces)
    text

/// The pieces `text` was joined from, if `join` gave it, the same object.
let tryOf (text: string) : Module option =
    match joined.TryGetValue text with
    | true, pieces -> Some pieces
    | false, _ -> None
