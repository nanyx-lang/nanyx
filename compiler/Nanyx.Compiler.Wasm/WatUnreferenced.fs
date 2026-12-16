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

open System.Collections.Generic
open System.Text.RegularExpressions

/// A WebAssembly identifier, `$` and its characters.
let private identifier = Regex(@"\$[0-9A-Za-z!#$%&'*+\-./:<=>?@\\^_`|~]+", RegexOptions.Compiled)

/// Whether the function `name` (with its `$`) may be left out: a type's drop or dup function, or a helper they call.
let private removable (name: string) =
    name.StartsWith("$" + "__nanyx_drop_")
    || name.StartsWith("$" + "__nanyx_dup_")
    || name = "$" + WasmRuntime.Helpers.retain
    || name = "$" + WasmRuntime.Helpers.release
    || name = "$" + WasmRuntime.Helpers.free

/// What the name of every function that may be left out begins with (see `removable`).
let private removablePrefix = "$" + "__nanyx_"

/// The names `line` refers to that may be those of functions left out: none for a line that names no such function,
/// as most don't, which is then not searched for the names it does have.
let private namesIn (line: string) =
    if line.Contains(removablePrefix, System.StringComparison.Ordinal) then
        seq { for found in identifier.Matches line -> found.Value }
    else Seq.empty

/// `wat`, a whole module, without the functions that may be left out that nothing kept refers to.
let prune (wat: string) : string =
    let lines = wat.Split '\n'
    let isProgram = lines |> Array.exists (fun line -> line.StartsWith "  (func $__nanyx_start")
    // An item of the module, or a comment between items, which ends the function before it.
    let isItem (line: string) = line.StartsWith "  (" || line.StartsWith "  ;;" || line = ")"
    // Each function: its name and the lines it spans, up to the next item of the module.
    let functions =
        [ for start in 0 .. lines.Length - 1 do
              if lines.[start].StartsWith "  (func $" then
                  let mutable stop = start + 1
                  while stop < lines.Length && not (isItem lines.[stop]) do
                      stop <- stop + 1
                  let name = identifier.Match(lines.[start]).Value
                  yield name, start, stop - 1 ]
    let removable =
        functions
        |> List.filter (fun (name, start, _) -> isProgram && removable name && not (lines.[start].Contains "(export "))
    let spans = Dictionary<string, int * int>()
    for name, start, stop in removable do
        spans.[name] <- (start, stop)
    let inSpan = Array.create lines.Length ""
    for KeyValue(name, (start, stop)) in spans do
        for index in start..stop do
            inSpan.[index] <- name
    // What everything but the removable functions refers to, then what each function reached refers to.
    let reached = HashSet<string>()
    let pending = Stack<string>()
    let reach (name: string) =
        if spans.ContainsKey name && reached.Add name then pending.Push name
    lines |> Array.iteri (fun index line -> if inSpan.[index] = "" then namesIn line |> Seq.iter reach)
    while pending.Count > 0 do
        let name = pending.Pop()
        let start, stop = spans.[name]
        for index in start + 1 .. stop do
            namesIn lines.[index] |> Seq.iter reach
        identifier.Matches lines.[start] |> Seq.skip 1 |> Seq.iter (fun found -> reach found.Value)
    if reached.Count = spans.Count then wat
    else
        // A function left out goes with the blank line that follows it.
        let kept = ResizeArray<string>(lines.Length)
        let mutable index = 0
        while index < lines.Length do
            let owner = inSpan.[index]
            if owner <> "" && not (reached.Contains owner) then
                let _, stop = spans.[owner]
                index <- stop + 1
                if index < lines.Length && lines.[index].Trim() = "" then index <- index + 1
            else
                kept.Add lines.[index]
                index <- index + 1
        String.concat "\n" kept
