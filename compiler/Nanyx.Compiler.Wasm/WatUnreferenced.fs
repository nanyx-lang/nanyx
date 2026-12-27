/// Leaving out of a module's WebAssembly text the drop and dup functions nothing in it calls (#3651). They are written
/// for every type on the heap the program uses (see `CoreIrDrop.render`), whether or not anything calls them, and the
/// runtime helpers they call, `retain`, `release` and `free`, are added with them (`CoreIrDrop.helpersUsed`). Once the
/// module is written, each of those is kept only if something reaches it from what is kept: the program's functions, the
/// runtime's other helpers, an export, the function table's `elem`, or another function kept. Every other function is
/// kept as it is: `CoreIrReach` has chosen the program's, and the runtime's helpers are chosen by what calls them.
///
/// Only a program, a module with a start function, is pruned. A library's embedder may give up the values its functions
/// return with their types' drop functions, as the tests' `WasmProgram.Drop` does, so a library keeps them all.
module internal Transpiler.Wasm.WatUnreferenced

open System
open System.Collections.Generic

/// Whether the function `name` (with its `$`) may be left out: a type's drop or dup function, or a helper they call.
let private removable (name: string) =
    name.StartsWith("$" + "__nanyx_drop_")
    || name.StartsWith("$" + "__nanyx_dup_")
    || name = "$" + WasmRuntime.Helpers.retain
    || name = "$" + WasmRuntime.Helpers.release
    || name = "$" + WasmRuntime.Helpers.free

/// What the name of every function that may be left out begins with (see `removable`).
let private removablePrefix = "$" + "__nanyx_"

/// Whether `c` may be in a WebAssembly identifier, after its `$`.
let private inIdentifier (c: char) =
    (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || "!#$%&'*+-./:<=>?@\\^_`|~".Contains c

/// Whether the `$` at `at` in `text` starts an identifier: one after another identifier's
/// characters that follow a `$` is in that identifier.
let private startsIdentifier (text: string) (at: int) =
    let mutable before = at - 1
    let mutable inAnother = false
    while not inAnother && before >= 0 && inIdentifier text.[before] do
        if text.[before] = '$' then inAnother <- true
        before <- before - 1
    not inAnother

/// The identifier that starts at `at` in `text`.
let private identifierAt (text: string) (at: int) =
    let mutable stop = at + 1
    while stop < text.Length && inIdentifier text.[stop] do
        stop <- stop + 1
    text.Substring(at, stop - at)

/// Whether the line of `text` that starts at `at` is an item of the module, or a comment between items, which ends the
/// function before it.
let private isItemAt (text: string) (at: int) =
    String.CompareOrdinal(text, at, "  (", 0, 3) = 0
    || String.CompareOrdinal(text, at, "  ;;", 0, 4) = 0
    || (at < text.Length && text.[at] = ')' && (at + 1 = text.Length || text.[at + 1] = '\n'))

/// The functions that may be left out that each text refers to, kept with the text (see `referencesIn`).
let private referencesKept = System.Runtime.CompilerServices.ConditionalWeakTable<string, string array>()

/// The functions that may be left out that `text`, a function of the program's as it is written, refers to, each once.
/// They are kept with the text, which is the object it was at the build before where the function is unchanged (see
/// `EmitCache`), so a build searches only the functions an edit changed.
let referencesIn (text: string) : string array =
    referencesKept.GetValue(text, fun text ->
        let found = HashSet<string>()
        let mutable at = text.IndexOf(removablePrefix, StringComparison.Ordinal)
        while at >= 0 do
            if startsIdentifier text at then
                let name = identifierAt text at
                if removable name then found.Add name |> ignore
            at <- text.IndexOf(removablePrefix, at + 1, StringComparison.Ordinal)
        Array.ofSeq found)

/// `wat`, a whole module, without the functions that may be left out that nothing kept refers to. Every such function,
/// and every reference to one, has `removablePrefix` in it, so the text is searched for that and not read line by line:
/// a program's own functions, nearly all of the text, name few of them. `referred` are functions referred to by what
/// is not in `wat`: the program's own functions, which are kept apart from it (see `ModulePieces`).
let pruneWith (referred: string seq) (wat: string) : string =
    let isProgram = wat.Contains("\n  (func $__nanyx_start", StringComparison.Ordinal)
    if not isProgram then wat
    else
        // Each function that may be left out, by name: where its first line starts, and where the next item's does (or
        // the text ends), which is where it and the blank lines after it end. A later one of a name takes its place.
        let header = "\n  (func " + removablePrefix
        let spans = Dictionary<string, int * int>()
        let mutable found = wat.IndexOf(header, StringComparison.Ordinal)
        while found >= 0 do
            let start = found + 1
            let name = identifierAt wat (start + "  (func ".Length)
            let lineEnd = match wat.IndexOf('\n', start) with -1 -> wat.Length | at -> at
            if removable name && wat.IndexOf("(export ", start, lineEnd - start, StringComparison.Ordinal) < 0 then
                let mutable next = lineEnd + 1
                while next < wat.Length && not (isItemAt wat next) do
                    next <- match wat.IndexOf('\n', next) with -1 -> wat.Length | at -> at + 1
                spans.[name] <- (start, min next wat.Length)
            found <- wat.IndexOf(header, found + 1, StringComparison.Ordinal)
        if spans.Count = 0 then wat
        else
            // The spans in the order they are written, to find the one a place in the text is in.
            let ordered = spans |> Seq.map (fun (KeyValue(name, (start, stop))) -> start, stop, name) |> Seq.sortBy (fun (start, _, _) -> start) |> Array.ofSeq
            let starts = ordered |> Array.map (fun (start, _, _) -> start)
            let ownerOf (at: int) =
                match Array.BinarySearch(starts, at) with
                | index when index >= 0 -> Some ordered.[index]
                | index ->
                    let before = ~~~index - 1
                    if before >= 0 then
                        let _, stop, _ = ordered.[before]
                        if at < stop then Some ordered.[before] else None
                    else None
            // What each function that may be left out refers to, and what everything else does.
            let referredBy = Dictionary<string, ResizeArray<string>>()
            let reached = HashSet<string>()
            let pending = Stack<string>()
            let reach (name: string) =
                if spans.ContainsKey name && reached.Add name then pending.Push name
            let mutable at = wat.IndexOf(removablePrefix, StringComparison.Ordinal)
            while at >= 0 do
                if startsIdentifier wat at then
                    let name = identifierAt wat at
                    if spans.ContainsKey name then
                        match ownerOf at with
                        | Some(_, _, owner) ->
                            match referredBy.TryGetValue owner with
                            | true, names -> names.Add name
                            | false, _ -> referredBy.[owner] <- ResizeArray [ name ]
                        | None -> reach name
                at <- wat.IndexOf(removablePrefix, at + 1, StringComparison.Ordinal)
            for name in referred do
                reach name
            while pending.Count > 0 do
                match referredBy.TryGetValue(pending.Pop()) with
                | true, names -> names |> Seq.iter reach
                | false, _ -> ()
            if reached.Count = spans.Count then wat
            else
                let kept = System.Text.StringBuilder(wat.Length)
                let mutable from = 0
                for start, stop, name in ordered do
                    if not (reached.Contains name) then
                        // One left out at the end of the text goes with the line break before it.
                        let upTo = if stop = wat.Length then start - 1 else start
                        kept.Append(wat, from, upTo - from) |> ignore
                        from <- stop
                kept.Append(wat, from, wat.Length - from).ToString()

/// `wat`, a whole module with its functions in it, without the functions that may be left out that nothing kept refers to.
let prune (wat: string) : string = pruneWith Seq.empty wat
