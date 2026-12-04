namespace Nanyx.Runtime

open System
open Wasmtime

/// What a module the runtime runs reports a crash through before the trap that ends it (see
/// `Transpiler.Wasm.CodeGen.CrashReport`): `nanyx:crash` `report`, given the address and the length of the message's
/// bytes, so that the runtime has the message as data, not only as the text the program wrote to stderr; `deferred`,
/// which an error the compiler deferred to run time calls first, to say the crash is one; and `compared`, which a failed
/// `assert(a == b)` calls first with what was expected and what came back, each as `dbg` prints it (see the backend's
/// `AssertMessages`).
module CrashImport =
    let moduleName = "nanyx:crash"

    /// Defines `report` in `linker`, which keeps the message it is given in `reported`, and gives it to `crashed` before
    /// the program traps, its frames still on the stack; `deferred`, which sets `deferred`; and `compared`, which keeps
    /// what was expected and what came back in `compared`. The message is read through the caller's memory, so a crash
    /// while the module is being instantiated, in its start function, reports it too.
    let defineWith (linker: Linker) (reported: string option ref) (deferred: bool ref) (compared: (string * string) option ref) (crashed: string -> unit) =
        linker.DefineFunction(moduleName, "deferred", Action(fun () -> deferred.Value <- true))
        linker.DefineFunction(
            moduleName,
            "compared",
            CallerAction<int, int, int, int>(fun caller expected expectedLength actual actualLength ->
                let memory = caller.GetMemory("memory")
                let text address length = Text.Encoding.UTF8.GetString(memory.GetSpan(int64 address, length))
                compared.Value <- Some(text expected expectedLength, text actual actualLength)))
        linker.DefineFunction(
            moduleName,
            "report",
            CallerAction<int, int>(fun caller address length ->
                let memory = caller.GetMemory("memory")
                let message = Text.Encoding.UTF8.GetString(memory.GetSpan(int64 address, length))
                reported.Value <- Some message
                crashed message))

    /// `defineWith`, telling nobody of the crash before the trap, and keeping no comparison.
    let define (linker: Linker) (reported: string option ref) (deferred: bool ref) = defineWith linker reported deferred (ref None) ignore
