/// How long a command spends in each phase of its work, for `--timings` to say where its time went. Nothing is timed
/// until a command asks (`start`), so a command that doesn't pays one check of a flag at each phase.
///
/// A phase's time is its own: the time of a phase started inside it is taken off it, so reading the standard library
/// for a module's check is the library's time, not the check's. Each thread keeps the phase it is in. A thread that
/// runs its work on another and waits for it (`Nanyx.LargeStack.run`) hands that thread its phase and is not timed
/// while it waits. One that starts several to work at once (`Nanyx.LargeStack.start`) stays in its phase while it
/// waits for them, and they are not timed: the phase's time is how long the command waited, whatever each thread did
/// meanwhile. So the phases never add up to more than the command took.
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

let mutable private timing = false

/// The phase a thread is in, as its place in `all` and one more, 0 for none, or -1 for a thread that isn't timed, and
/// when it was last charged for it.
[<AbstractClass; Sealed>]
type private OnThread private () =
    [<ThreadStatic; DefaultValue>]
    static val mutable private phase: int

    [<ThreadStatic; DefaultValue>]
    static val mutable private since: int64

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
    OnThread.Since <- now

/// Puts this thread in `phase`, and gives the phase it was in, for `leave`: for work that can't be given to `time` as
/// a function.
let enter (phase: Phase) : int =
    if not timing || OnThread.Phase < 0 then
        OnThread.Phase
    else
        charge ()
        let outer = OnThread.Phase
        OnThread.Phase <- indexOf phase + 1
        outer

/// Puts this thread back in the phase `enter` gave.
let leave (outer: int) =
    if timing && outer >= 0 then
        charge ()
        OnThread.Phase <- outer

/// Runs `action` as part of `phase`: its time is the phase's, and not that of the phase it was started in.
let time (phase: Phase) (action: unit -> 'T) : 'T =
    if not timing then
        action ()
    else
        let outer = enter phase
        try action ()
        finally leave outer

/// Leaves this thread, one of several started to work at once, out of the timing: the thread that waits for them is
/// timed.
let untimed () = OnThread.Phase <- -1

/// Stops timing this thread, which is about to wait for threads it starts, and gives the phase it was in, for
/// `resume`.
let pause () : int =
    if not timing || OnThread.Phase < 0 then
        OnThread.Phase
    else
        charge ()
        let phase = OnThread.Phase
        OnThread.Phase <- 0
        phase

/// Puts this thread in the phase `pause` gave, on the thread that paused or on one it started.
let resume (phase: int) =
    if phase < 0 then
        OnThread.Phase <- phase
    elif timing then
        charge ()
        OnThread.Phase <- phase

/// Starts timing the phases of a command, from nothing.
let start () =
    Array.Clear totals
    OnThread.Phase <- 0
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
