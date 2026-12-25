/// What the last build of a program gave, kept for the next: its WebAssembly text with the typed module it was compiled
/// from, and the binary with the text. A process that compiles the same program again and again, as the compile server
/// and `--watch` do, is asked to build, run or test a program nobody has edited since the build before: its root is then
/// the very module that build compiled (see `NyxCompiler.KeptCompiles`), which is kept only while every file the program
/// was checked from reads the same, so the backend has nothing to do that it hasn't done.
module internal Transpiler.Wasm.LastBuild

open System.Runtime.CompilerServices
open NyxCompiler
open Transpiler.Wasm.Backend

/// Whether builds are kept: off unless a process that compiles the same program again turns it on (see
/// `CodeGen.cacheBetweenBuilds`), so that a process that compiles many programs once each, as the tests do, keeps nothing.
let mutable Enabled = false

/// How many builds were answered from what was kept, for the tests.
let mutable Hits = 0

/// What compiling each typed module gave, by the options it was compiled with, for as long as the module is held.
let private texts = ConditionalWeakTable<TypedModule, (WasmOptions * Result<string, Diagnostic>) list ref>()

/// What assembling each text gave, for as long as the text is held: the text `transpiled` gave again is the same object.
let private binaries = ConditionalWeakTable<string, byte array>()

/// What `transpile` gives for `typed` compiled with `options`; or what it gave before for the same module and options.
let transpiled (options: WasmOptions) (typed: TypedModule) (transpile: unit -> Result<string, Diagnostic>) : Result<string, Diagnostic> =
    let typed = RootProgram.ofModule typed
    if not Enabled then transpile ()
    else
        let kept = texts.GetValue(typed, fun _ -> ref [])
        match lock kept (fun () -> kept.Value |> List.tryFind (fun (earlier, _) -> earlier = options)) with
        | Some(_, result) ->
            System.Threading.Interlocked.Increment &Hits |> ignore
            result
        | None ->
            let result = transpile ()
            lock kept (fun () -> kept.Value <- (options, result) :: (kept.Value |> List.filter (fun (earlier, _) -> earlier <> options)))
            result

/// What `assemble` gives for the text `wat`; or what it gave before for the same text, the same object.
let assembled (wat: string) (assemble: unit -> byte array) : byte array =
    if not Enabled then assemble ()
    else
        match binaries.TryGetValue wat with
        | true, wasm -> wasm
        | false, _ ->
            let wasm = assemble ()
            binaries.AddOrUpdate(wat, wasm)
            wasm
