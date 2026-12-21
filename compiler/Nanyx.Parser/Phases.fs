/// How long a command spends in each phase of its work, for `--timings` to say where its time went. Nothing is timed
/// until a command asks (`start`), so a command that doesn't pays one check of a flag at each phase.
///
/// A phase's time is its own: the time of a phase started inside it is taken off it, so reading the standard library
/// for a module's check is the library's time, not the check's. Each thread keeps the phase it is in. A thread that
/// runs its work on another and waits for it (`Nanyx.LargeStack.run`) hands that thread its phase and is not timed
/// while it waits. One that starts several to work at once (`Nanyx.LargeStack.start`) stays in its phase while it
/// waits for them, and they are not timed: the phase's time is how long the command waited, whatever each thread did
/// meanwhile. So the phases never add up to more than the command took.
///
/// A phase is made of steps (`step`), each named where it is done: lowering, each pass over the lowered program,
/// writing the text, and so on. A thread is in one step at a time, the innermost it has entered, so a step's time is
/// its own too, and a phase's steps add up to no more than the phase. A step that a thread enters inside another phase,
/// as reading a library module is inside a check, is that phase's.
module Nanyx.Phases

open System
open System.Diagnostics
open System.Threading

/// A phase of a command's work.
type Phase =
    /// Reading the manifests, the lockfile and the packages of what is built.
    | Packages
    /// Reading checked modules from the checked library, or a package's checked file.
    | Library
    | Parsing
    /// Checking modules: resolving their imports and names, and inferring their types.
    | Checking
    | Linting
    /// Lowering the program and writing it out as WebAssembly.
    | Emitting
    /// Compiling the WebAssembly for this machine and running it.
    | Running

/// Every phase, in the order a command reaches them.
let all = [ Packages; Library; Parsing; Checking; Linting; Emitting; Running ]

let private indexOf (phase: Phase) = List.findIndex ((=) phase) all

/// The stopwatch ticks spent in each phase since `start`, by its place in `all`.
let private totals: int64[] = Array.zeroCreate all.Length

/// How many steps a command may name: more than the compiler has.
let private mostSteps = 256

/// The steps named so far, by number, from 1: a step's number is its place here and one more.
let private stepNames = Collections.Generic.List<string>()

/// The stopwatch ticks spent in each step of each phase since `start`, by the phase's place in `all` and the step's number.
let private stepTotals: int64[] = Array.zeroCreate (all.Length * mostSteps)

/// The number of the step `name`, which it is given the first time it is asked for; 0 once there are too many.
let private stepNumber (name: string) : int =
    lock stepNames (fun () ->
        match stepNames.IndexOf name with
        | -1 when stepNames.Count + 1 >= mostSteps -> 0
        | -1 ->
            stepNames.Add name
            stepNames.Count
        | index -> index + 1)

let mutable private timing = false

/// The phase a thread is in, as its place in `all` and one more, 0 for none, or -1 for a thread that isn't timed, and
/// when it was last charged for it.
[<AbstractClass; Sealed>]
type private OnThread private () =
    [<ThreadStatic; DefaultValue>]
    static val mutable private phase: int

    [<ThreadStatic; DefaultValue>]
    static val mutable private since: int64

    [<ThreadStatic; DefaultValue>]
    static val mutable private step: int

    /// The step the thread is in, by number, or 0 for none.
    static member Step
        with get () = OnThread.step
        and set (value: int) = OnThread.step <- value

    static member Phase
        with get () = OnThread.phase
        and set (value: int) = OnThread.phase <- value

    static member Since
        with get () = OnThread.since
        and set (value: int64) = OnThread.since <- value

/// Adds the time since this thread was last charged to the phase it is in.
let private charge () =
    let now = Stopwatch.GetTimestamp()
    if OnThread.Phase > 0 then
        Interlocked.Add(&totals[OnThread.Phase - 1], now - OnThread.Since) |> ignore
        if OnThread.Step > 0 then
            Interlocked.Add(&stepTotals[(OnThread.Phase - 1) * mostSteps + OnThread.Step], now - OnThread.Since) |> ignore
    OnThread.Since <- now

/// A thread's phase and step as one number, for `leave` and `resume` to put back: a thread that isn't timed is -1.
let private held () : int = if OnThread.Phase < 0 then -1 else OnThread.Phase ||| (OnThread.Step <<< 8)

/// Puts this thread in the phase and step `held` gave.
let private restore (kept: int) =
    if kept < 0 then
        OnThread.Phase <- -1
        OnThread.Step <- 0
    else
        OnThread.Phase <- kept &&& 0xFF
        OnThread.Step <- kept >>> 8

/// Puts this thread in `phase`, and gives the phase it was in, for `leave`: for work that can't be given to `time` as
/// a function.
let enter (phase: Phase) : int =
    if not timing || OnThread.Phase < 0 then
        held ()
    else
        charge ()
        let outer = held ()
        OnThread.Phase <- indexOf phase + 1
        // The step it was in is the phase's it was in: this phase's steps start from none.
        OnThread.Step <- 0
        outer

/// Puts this thread back in the phase, and the step, `enter` gave.
let leave (outer: int) =
    if timing && outer >= 0 then
        charge ()
        restore outer

/// Runs `action` as the step `name` of the phase this thread is in: its time is the step's, and not that of the step
/// it was started in. Outside a phase, on a thread that isn't timed, or when nothing is timed, it only runs `action`.
let step (name: string) (action: unit -> 'T) : 'T =
    if not timing || OnThread.Phase <= 0 then
        action ()
    else
        charge ()
        let outer = OnThread.Step
        OnThread.Step <- stepNumber name
        try action ()
        finally
            charge ()
            OnThread.Step <- outer

/// Runs `action` as part of `phase`: its time is the phase's, and not that of the phase it was started in.
let time (phase: Phase) (action: unit -> 'T) : 'T =
    if not timing then
        action ()
    else
        let outer = enter phase
        try action ()
        finally leave outer

/// Puts this thread in the step `name` from here on, until the step or the phase it is in ends: for a long piece of
/// work whose stages follow one another and can't each be given to `step` as a function.
let nextStep (name: string) =
    if timing && OnThread.Phase > 0 then
        charge ()
        OnThread.Step <- stepNumber name

/// Leaves this thread, one of several started to work at once, out of the timing: the thread that waits for them is
/// timed.
let untimed () = OnThread.Phase <- -1

/// Stops timing this thread, which is about to wait for threads it starts, and gives the phase it was in, for
/// `resume`.
let pause () : int =
    if not timing || OnThread.Phase < 0 then
        held ()
    else
        charge ()
        let kept = held ()
        OnThread.Phase <- 0
        OnThread.Step <- 0
        kept

/// Puts this thread in the phase, and the step, `pause` gave, on the thread that paused or on one it started.
let resume (phase: int) =
    if phase < 0 then
        restore phase
    elif timing then
        charge ()
        restore phase

/// Starts timing the phases of a command, from nothing.
let start () =
    Array.Clear totals
    Array.Clear stepTotals
    OnThread.Phase <- 0
    OnThread.Step <- 0
    timing <- true

/// Whether a command's phases are being timed.
let isTiming () = timing

/// Stops timing, and gives the time spent in each phase that had any, in the order of `all`.
let stop () : (Phase * TimeSpan) list =
    charge ()
    timing <- false
    all
    |> List.mapi (fun index phase -> phase, Stopwatch.GetElapsedTime(0L, Volatile.Read(&totals[index])))
    |> List.filter (fun (_, spent) -> spent > TimeSpan.Zero)

/// The time spent in each step of each phase since the last `start`, for the steps that had any, in the order of
/// `all` and then the order the steps were first named in. Read once the timing has stopped.
let steps () : (Phase * string * TimeSpan) list =
    let names = lock stepNames (fun () -> List.ofSeq stepNames)
    [ for index, phase in List.indexed all do
          for number, name in names |> List.mapi (fun at name -> at + 1, name) do
              let ticks = Volatile.Read(&stepTotals[index * mostSteps + number])
              if ticks > 0L then yield phase, name, Stopwatch.GetElapsedTime(0L, ticks) ]
