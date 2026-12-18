namespace Nanyx.Runtime

open System
open System.Text
open Wasmtime

/// One recorded step of a browser app's timeline, run under the debugger rather than in a page (`nanyx run --debug
/// --step`): the runtime gives the browser host's program its imports, `nanyx:browser`, as the runner's worker does, but
/// with no page. The host is told, as what a reload carried, to debug the step (`(mode=#debug,step=…)`): it reads the
/// model before the step and the step's message, each as `browser.carry` wrote it, calls `update` once with them, and
/// ends. Its `Random`, `Clock` and `Http` are answered from what the step recorded, in order, as the worker answers a
/// replayed step (see `nanyx-worker.js`); the first call the step doesn't have stops the program as a replay that
/// diverged (NYX0321), so that it runs the same each time, and the debugger can step back in it by running it again.
module BrowserStep =
    /// The module the browser host's imports are in.
    let private browser = "nanyx:browser"

    /// The text the host is given to debug `step`, what the page's `carry` command answered: the model before the step,
    /// its message, and what its effects were answered with.
    let carriedFor (step: string) = $"(mode=#debug,step={step.Trim()})"

    /// What the step recorded its effects answered with, in order, each a list of strings: `["random", bits]`,
    /// `["now", milliseconds]`, `["ticks", milliseconds]` and `["http", "METHOD url", kind, answer]`, the answer's bytes in
    /// base64 (see the worker).
    let private parseAnswers (json: string) : string list list =
        try Text.Json.JsonSerializer.Deserialize<string list list> json |> Option.ofObj |> Option.defaultValue [] with _ -> []

    /// Defines `nanyx:browser` in `linker` for the host to debug `step`, writing what it tells the page to `note`.
    let define (step: string) (note: string -> unit) (linker: Linker) =
        let text (memory: Memory) (address: int) (length: int) = Encoding.UTF8.GetString(memory.GetSpan(int64 address, length))
        let write (memory: Memory) (address: int) (bytes: byte array) = bytes.CopyTo(memory.GetSpan(int64 address, bytes.Length))
        // The text the host takes next, and the answers left to give while the step is replayed.
        let mutable kept = ""
        let keep (value: string) =
            kept <- value
            Encoding.UTF8.GetByteCount kept
        let mutable replay: string list list option = None
        // The answer the next call of `kind` is given, which must be the step's next; else the program stops there.
        let replayed (kind: string) (call: string) (matches: string list -> bool) =
            match replay with
            | Some (next :: rest) when next.Head = kind && matches next ->
                replay <- Some rest
                next
            | Some [] -> raise (Recording.ReplayDiverged($"{call} is past what the step recorded", None))
            | Some (next :: _) ->
                let recorded = String.Join(" ", next |> List.truncate 2)
                raise (Recording.ReplayDiverged($"{call} is not what the step recorded next, {recorded}", None))
            | None -> raise (Recording.ReplayDiverged($"{call} is outside the step's update", None))
        // The requests the program sent, by number, each with its answer and its kind, and the one it is reading.
        let requests = Collections.Generic.Dictionary<int, int * byte array>()
        let mutable sent = 0
        let mutable reading: byte array = [||]
        let ignore2 = Action<int, int>(fun _ _ -> ())
        linker.DefineFunction(browser, "render", ignore2)
        // Nothing comes from a page: a wait gives back at once, and there is no event, task or command.
        linker.DefineFunction(browser, "wait", Action<int>(ignore))
        linker.DefineFunction(browser, "nextEvent", Func<int>(fun () -> -1))
        linker.DefineFunction(browser, "eventScope", Func<int>(fun () -> 0))
        linker.DefineFunction(browser, "eventTextLength", Func<int>(fun () -> 0))
        linker.DefineFunction(browser, "takeEventText", Action<int>(ignore))
        linker.DefineFunction(browser, "taskFinished", Action<int>(ignore))
        linker.DefineFunction(browser, "finishedTask", Func<int>(fun () -> -1))
        linker.DefineFunction(
            browser,
            "fetchStart",
            CallerFunc<int, int, int>(fun caller address length ->
                let lines = (text (caller.GetMemory "memory") address length).Split('\n')
                let line = $"{lines.[0]} {lines.[1]}"
                let answer = replayed "http" $"Http {line}" (fun next -> next.Length >= 4 && next.[1] = line)
                let request = sent
                sent <- sent + 1
                let bytes = try Convert.FromBase64String answer.[3] with :? FormatException -> [||]
                requests[request] <- ((match Int32.TryParse answer.[2] with | true, kind -> kind | _ -> 0), bytes)
                request)
        )
        linker.DefineFunction(
            browser,
            "fetchPoll",
            CallerFunc<int, int, int>(fun caller request kindAt ->
                match requests.TryGetValue request with
                | true, (kind, answer) ->
                    reading <- answer
                    requests.Remove request |> ignore
                    write (caller.GetMemory "memory") kindAt (BitConverter.GetBytes kind)
                    answer.Length
                | _ -> -1)
        )
        linker.DefineFunction(browser, "fetchForget", Action<int>(requests.Remove >> ignore))
        linker.DefineFunction(browser, "fetchReceive", CallerAction<int>(fun caller address -> write (caller.GetMemory "memory") address reading))
        // In development, so that the host reads what it is carried: the step to debug.
        linker.DefineFunction(browser, "development", Func<int>(fun () -> 1))
        linker.DefineFunction(browser, "nextCommand", Func<int>(fun () -> -1))
        linker.DefineFunction(browser, "commandStep", Func<int>(fun () -> 0))
        linker.DefineFunction(browser, "answerCommand", ignore2)
        linker.DefineFunction(browser, "note", CallerAction<int, int>(fun caller address length -> note (text (caller.GetMemory "memory") address length)))
        linker.DefineFunction(browser, "paused", Action<int>(ignore))
        linker.DefineFunction(browser, "answersBegin", Action(ignore))
        linker.DefineFunction(browser, "answered", ignore2)
        linker.DefineFunction(browser, "answersEnd", Func<int>(fun () -> keep ""))
        linker.DefineFunction(browser, "rawAnswers", Func<int>(fun () -> keep "[]"))
        linker.DefineFunction(browser, "takeKept", CallerAction<int>(fun caller address -> write (caller.GetMemory "memory") address (Encoding.UTF8.GetBytes kept)))
        linker.DefineFunction(browser, "carried", Func<int>(fun () -> keep (carriedFor step)))
        linker.DefineFunction(browser, "replayBegin", CallerAction<int, int>(fun caller address length -> replay <- Some (parseAnswers (text (caller.GetMemory "memory") address length))))
        linker.DefineFunction(
            browser,
            "replayEnd",
            Func<int>(fun () ->
                replay <- None
                keep "")
        )
        linker.DefineFunction(browser, "replaying", Func<int>(fun () -> if replay.IsSome then 1 else 0))
        linker.DefineFunction(browser, "reloaded", CallerAction<int, int>(fun caller address length -> note (text (caller.GetMemory "memory") address length)))
        let answer (kind: string) (call: string) = int64 (replayed kind call (fun _ -> true)).[1]
        linker.DefineFunction(browser, "randomBits", Func<int64>(fun () -> answer "random" "Random.bits()"))
        linker.DefineFunction(browser, "now", Func<int64>(fun () -> answer "now" "Clock.now()"))
        linker.DefineFunction(browser, "clockTicks", Func<int64>(fun () -> answer "ticks" "Clock.ticks()"))
        linker.DefineFunction(browser, "ticks", Func<int64>(fun () -> 0L))

    /// Runs the step `step` of a browser app built with its start exported as `start` and with debug probes, `wasm`, with
    /// its probes answered by `listener`, and what the host tells the page written to the program's stderr through `note`.
    let runListening (io: ProgramIo) (wasm: byte array) (start: string) (step: string) (note: string -> unit) (listener: IProbeListener) : Result<unit, RunError> =
        WasmRunner.runListeningWith (define step note) io [ "nanyx" ] [] wasm start listener
