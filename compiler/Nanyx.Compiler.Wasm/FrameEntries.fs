namespace Transpiler.Wasm

/// The entries a state machine has beside its resume entry (see `TaskLowering`): none; a drop entry, in a module where
/// a frame may be freed without being resumed; or a copy entry too, in a module where a continuation may be resumed
/// more than once.
[<RequireQualifiedAccess>]
type FrameEntries =
    | ResumeOnly
    | Dropped
    | DroppedAndCopied
