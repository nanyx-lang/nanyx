/// The backend's public types: how a module is compiled (`WasmOptions`), what it reports (`BackendReport`,
/// `BackendFailure`), and the names a checked or crash-reporting module imports and exports.
module Transpiler.Wasm.Backend

open NyxCompiler
open Parser.Program
open Transpiler.Wasm.WasmAllocator
open Transpiler.Wasm.WasmRuntime

/// Why the backend stops: what `tryTranspileTypedModuleToWat` reports.
exception BackendFailure of Diagnostic

/// What a broken invariant of the backend (see `CoreIr.InternalError`) says to the user: the one place it gets its
/// prefix, and asks for a bug report.
let private internalErrorMessage (reason: string) =
    $"The compiler broke one of its own rules ({reason}): report it at https://github.com/nanyx-lang/nanyx/issues"

/// A broken invariant of the backend, at `span` if it is known.
let internal internalErrorDiagnostic (reason: string) (span: SourceSpan option) =
    match span with
    | Some span -> Diagnostics.at DiagnosticCodes.BackendInternalError span (internalErrorMessage reason)
    | None -> Diagnostics.general DiagnosticCodes.BackendInternalError (internalErrorMessage reason)

/// What a function the core IR could not lower or finish is reported as: a feature the backend does not compile yet,
/// or a broken invariant, at `span` if it is known.
let lowerFailureDiagnostic (failure: CoreIrLowerInput.LowerFailure) (span: SourceSpan option) : Diagnostic =
    // A definition the reason names is named as its module writes it, not by the name the backend knows it by, which
    // has its package and module before it (see `Nanyx.Name`): `checked`, for `app/main:checked`.
    let written (reason: string) =
        System.Text.RegularExpressions.Regex.Replace(reason, @"(?<![\w./:-])[A-Za-z_][\w.-]*/[\w.-]+:(?=[\w`])", "")
    match failure, span with
    | CoreIrLowerInput.Internal reason, _ -> internalErrorDiagnostic reason span
    | CoreIrLowerInput.NotYet reason, Some span ->
        Diagnostics.at DiagnosticCodes.UnsupportedByBackend span $"It can't compile {written reason} yet"
    | CoreIrLowerInput.NotYet reason, None ->
        Diagnostics.general DiagnosticCodes.UnsupportedByBackend $"It can't compile {written reason} yet"

/// How a module is compiled.
type WasmOptions =
    { /// Check the heap as the program runs: the allocator counts the blocks it hands out and takes back, and stops
      /// the program on a block freed twice or an object counted after it was freed, with a message on stderr and
      /// `CheckedExports.failureExitCode` (see `WasmRuntime.MemoryChecks`). The module exports its start function
      /// rather than running it when instantiated, and exports the counters and `$heap_ptr`, so that a host can see
      /// what was left on the heap once the program has run (see `CheckedExports`).
      CheckMemory: bool
      /// Inline calls in the core IR (see `CoreIrInline`). Off only for working on the compiler (`--no-inline`): it
      /// tells whether a misbehaving program is the inliner's doing.
      Inline: bool
      /// A release build (`--release`): `dbg(x)` compiles to `x`, and overflow checks that can't fail are left out (see
      /// `CoreIrIntRanges`).
      Release: bool
      /// The root of the package the module is in, which a debug build's `dbg` names its file from (see
      /// `CoreIrLowerInput.DbgBuild`); none for a script, whose `dbg` names its file alone.
      SourceRoot: string option
      /// Mark the code with the places in the source it was made from (see `CoreIrEmit.placeMarker`), which `WasmBinary`
      /// writes into the module's table of places, so a crash's stack names the file and line of each frame. Debug and
      /// release builds both have it: the command line turns it on for every program it writes or runs. Off in
      /// `Default`, so that the text a test reads is the code alone.
      Places: bool
      /// Put debug probes in the code (see `CoreIrProbes`), which import `nanyx:debug` from the runtime: what the
      /// debugger is built on, and asks for when it attaches. Only code that listens to them asks for them: no command
      /// builds with them, since nothing listens to a run (#2225). They need `Places`, to say where each probe is. A
      /// `dbg` in such a module gives what it prints to the runtime's `nanyx:debug` `dbg` too (see
      /// `EmitContext.DbgToRuntime`).
      Probes: bool
      /// Report a crash's message to the runtime's `nanyx:crash` `report` before the trap that ends the program (see
      /// `CrashReport`), so that the runtime has it as data: what the command line sets for the programs it runs itself.
      /// A module written to a file, a component, or a page's has no such import, and writes the message to stderr alone,
      /// as every module does.
      CrashToRuntime: bool
      /// Give what a `dbg` prints to the embedder's `nanyx:debug` `dbg` first, as a module with `Probes` does, but with
      /// no probes: what the runtime `nanyx run` and `nanyx test` run with gives it, and a page that runs the program,
      /// so that `dbg` is kept apart from what the program writes to stderr (see `EmitContext.DbgToRuntime`).
      DbgToEmbedder: bool
      /// Export the start function, as `CheckedExports.start`, rather than running it when the module is instantiated, so
      /// that the embedder can reach the module's memory before the program runs, and calls it itself: what a page does,
      /// whose imports read the text the program writes from the memory the module exports. `CheckMemory` does it too.
      ExportStart: bool
      /// Write the core module of a WASI 0.3 component with this entry (see `ComponentAbi`): the program run by the
      /// entry's export rather than when the module is instantiated, `cabi_realloc` exported, and the runtime's own
      /// writes and exits on `wasi:cli` rather than WASI preview 1. Not with `CheckMemory`, `Probes` or `DbgToEmbedder`,
      /// whose imports and exports no WASI world has.
      Component: ComponentEntry option
      /// The functions a component's core module exports for the program's definitions marked `@component`, each with
      /// the name it exports it under (see `ComponentExports`). Only with `Component`.
      ComponentExports: (string * ComponentFunction) list
      /// Make each call of a function value that can wait stop once and be resumed before it is made (see
      /// `TaskLowering`), so that a test runs every state machine's way of stopping and carrying on.
      YieldAtEveryWait: bool
      /// Give each state machine a drop entry beside its resume entry, and the module the helper
      /// `TaskLowering.Names.frameDrop`, which frees a stopped frame and every frame it stopped in, with what each keeps,
      /// without resuming them (#2426).
      /// Nothing in the language drops a frame yet, so a program has none; a test turns it on.
      FrameDrops: bool
      /// The files, full paths, whose values a debug build shows as it runs, each where it is bound or given, as a `dbg`
      /// of it would be (see `ShownValues`): what `nanyx run --show-values` gives, the program's own files. None for any
      /// other build, which has nothing of it.
      ShowValuesIn: string list
      /// The files, full paths, whose coverage points a test build records as they run (see `Coverage`): what `nanyx test
      /// --coverage` gives, the project's own files. None for any other build, which has nothing of it.
      CoverageIn: string list }

    static member Default =
        { CheckMemory = false
          Inline = true
          Release = false
          SourceRoot = None
          Places = false
          Probes = false
          CrashToRuntime = false
          DbgToEmbedder = false
          ExportStart = false
          Component = None
          ComponentExports = []
          YieldAtEveryWait = false
          FrameDrops = false
          ShowValuesIn = []
          CoverageIn = [] }

/// What a module the runtime runs reports a crash through (see `WasmOptions.CrashToRuntime`): the runtime's `nanyx:crash`
/// `report`, given the address and the length of the message's bytes, which `Helpers.crashed` calls before it traps; and
/// `deferred`, which `Helpers.deferredCrash` calls before an error deferred to run time crashes, to say it is one.
module CrashReport =
    let report: Extern =
        { Module = "nanyx:crash"; Name = "report"; Parameters = [ ExternValue.I32; ExternValue.I32 ]; Result = None }

    let deferred: Extern =
        { Module = "nanyx:crash"; Name = "deferred"; Parameters = []; Result = None }

    /// `Helpers.deferredCrash`, telling the runtime.
    let deferredCrash =
        [ $"  (func ${Helpers.deferredCrash}"; $"    call ${CoreIrEmitImports.importName deferred}"; "  )" ] |> String.concat "\n"

    /// `Helpers.crashed`, reporting the message.
    let crashed =
        let report = CoreIrEmitImports.importName report
        [ $"  (func ${Helpers.crashed} (param $message i32)"
          "    local.get $message"
          "    local.get $message"
          $"    call ${Helpers.stringLength}"
          $"    call ${report}"
          "    unreachable"
          "  )" ]
        |> String.concat "\n"

/// The names a module compiled with `CheckMemory` exports.
module CheckedExports =
    /// The start function, which runs the program's top-level code.
    let start = CoreIrLowerInput.startFunctionName
    /// How many blocks the program allocated and has not freed.
    let liveBlocks = MemoryChecks.liveBlocks
    /// How many blocks the program allocated.
    let allocations = MemoryChecks.allocations
    /// How many bytes the blocks the program allocated took, all told: an `i64`.
    let bytesAllocated = MemoryChecks.bytesAllocated
    /// The most bytes the program's blocks took at once.
    let peakLiveBytes = MemoryChecks.peakLiveBytes
    /// The highest the top of the heap has been, as an address.
    let peakHeap = MemoryChecks.peakHeap
    /// How many objects the program built in the block of one it gave up, rather than in a new one.
    let reusedInPlace = MemoryChecks.reusedInPlace
    /// The counters a checked module exports, which `memoryCheckExports` declares.
    let counters = [ liveBlocks; allocations; bytesAllocated; peakLiveBytes; peakHeap; reusedInPlace ]
    /// The top of the heap now: blocks freed at the top give it back, so it can be lower than `peakHeap`.
    let heapPointer = "heap_ptr"
    /// The exit code a program stops with when a memory check fails.
    let failureExitCode = MemoryChecks.exitCode

/// The exports of the counters a checked module has (see `CheckedExports.counters`), each under its global's name.
let internal memoryCheckExports =
    CheckedExports.counters
    |> List.map (fun name -> $"""  (export "{name}" (global ${name}))""")
    |> String.concat "\n"

/// The functions a module was compiled into, from the core IR (see "Core IR" in `docs/src/content/deep-dives/memory-management.md`).
type BackendReport =
    { /// The functions, by their names in WebAssembly text, specialisations and the start function included.
      Functions: string list
      /// The specialisations among them, each with the definition it specialises.
      Specialisations: (string * string) list }
