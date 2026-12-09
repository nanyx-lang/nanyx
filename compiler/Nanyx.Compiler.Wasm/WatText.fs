/// Writing WebAssembly text that the compiler emits as lines of code: a body indented under its parent, and the lines
/// joined into one piece of text.
module internal Transpiler.Wasm.WatText

/// `code` indented by two spaces, as a body is under the line that opens it.
let indent (code: string list) = code |> List.map (fun line -> "  " + line)

/// `code` indented by two spaces, as a body is under the line that opens it, joined into one piece of text.
let lines (code: string list) = indent code |> String.concat "\n"

/// `bytes` as the string of a data segment: each printable ASCII byte as itself but `"` and `\`, and every other one
/// escaped in hex.
let escapeWasmData (bytes: byte array) =
    let sb = System.Text.StringBuilder()
    for b in bytes do
        let c = char b
        if b >= 0x20uy && b <= 0x7Euy && c <> '"' && c <> '\\' then
            sb.Append c |> ignore
        else
            sb.Append(sprintf "\\%02x" b) |> ignore
    sb.ToString()
