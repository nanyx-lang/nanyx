/// Running work that recurses once per level of the code it reads: the checker and the WebAssembly backend once per
/// operator of a chain, the formatter's comparison once per node. Generated code can nest
/// thousands deep, more than the main thread's 1 MB stack holds, and a stack overflow cannot be caught.
module Nanyx.LargeStack

/// The stack `run` gives its work, reserved but only committed as it is used. The checker takes about 28 KB of it for
/// each operator of a chain in a Debug build (much less in Release), so this holds a chain of 10,000 with room over.
let private size = 1024 * 1024 * 1024

/// Runs `action` on a thread with a stack of `stackSize` bytes, waiting for it, and gives its result or raises what it
/// raised, with the stack it raised it with. The thread is in the phase this one is in, which isn't timed while it waits
/// (see `Nanyx.Phases`).
let runWithStack (stackSize: int) (action: unit -> 'T) : 'T =
    let mutable result = Unchecked.defaultof<'T>
    let mutable error: exn option = None
    let phase = Nanyx.Phases.pause ()
    let thread =
        System.Threading.Thread(
            (fun () ->
                Nanyx.Phases.resume phase
                try
                    try result <- action ()
                    with ex -> error <- Some ex
                finally Nanyx.Phases.pause () |> ignore),
            stackSize)
    thread.Start()
    thread.Join()
    Nanyx.Phases.resume phase
    match error with
    // Raised again with the stack it was thrown with, which names where in the work it failed.
    | Some ex ->
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw()
        result
    | None -> result

/// Runs `action` on a thread with a large stack, waiting for it, and gives its result or raises what it raised. In the
/// browser, which runs .NET on one thread, it runs `action` on the calling thread, whose stack is the runtime's.
let run (action: unit -> 'T) : 'T = if System.OperatingSystem.IsBrowser() then action () else runWithStack size action

/// Starts `action` on a thread of its own with the stack `run` gives its work, without waiting for it: for work that
/// recurses as deeply and runs several at once (see `ParallelChecks`). `action` must not raise. The thread isn't
/// timed: the one that waits for it is (see `Nanyx.Phases`).
let start (action: unit -> unit) : System.Threading.Thread =
    let untimed () =
        Nanyx.Phases.untimed ()
        action ()
    let thread = System.Threading.Thread(untimed, size)
    thread.IsBackground <- true
    thread.Start()
    thread

/// Runs `job` on each of `count` threads with a large stack, and waits for them all. `job` must not raise.
let onThreads (count: int) (job: unit -> unit) =
    [ for _ in 1 .. count -> start job ] |> List.iter _.Join()

/// Runs `job` on each index below `count`, on as many threads as the machine has processors, and no more than there
/// are indexes, each with a large stack and taking the next index until none is left, and waits for them all. `job`
/// must not raise.
let forEachIndex (count: int) (job: int -> unit) =
    let next = [| -1 |]
    onThreads (min count System.Environment.ProcessorCount) (fun () ->
        let mutable going = true
        while going do
            let index = System.Threading.Interlocked.Increment &next[0]
            if index >= count then going <- false else job index)
