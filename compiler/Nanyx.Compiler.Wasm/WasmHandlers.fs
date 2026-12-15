/// The runtime's part of resuming handlers (see `docs/src/content/deep-dives/resuming-handlers.md`): the helpers the
/// prelude's `__handle` and `__resuming` functions call, written on the state machines of `TaskLowering`.
///
/// A `use` of an instance with a capturing member runs its block under a prompt, a number of its own. A call of the
/// member records what it asks for, the prompt and a function that takes the continuation, and stops as a wait does:
/// each function it is in keeps its variables in a frame and returns. The block's runner sees the stop, and when it is
/// for its prompt it takes the frames as the continuation and calls the function with it, whose value is the block's
/// answer. A stop for anything else, a wait or a capture for a prompt further out, stops the runner too, in a frame of
/// its own, which carries on when it is resumed. Resuming a continuation resumes its frames, outermost first, and
/// then runs the block on as its runner did, so a handler is in force until its block ends.
///
/// A continuation of a member marked `#many` may be resumed again. Resuming it runs its frames in place when the
/// call holds the only reference to it, and otherwise a copy of them, made by each frame's copy entry (see
/// `TaskLowering.copyEntry`), under a block of its own with the same prompt.
///
/// The runtime holds every value the same way: a value crosses it as a function of nothing that gives it.
module internal Transpiler.Wasm.WasmHandlers

open Transpiler.Wasm.WasmRuntime

/// The names of the helpers and globals. Those the prelude calls are its intrinsics.
module Names =
    let handle = NyxCompiler.Intrinsics.handle
    let capture = NyxCompiler.Intrinsics.capture
    let resume = NyxCompiler.Intrinsics.resume
    let resumeAgain = NyxCompiler.Intrinsics.resumeAgain
    let resumable = NyxCompiler.Intrinsics.resumable
    /// Carries a block on from where a call or a resume left it: it ends, is captured, or stops for something else.
    let step = "__nanyx_handle_step"
    /// The resume entries of a runner that stopped with its block, of a handler that stopped, and of a capture.
    let handleResume = "__nanyx_handle_resume"
    let handlerResume = "__nanyx_handler_resume"
    let captureResume = "__nanyx_capture_resume"
    /// The drop entries of the first two (see `TaskLowering.frameDrop`); a capture's frame holds nothing.
    let handleDrop = "__nanyx_handle_drop"
    let handlerDrop = "__nanyx_handler_drop"
    /// Their copy entries (see `TaskLowering.frameCopy`), in a module that resumes a continuation again.
    let handleCopy = "__nanyx_handle_copy"
    let handlerCopy = "__nanyx_handler_copy"
    /// What a continuation gives up when it is dropped: the frames it holds, if it was never resumed.
    let continuationDrop = "__nanyx_continuation_drop"
    /// How many prompts have been given out, and what the capture that just stopped asks for: its prompt, whether its
    /// member resumes, and the function to call with the continuation.
    let prompts = "__nanyx_prompts"
    let askedPrompt = "__nanyx_asked_prompt"
    let askedResumes = "__nanyx_asked_resumes"
    let asked = "__nanyx_asked"
    /// What a continuation is being resumed with, until the capture it resumes takes it.
    let resumedWith = "__nanyx_resumed_with"

/// The intrinsics, which the backend lowers onto the helpers.
let intrinsics = set [ Names.handle; Names.capture; Names.resume; Names.resumeAgain; Names.resumable ]

/// The intrinsics that can stop the function that calls them: split points (see `CoreIrSplitPoints`).
let waits = set [ Names.handle; Names.capture; Names.resume; Names.resumeAgain ]

/// Whether a function among `functions` calls one of the intrinsics `names`.
let private calls (names: Set<string>) (functions: CoreIr.Function list) : bool =
    functions
    |> List.exists (fun func ->
        func.Body
        |> CoreIrRewrite.existsExpr (fun expr ->
            match expr.Kind with
            | CoreIr.CallRuntime(name, _, _) -> names.Contains name
            | _ -> false))

/// Whether a function among `functions` calls one of the intrinsics.
let calledIn (functions: CoreIr.Function list) : bool = calls intrinsics functions

/// Whether a function among `functions` resumes a continuation that may be resumed again, whose frames are copied.
let copiedIn (functions: CoreIr.Function list) : bool = calls (set [ Names.resumeAgain ]) functions

/// A running block's fields: its prompt, its function, kept until the block ends, and the frame it stopped in while a
/// continuation holds it.
let private blockPrompt = 0
let private blockFunction = 4
let private blockFrame = 8
let private blockSize = 12

/// Where a continuation, a counted object, keeps the block it resumes: 0 once it has, or if its member never resumes.
/// The word before it is where a closure's function is, which is 0: nothing calls a continuation.
let private continuationBlock = 4
let private continuationSize = 8

/// A stopped runner's frame keeps its block where a state machine's frame keeps its state, and a stopped handler's
/// its function there, which it borrows while it runs. The continuation is the function's own: a call through a
/// function value gives it its arguments.
let private frameBlock = 4
let private frameChild = 8
let private frameFunction = 4
let private frameSize = 16

/// The helpers the runtime's part calls.
let dependencies = [ Helpers.alloc; Helpers.free; Helpers.release; Helpers.retain; Helpers.newObject ]

/// The drop entries of the runtime's own frames, each by the table slot of its resume entry.
let frameDrops (handleResumeSlot: int) (handlerResumeSlot: int) : (int * string) list =
    [ handleResumeSlot, Names.handleDrop; handlerResumeSlot, Names.handlerDrop ]

/// The copy entries of the runtime's own frames, each by the table slot of its resume entry.
let frameCopies (handleResumeSlot: int) (handlerResumeSlot: int) : (int * string) list =
    [ handleResumeSlot, Names.handleCopy; handlerResumeSlot, Names.handlerCopy ]

/// The helpers' code, given whether the module copies frames (see `copiedIn`), the table slots of the three resume entries and of `Names.continuationDrop`, the indirect
/// type of a function of one `i32` that gives one, as a resume entry is, that of a function of two, as the function a
/// capture gives is, called with its closure and the continuation, and that of a block's function, called with its
/// closure and its prompt, an `int`.
let helpers
    (copying: bool)
    (handleResumeSlot: int)
    (handlerResumeSlot: int)
    (captureResumeSlot: int)
    (continuationDropSlot: int)
    (oneToOne: string)
    (twoToOne: string)
    (blockType: string)
    : string list =
    let alloc = Helpers.alloc
    let free = Helpers.free
    let dropObject = WasmScheduler.Names.dropObject
    let suspending = TaskLowering.Names.suspending
    let suspended = TaskLowering.Names.suspended
    // Takes one more reference to the counted object `value` leaves.
    let retain (value: string list) = [ yield! value; $"i32.const {Header.withInfo}"; "i32.sub"; $"call ${Helpers.retain}" ]
    // Resumes the frame in the local `frame`, leaving what its function gives.
    let resumeFrame (frame: string) = [ $"local.get {frame}"; $"local.get {frame}"; "i32.load"; $"call_indirect (type ${oneToOne})" ]
    // Gives up a block that has ended, or that nothing will resume: its function, and the block.
    let endBlock (block: string) =
        [ $"local.get {block}"; $"i32.load offset={blockFunction}"; $"call ${dropObject}"; $"local.get {block}"; $"call ${free}" ]
    // A frame of the runtime's own, with its resume entry, left for whoever resumes it, and the fields `fields` gives.
    let stopIn (resumeSlot: int) (fields: (int * string list) list) =
        [ $"i32.const {frameSize}"
          $"call ${alloc}"
          "local.tee $frame"
          $"i32.const {resumeSlot}"
          "i32.store"
          yield! fields |> List.collect (fun (offset, value) -> [ "local.get $frame"; yield! value; $"i32.store offset={offset}" ])
          "local.get $frame"
          $"global.set ${suspended}" ]
    [ [ $"(global ${Names.prompts} (mut i32) (i32.const 0))"
        $"(global ${Names.askedPrompt} (mut i32) (i32.const 0))"
        $"(global ${Names.askedResumes} (mut i32) (i32.const 0))"
        $"(global ${Names.asked} (mut i32) (i32.const 0))"
        $"(global ${Names.resumedWith} (mut i32) (i32.const 0))" ]
      // Runs the function `f` as a block under a new prompt, which it is called with.
      [ $"(func ${Names.handle} (param $f i32) (result i32) (local $block i32)"
        $"global.get ${Names.prompts}"
        "i32.const 1"
        "i32.add"
        $"global.set ${Names.prompts}"
        $"i32.const {blockSize}"
        $"call ${alloc}"
        "local.tee $block"
        $"global.get ${Names.prompts}"
        $"i32.store offset={blockPrompt}"
        "local.get $block"
        "local.get $f"
        $"i32.store offset={blockFunction}"
        "local.get $block"
        "i32.const 0"
        $"i32.store offset={blockFrame}"
        "local.get $block"
        "local.get $f"
        $"global.get ${Names.prompts}"
        "i64.extend_i32_u"
        "local.get $f"
        "i32.load"
        $"call_indirect (type ${blockType})"
        $"call ${Names.step}"
        ")" ]
      // The block `block` returned `r`: its answer, unless it stopped.
      [ $"(func ${Names.step} (param $block i32) (param $r i32) (result i32) (local $frame i32) (local $k i32) (local $t i32)"
        $"global.get ${suspending}"
        "i32.eqz"
        "if"
        yield! endBlock "$block"
        "local.get $r"
        "return"
        "end"
        $"global.get ${Names.asked}"
        "if (result i32)"
        $"global.get ${Names.askedPrompt}"
        "local.get $block"
        $"i32.load offset={blockPrompt}"
        "i32.eq"
        "else"
        "i32.const 0"
        "end"
        "if"
        // A capture for this block: the frames it stopped in are the continuation, which the function it asked with
        // is called with. A member that never resumes has its frames dropped, and the block ends there.
        "i32.const 0"
        $"global.set ${suspending}"
        $"global.get ${Names.asked}"
        "local.set $t"
        "i32.const 0"
        $"global.set ${Names.asked}"
        "i32.const 0"
        $"global.set ${Names.askedPrompt}"
        $"i32.const {continuationSize}"
        $"i32.const {continuationDropSlot}"
        $"call ${Helpers.newObject}"
        "local.tee $k"
        "i32.const 0"
        "i32.store"
        $"global.get ${Names.askedResumes}"
        "if"
        "local.get $block"
        $"global.get ${suspended}"
        $"i32.store offset={blockFrame}"
        "local.get $k"
        "local.get $block"
        $"i32.store offset={continuationBlock}"
        "else"
        $"global.get ${suspended}"
        $"call ${TaskLowering.Names.frameDrop}"
        yield! endBlock "$block"
        "local.get $k"
        "i32.const 0"
        $"i32.store offset={continuationBlock}"
        "end"
        "local.get $t"
        "local.get $k"
        "local.get $t"
        "i32.load"
        $"call_indirect (type ${twoToOne})"
        "local.set $r"
        // A handler that stopped keeps its function until it has carried on to its end.
        $"global.get ${suspending}"
        "if"
        yield! stopIn handlerResumeSlot [ frameFunction, [ "local.get $t" ]; frameChild, [ $"global.get ${suspended}" ] ]
        "i32.const 0"
        "return"
        "end"
        "local.get $t"
        $"call ${dropObject}"
        "local.get $r"
        "return"
        "end"
        // A stop for something else: the runner stops too, and carries the block on when it is resumed.
        yield! stopIn handleResumeSlot [ frameBlock, [ "local.get $block" ]; frameChild, [ $"global.get ${suspended}" ] ]
        "i32.const 0"
        ")" ]
      [ $"(func ${Names.handleResume} (param $frame i32) (result i32) (local $block i32) (local $child i32)"
        "local.get $frame"
        $"i32.load offset={frameBlock}"
        "local.set $block"
        "local.get $frame"
        $"i32.load offset={frameChild}"
        "local.set $child"
        "local.get $frame"
        $"call ${free}"
        "local.get $block"
        yield! resumeFrame "$child"
        $"call ${Names.step}"
        ")" ]
      [ $"(func ${Names.handleDrop} (param $frame i32) (local $block i32)"
        "local.get $frame"
        $"i32.load offset={frameChild}"
        $"call ${TaskLowering.Names.frameDrop}"
        "local.get $frame"
        $"i32.load offset={frameBlock}"
        "local.set $block"
        yield! endBlock "$block"
        "local.get $frame"
        $"call ${free}"
        ")" ]
      [ $"(func ${Names.handlerResume} (param $frame i32) (result i32) (local $child i32) (local $r i32)"
        "local.get $frame"
        $"i32.load offset={frameChild}"
        "local.set $child"
        yield! resumeFrame "$child"
        "local.set $r"
        $"global.get ${suspending}"
        "if"
        "local.get $frame"
        $"global.get ${suspended}"
        $"i32.store offset={frameChild}"
        "local.get $frame"
        $"global.set ${suspended}"
        "i32.const 0"
        "return"
        "end"
        "local.get $frame"
        $"i32.load offset={frameFunction}"
        $"call ${dropObject}"
        "local.get $frame"
        $"call ${free}"
        "local.get $r"
        ")" ]
      [ $"(func ${Names.handlerDrop} (param $frame i32)"
        "local.get $frame"
        $"i32.load offset={frameChild}"
        $"call ${TaskLowering.Names.frameDrop}"
        "local.get $frame"
        $"i32.load offset={frameFunction}"
        $"call ${dropObject}"
        "local.get $frame"
        $"call ${free}"
        ")" ]
      // Asks the block running under `prompt` to call `t` with the continuation, and stops. What it gives back is
      // read by no one: the capture's resume entry gives what the continuation is resumed with.
      [ $"(func ${Names.capture} (param $prompt i32) (param $resumes i32) (param $t i32) (result i32) (local $frame i32)"
        "local.get $prompt"
        $"global.set ${Names.askedPrompt}"
        "local.get $resumes"
        $"global.set ${Names.askedResumes}"
        "local.get $t"
        $"global.set ${Names.asked}"
        yield! stopIn captureResumeSlot []
        "i32.const 1"
        $"global.set ${suspending}"
        "i32.const 0"
        ")" ]
      [ $"(func ${Names.captureResume} (param $frame i32) (result i32) (local $value i32)"
        "local.get $frame"
        $"call ${free}"
        $"global.get ${Names.resumedWith}"
        "local.set $value"
        "i32.const 0"
        $"global.set ${Names.resumedWith}"
        "local.get $value"
        ")" ]
      // Resumes the continuation `k`, which can be (see `Names.resumable`), with `value`, and carries its block on.
      [ $"(func ${Names.resume} (param $k i32) (param $value i32) (result i32) (local $block i32) (local $frame i32)"
        "local.get $k"
        $"i32.load offset={continuationBlock}"
        "local.set $block"
        "local.get $k"
        "i32.const 0"
        $"i32.store offset={continuationBlock}"
        "local.get $value"
        $"global.set ${Names.resumedWith}"
        "local.get $block"
        $"i32.load offset={blockFrame}"
        "local.set $frame"
        "local.get $block"
        "i32.const 0"
        $"i32.store offset={blockFrame}"
        "local.get $block"
        yield! resumeFrame "$frame"
        $"call ${Names.step}"
        ")" ]
      if copying then
          // A block like `block`, to run a copy of its frames under: its prompt, and its function once more.
          let blockLike (block: string) (copy: string) =
              [ $"i32.const {blockSize}"
                $"call ${alloc}"
                $"local.tee {copy}"
                $"local.get {block}"
                $"i32.load offset={blockPrompt}"
                $"i32.store offset={blockPrompt}"
                $"local.get {copy}"
                $"local.get {block}"
                $"i32.load offset={blockFunction}"
                $"i32.store offset={blockFunction}"
                $"local.get {copy}"
                "i32.const 0"
                $"i32.store offset={blockFrame}"
                yield! retain [ $"local.get {block}"; $"i32.load offset={blockFunction}" ] ]
          // Resumes the continuation `k`, which may be resumed again, with `value`: in place when this call holds the
          // only reference to it, since nothing can resume it after, and otherwise a copy of its frames.
          [ $"(func ${Names.resumeAgain} (param $k i32) (param $value i32) (result i32) (local $block i32) (local $frame i32) (local $copy i32)"
            "local.get $k"
            $"i32.load offset={continuationBlock}"
            "local.set $block"
            "local.get $k"
            $"i32.const {Header.withInfo}"
            "i32.sub"
            "i32.load"
            "i32.const 1"
            "i32.eq"
            "if"
            "local.get $k"
            "i32.const 0"
            $"i32.store offset={continuationBlock}"
            "local.get $block"
            $"i32.load offset={blockFrame}"
            "local.set $frame"
            "local.get $block"
            "i32.const 0"
            $"i32.store offset={blockFrame}"
            "else"
            "local.get $block"
            $"i32.load offset={blockFrame}"
            $"call ${TaskLowering.Names.frameCopy}"
            "local.set $frame"
            yield! blockLike "$block" "$copy"
            "local.get $copy"
            "local.set $block"
            "end"
            "local.get $k"
            $"call ${dropObject}"
            "local.get $value"
            $"global.set ${Names.resumedWith}"
            "local.get $block"
            yield! resumeFrame "$frame"
            $"call ${Names.step}"
            ")" ]
          [ $"(func ${Names.handleCopy} (param $frame i32) (result i32) (local $copy i32) (local $block i32) (local $new i32)"
            $"i32.const {frameSize}"
            $"call ${alloc}"
            "local.tee $copy"
            "local.get $frame"
            "i32.load"
            "i32.store"
            "local.get $frame"
            $"i32.load offset={frameBlock}"
            "local.set $block"
            yield! blockLike "$block" "$new"
            "local.get $copy"
            "local.get $new"
            $"i32.store offset={frameBlock}"
            "local.get $copy"
            "local.get $frame"
            $"i32.load offset={frameChild}"
            $"call ${TaskLowering.Names.frameCopy}"
            $"i32.store offset={frameChild}"
            "local.get $copy"
            ")" ]
          [ $"(func ${Names.handlerCopy} (param $frame i32) (result i32) (local $copy i32)"
            $"i32.const {frameSize}"
            $"call ${alloc}"
            "local.tee $copy"
            "local.get $frame"
            "i32.load"
            "i32.store"
            "local.get $copy"
            "local.get $frame"
            $"i32.load offset={frameFunction}"
            $"i32.store offset={frameFunction}"
            yield! retain [ "local.get $frame"; $"i32.load offset={frameFunction}" ]
            "local.get $copy"
            "local.get $frame"
            $"i32.load offset={frameChild}"
            $"call ${TaskLowering.Names.frameCopy}"
            $"i32.store offset={frameChild}"
            "local.get $copy"
            ")" ]
      [ $"(func ${Names.resumable} (param $k i32) (result i32)"
        "local.get $k"
        $"i32.load offset={continuationBlock}"
        "i32.const 0"
        "i32.ne"
        ")" ]
      // A continuation dropped before it was resumed drops the frames it holds, and its block ends.
      [ $"(func ${Names.continuationDrop} (param $k i32) (result i32) (local $block i32)"
        "local.get $k"
        $"i32.load offset={continuationBlock}"
        "local.tee $block"
        "if"
        "local.get $block"
        $"i32.load offset={blockFrame}"
        $"call ${TaskLowering.Names.frameDrop}"
        yield! endBlock "$block"
        "end"
        "i32.const 0"
        ")" ] ]
    |> List.map (fun code ->
        match code with
        | header :: rest when header.StartsWith "(func" -> "  " + header + "\n" + (rest |> List.map (fun line -> "    " + line) |> String.concat "\n")
        | lines -> lines |> List.map (fun line -> "  " + line) |> String.concat "\n")
