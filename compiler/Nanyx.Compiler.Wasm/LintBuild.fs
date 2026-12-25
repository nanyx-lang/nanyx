/// A lint build's module: a linter's `lint`, passed to the linter host's `run`, which asks the runtime's `nanyx:lint`
/// about the module it lints (see `Nanyx.Runtime.WasmLinter`).
module Transpiler.Wasm.LintBuild

open NyxCompiler
open Transpiler.Wasm.CodeGen
open Transpiler.Wasm.Backend

/// The module, in the binary format, of a lint build whose root `typed` is, compiled with `options`, its crashes given
/// to the runtime with their messages, so that a linter that fails says why, and its start exported, as
/// `CheckedExports.start`, rather than run as it is instantiated: a browser's engine gives an import the module's memory
/// only once it is instantiated, so the compiler built for the browser runs the same build as the CLI.
let assemble (options: WasmOptions) (typed: TypedModule) : byte array =
    let typed = RootProgram.ofModule typed
    let wat, _ = transpileTypedModuleWithOptions { options with CrashToRuntime = true; ExportStart = true } typed
    WasmBinary.assemble wat

/// What runs linter packages (see `NyxCompiler.LintBuilds`): lint builds assembled here, on a thread with a large stack,
/// and loaded by `load`, which this project doesn't reference (the runtime's `Nanyx.Runtime.WasmLinter.load`, or the
/// browser's), given the name of the start they export.
let runner (load: string -> byte array -> Result<(byte array -> Result<byte array, string>) -> Result<byte array, string>, string>) : LintRunner =
    { Assemble = fun typed -> Nanyx.LargeStack.run (fun () -> assemble WasmOptions.Default typed)
      Load = load CheckedExports.start }
