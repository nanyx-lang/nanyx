namespace Nanyx.Runtime

open System.IO
open System.Text.Json

/// A browser app's saved timeline (#3779): what the page's `nanyxTimeline.save()` writes, and `nanyx run --replay <file>`
/// opens. It is JSON: its `format`, `nanyx-timeline`, its layout's `version`, the `shapes` of the build that saved it, the
/// hashes of its model's and its messages' types, and `saved`, the messages and what each one's effects were answered
/// with, as the host writes them through their types' descriptions, without the model, which opening it makes again by
/// replaying the messages from the first model.
module SavedTimelines =
    /// What a saved timeline says it is.
    [<Literal>]
    let format = "nanyx-timeline"

    /// The version of the layout this runtime reads and writes.
    [<Literal>]
    let version = 1

    /// The name of the custom section a development build holds its shape hashes in, one to a line.
    [<Literal>]
    let shapesSection = "nanyx.shapes"

    /// The shape hashes of the module in the binary format `wasm`, the model's and then the messages', as a development
    /// build writes them: none for a build without them.
    let shapesOf (wasm: byte array) : string list =
        match SpanTable.customSection shapesSection wasm with
        | Some(start, finish) -> System.Text.Encoding.UTF8.GetString(wasm, start, finish - start).Split('\n') |> List.ofArray
        | None -> []

    /// The shape hashes of the module `nanyx build` wrote to `directory`, which its `program.json` names.
    let shapesIn (directory: string) : string list =
        use program = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "program.json")))
        shapesOf (File.ReadAllBytes(Path.Combine(directory, program.RootElement.GetProperty("module").GetString())))

    /// The shape hashes the saved timeline `text` was saved with, or why it isn't one this runtime reads.
    let read (text: string) : Result<string list, string> =
        try
            use document = JsonDocument.Parse text
            let root = document.RootElement
            let property (name: string) =
                match root.TryGetProperty name with
                | true, value -> Some value
                | _ -> None
            match property "format", property "version", property "shapes", property "saved" with
            | Some written, _, _, _ when written.ValueKind <> JsonValueKind.String || written.GetString() <> format ->
                Error "it isn't a saved timeline of a browser app"
            | _, Some written, _, _ when written.ValueKind <> JsonValueKind.Number || written.GetInt32() <> version ->
                Error $"it is in version {written} of the layout, and this compiler reads version {version}"
            | Some _, Some _, Some shapes, Some saved when shapes.ValueKind = JsonValueKind.Array && saved.ValueKind = JsonValueKind.String ->
                Ok [ for hash in shapes.EnumerateArray() -> hash.GetString() ]
            | _ -> Error "it isn't a saved timeline of a browser app"
        with :? JsonException ->
            Error "it isn't a saved timeline of a browser app"
