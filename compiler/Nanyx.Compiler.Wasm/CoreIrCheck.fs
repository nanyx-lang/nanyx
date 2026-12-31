/// A check of the core IR between the passes that optimise it (see `CodeGenCoreIr.optimised`), for working on the
/// compiler: each function is emitted, its text thrown away, so that the emitter's checks of the IR's invariants (each
/// temporary used once and in order, a field read only of a record, and so on) find a broken one where the pass that
/// broke it left it, rather than at the emit after every pass, or in a pass after it. A program is emitted once, after
/// the passes, so this costs nothing unless it is on: `NANYX_CHECK_IR=1`, or `Enabled` set by the tests that want it.
module internal Transpiler.Wasm.CoreIrCheck

open Transpiler.Wasm.CoreIr

/// Whether the IR is checked after each pass.
let mutable Enabled = System.Environment.GetEnvironmentVariable "NANYX_CHECK_IR" = "1"

/// What the check emits with: tags, strings and layouts get numbers of no consequence, and the text isn't tidied.
let private context: CoreIrEmit.EmitContext =
    { TagId = (fun _ -> 0)
      StringAddress = (fun _ -> "0")
      ArrayDataAddress = (fun _ -> "0")
      StaticArrayAddress = (fun _ -> "0")
      StaticTagAddress = (fun _ -> "0")
      StaticClosure = (fun _ _ -> "0")
      RecordLayoutId = (fun _ -> "0")
      FunctionSlot = (fun _ _ -> "0")
      IndirectCall = ignore
      Signature = (fun _ -> None)
      HostState = "0"
      CheckMemory = false
      ShownFile = None
      TakesOver = (fun _ _ -> false)
      ProbeId = (fun () -> 0)
      DbgToRuntime = false
      StateMachines = Set.empty
      YieldAtEveryWait = false
      FrameDrops = false
      BorrowedIn = fun _ -> Set.empty
      Tidy = false }

/// `functions`, as the pass `pass` left them, when the IR is checked: a function the emitter finds an invariant of
/// broken in fails with what it found, the function, and the pass.
let after (pass: string) (functions: Function list) : Function list =
    if Enabled then
        for func in functions do
            try
                CoreIrEmit.emitFunction context func None |> ignore
            with InternalError reason ->
                internalError $"{reason}, in '{func.Name}' after {pass}"
    functions
