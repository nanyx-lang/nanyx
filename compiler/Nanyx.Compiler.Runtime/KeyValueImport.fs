namespace Nanyx.Runtime

open System
open System.Collections.Generic
open System.IO
open System.Text
open System.Text.Json
open Wasmtime

/// The runtime's own import for a key-value store, `nanyx:keyvalue`, on which the HTTP host implements `KeyValue`
/// (`nanyx/keyvalue`) under `nanyx run`, so that a served program keeps state from one request to the next (#3399). Each
/// request has an instance of its own, and the store is the one thing they share, through these calls; keys and values
/// are UTF-8:
///
/// - `get(key, length) -> i32` keeps the value under the key written in the `length` bytes at `key`, and gives its length
///   in bytes, or -1 when there is none;
/// - `keys() -> i32` keeps the keys, in order, each written as its length in bytes, an `i32`, then its bytes, and gives
///   the length of them all;
/// - `receive(destination)` copies what `get` or `keys` kept to `destination`, where the program has made room for it;
/// - `set(key, keyLength, value, valueLength)` keeps the value under the key, in place of what was kept there;
/// - `delete(key, length)` removes what is kept under the key, if anything is.
module KeyValueImport =
    /// The import module's name.
    [<Literal>]
    let moduleName = "nanyx:keyvalue"

    /// The directory a project with root `root` keeps its store in, with a `.gitignore` that keeps it out of git.
    let directoryIn (root: string) = Path.Combine(root, ".nanyx", "keyvalue")

    /// The store's entries, which every request's instance shares, kept in the file `file` when it is given: read from it
    /// when the store is made, and written to it after each change, so that they outlive the server. The file is one JSON
    /// object of strings, read and written without `JsonSerializer`, whose reflection the published `nanyx` is trimmed
    /// without.
    type Store(file: string option) =
        let entries = SortedDictionary<string, string>(StringComparer.Ordinal)
        do
            file
            |> Option.filter File.Exists
            |> Option.iter (fun file ->
                use document = JsonDocument.Parse(File.ReadAllText file)
                for property in document.RootElement.EnumerateObject() do
                    entries.[property.Name] <- property.Value.GetString())

        /// Writes the entries to the file, through another beside it, so that a server stopped while it writes leaves the
        /// file as it was.
        let save () =
            file
            |> Option.iter (fun file ->
                let directory = Path.GetDirectoryName file
                Directory.CreateDirectory directory |> ignore
                let gitignore = Path.Combine(directory, ".gitignore")
                if not (File.Exists gitignore) then File.WriteAllText(gitignore, "# What this project's KeyValue keeps under nanyx run, kept out of git.\n*\n")
                let written = file + ".new"
                do
                    use stream = File.Create written
                    use writer = new Utf8JsonWriter(stream, JsonWriterOptions(Indented = true))
                    writer.WriteStartObject()
                    for KeyValue(key, value) in entries do
                        writer.WriteString(key, value)
                    writer.WriteEndObject()
                File.Move(written, file, true))

        /// A store kept in the project with root `root`, in `store.json` in `directoryIn root`.
        static member In(root: string) = Store(Some(Path.Combine(directoryIn root, "store.json")))

        /// A store kept in memory alone.
        static member InMemory() = Store None

        member _.Get(key: string) = lock entries (fun () -> match entries.TryGetValue key with | true, value -> Some value | _ -> None)
        member _.Keys() = lock entries (fun () -> List.ofSeq entries.Keys)
        member _.Set(key: string, value: string) = lock entries (fun () -> entries.[key] <- value; save ())
        member _.Delete(key: string) = lock entries (fun () -> if entries.Remove key then save ())

    /// The keys `keys`, written as `keys()` keeps them.
    let private written (keys: string list) =
        use bytes = new MemoryStream()
        use writer = new BinaryWriter(bytes)
        for key in keys do
            let encoded = Encoding.UTF8.GetBytes key
            writer.Write encoded.Length
            writer.Write encoded
        writer.Flush()
        bytes.ToArray()

    /// Defines `get`, `keys`, `receive`, `set` and `delete` on `linker`, for one instance, on `store`: what `get` and
    /// `keys` keep is this instance's.
    let define (linker: Linker) (store: Store) =
        let kept = ref [||]
        let text (memory: Memory) (address: int) (length: int) = Encoding.UTF8.GetString(memory.GetSpan(int64 address, length))
        let keep (bytes: byte array) =
            kept.Value <- bytes
            bytes.Length
        linker.DefineFunction(
            moduleName,
            "get",
            CallerFunc<int, int, int>(fun caller key length ->
                match store.Get(text (caller.GetMemory "memory") key length) with
                | Some value -> keep (Encoding.UTF8.GetBytes value)
                | None -> -1))
        linker.DefineFunction(moduleName, "keys", Func<int>(fun () -> keep (written (store.Keys()))))
        linker.DefineFunction(
            moduleName,
            "receive",
            CallerAction<int>(fun caller destination ->
                kept.Value.AsSpan().CopyTo((caller.GetMemory "memory").GetSpan(int64 destination, kept.Value.Length))
                kept.Value <- [||]))
        linker.DefineFunction(
            moduleName,
            "set",
            CallerAction<int, int, int, int>(fun caller key keyLength value valueLength ->
                let memory = caller.GetMemory "memory"
                store.Set(text memory key keyLength, text memory value valueLength)))
        linker.DefineFunction(moduleName, "delete", CallerAction<int, int>(fun caller key length -> store.Delete(text (caller.GetMemory "memory") key length)))
