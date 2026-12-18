/// The page the browser host's tests run an app in: `nanyx build` builds it, and `runPage` runs the module as the
/// runner's worker does, giving it the host's imports, `nanyx:browser`, against a page of the test's own, whose clock
/// is made up.
module internal TranspilerWasmTests.Features.Hosts.BrowserPage

open System
open System.IO
open System.Text
open Xunit
open Wasmtime
open NyxCompiler
open TranspilerWasmTestHelpers

/// `main` built under the browser host by `nanyx build`, as the package `app` in `directory`: the directory it wrote.
let build (directory: TempDirectory) (main: string) =
    directory.Write
        "app/app.nyxp"
        $"""(
  package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"])
  host = (package = "nanyx.browser.host", from = #version("{Toolchain.version}"))
  dependencies = [(package = "nanyx.http", from = #version("{Toolchain.version}"))]
)
"""
    directory.Write "app/src/main.nyx" main
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build" ]
    Assert.True((0 = built.ExitCode), built.StandardOutput + built.StandardError)
    Path.Combine(directory.Path, "app", "out")

/// A page's event: when it fires, in milliseconds from the start, the number of the handler that fired, the scope it is
/// numbered in (0 outside every lazy part of the view, else the part's), and its text.
type PageEvent = { At: int64; Handler: int; Scope: int; Text: string }

/// What the page's `fetch` answers a request for a URL with: how many milliseconds after it is sent, and the
/// response's status and body.
type Answer = { After: int64; Status: int; Body: string }

/// A command of the page's to the app's timeline, in development: when it is given, its number and its step (see the
/// host's `Command`).
type PageCommand = { When: int64; Code: int; Step: int }

/// What a run of the page gives: the views the program rendered, each with the time it was drawn, its answers to the
/// page's commands, in order, each with the time it was given, what it told the page to write to its console, what it
/// said its reload did, and how many times it drew a random number.
type PageRun =
    { Views: (int64 * string) list
      Answers: (int64 * string) list
      Notes: string list
      Reloads: string list
      Draws: int }

/// Runs the module `app.wasm` in `out`, as the runner's worker does, with a page whose clock is made up: it moves only
/// when the program waits, to the next thing due, an event of `events`, a command of `commands`, an answer `answers`
/// gives to a request, or the end of the program's timeout. The page is in development, which keeps a timeline, when
/// `commands` has any or it `carried` what the last build wrote, `(mode=#same,saved=…)`, for the program to start from.
/// The program is ended once it waits with nothing left to come.
let runPageCarrying (carried: string option) (events: PageEvent list) (commands: PageCommand list) (answers: string -> Answer) (out: string) =
    Nanyx.Runtime.ProgramStack.run <| fun () ->
        use engine = Nanyx.Runtime.ProgramStack.engine id
        use program = Module.FromFile(engine, Path.Combine(out, "app.wasm"))
        use linker = new Linker(engine)
        use store = new Store(engine)
        store.SetWasiConfiguration(WasiConfiguration())
        linker.DefineWasi()
        let views = ResizeArray<int64 * string>()
        let given = ResizeArray<int64 * string>()
        let notes = ResizeArray<string>()
        let mutable now = 0L
        let mutable pending = events |> List.sortBy _.At
        let mutable waiting = commands |> List.sortBy _.When
        let mutable step = 0
        let mutable paused = false
        let mutable text = ""
        let mutable scope = 0
        // The requests the program sent, by number, each with when its answer is due and what it is, and the tasks
        // `later` started that have finished.
        let requests = Collections.Generic.Dictionary<int, int64 * string>()
        let finished = Collections.Generic.Queue<int>()
        let mutable sent = 0
        let mutable reading = ""
        let browser = "nanyx:browser"
        linker.DefineFunction(
            browser,
            "render",
            CallerAction<int, int>(fun caller address length ->
                views.Add(now, Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 address, length))))
        )
        linker.DefineFunction(
            browser,
            "wait",
            Action<int>(fun timeout ->
                // A task that has finished is held while the app is paused, as the worker holds it.
                if finished.Count = 0 || paused then
                    let due =
                        [ yield! pending |> List.map _.At
                          yield! waiting |> List.map _.When
                          yield! requests.Values |> Seq.map fst
                          if timeout >= 0 then now + int64 timeout ]
                        |> List.filter (fun at -> at > now)
                    match due with
                    | [] when (pending.IsEmpty || paused) && waiting.IsEmpty && requests.Count = 0 -> raise (InvalidOperationException "The page has no more events")
                    | [] -> ()
                    | due -> now <- List.min due)
        )
        linker.DefineFunction(
            browser,
            "nextEvent",
            Func<int>(fun () ->
                match pending with
                | event :: rest when event.At <= now ->
                    pending <- rest
                    text <- event.Text
                    scope <- event.Scope
                    event.Handler
                | _ -> -1)
        )
        linker.DefineFunction(browser, "eventScope", Func<int>(fun () -> scope))
        linker.DefineFunction(browser, "eventTextLength", Func<int>(fun () -> Encoding.UTF8.GetByteCount text))
        linker.DefineFunction(
            browser,
            "takeEventText",
            CallerAction<int>(fun caller address ->
                let bytes = Encoding.UTF8.GetBytes text
                bytes.CopyTo((caller.GetMemory "memory").GetSpan(int64 address, bytes.Length)))
        )
        // What the effects answered with while `update` runs, as the worker keeps them for a replay, and, while a step is
        // replayed, the answers left to give and where the new code first asked for one they don't have.
        let mutable answering = false
        let raw = ResizeArray<string list>()
        let mutable replay: string list list option = None
        let mutable divergence = ""
        let replayed (kind: string) (call: string) (matches: string list -> bool) =
            match replay with
            | Some (next :: rest) when divergence = "" && next.Head = kind && matches next ->
                replay <- Some rest
                Some next
            | Some left when divergence = "" ->
                divergence <- (if left.IsEmpty then $"{call} is past the recording" else $"{call} differs")
                replay <- None
                None
            | _ -> None
        let recorded (kind: string) (value: string) = if answering then raw.Add [ kind; value ]
        let mutable draws = 0
        let reloads = ResizeArray<string>()
        linker.DefineFunction(browser, "taskFinished", Action<int>(finished.Enqueue))
        linker.DefineFunction(browser, "finishedTask", Func<int>(fun () -> if finished.Count = 0 then -1 else finished.Dequeue()))
        linker.DefineFunction(
            browser,
            "fetchStart",
            CallerFunc<int, int, int>(fun caller address length ->
                let wire = Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 address, length))
                let lines = wire.Split('\n')
                let line = $"{lines.[0]} {lines.[1]}"
                let request = sent
                sent <- sent + 1
                match replayed "http" $"Http {line}" (fun next -> next.[1] = line) with
                | Some next -> requests[request] <- (now, Encoding.UTF8.GetString(Convert.FromBase64String next.[3]))
                | None ->
                    let answer = answers lines.[1]
                    requests[request] <- (now + answer.After, $"{answer.Status}\n0\n{answer.Body}")
                if answering then raw.Add [ "http"; line; "0" ]
                request)
        )
        linker.DefineFunction(
            browser,
            "fetchPoll",
            CallerFunc<int, int, int>(fun caller request kind ->
                match requests.TryGetValue request with
                | true, (due, answer) when due <= now ->
                    reading <- answer
                    requests.Remove request |> ignore
                    BitConverter.GetBytes(0).CopyTo((caller.GetMemory "memory").GetSpan(int64 kind, 4))
                    Encoding.UTF8.GetByteCount answer
                | _ -> -1)
        )
        linker.DefineFunction(browser, "fetchForget", Action<int>(requests.Remove >> ignore))
        linker.DefineFunction(
            browser,
            "fetchReceive",
            CallerAction<int>(fun caller address ->
                let bytes = Encoding.UTF8.GetBytes reading
                bytes.CopyTo((caller.GetMemory "memory").GetSpan(int64 address, bytes.Length))
                // The answer goes with the request it was the answer to, whose line was kept when it was sent.
                match raw |> Seq.tryFindIndexBack (fun entry -> entry.Head = "http" && entry.Length = 3) with
                | Some index when answering -> raw[index] <- raw[index] @ [ Convert.ToBase64String bytes ]
                | _ -> ())
        )
        linker.DefineFunction(browser, "development", Func<int>(fun () -> if commands.IsEmpty && carried.IsNone then 0 else 1))
        linker.DefineFunction(
            browser,
            "nextCommand",
            Func<int>(fun () ->
                match waiting with
                | command :: rest when command.When <= now ->
                    waiting <- rest
                    step <- command.Step
                    command.Code
                | _ -> -1)
        )
        linker.DefineFunction(browser, "commandStep", Func<int>(fun () -> step))
        linker.DefineFunction(
            browser,
            "answerCommand",
            CallerAction<int, int>(fun caller address length ->
                given.Add(now, Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 address, length))))
        )
        linker.DefineFunction(
            browser,
            "note",
            CallerAction<int, int>(fun caller address length ->
                notes.Add(Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 address, length))))
        )
        linker.DefineFunction(browser, "paused", Action<int>(fun flag -> paused <- flag <> 0))
        // What the host's effects answered with while `update` runs, kept between `answersBegin` and `answersEnd`, and
        // the text the host takes next.
        let told = ResizeArray<string>()
        let mutable kept = ""
        let keep (text: string) =
            kept <- text
            Encoding.UTF8.GetByteCount kept
        linker.DefineFunction(
            browser,
            "answersBegin",
            Action(fun () ->
                answering <- true
                told.Clear()
                raw.Clear())
        )
        linker.DefineFunction(
            browser,
            "answered",
            CallerAction<int, int>(fun caller address length ->
                if answering then told.Add(Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 address, length))))
        )
        linker.DefineFunction(
            browser,
            "answersEnd",
            Func<int>(fun () ->
                answering <- false
                keep (String.Join("\n", told)))
        )
        linker.DefineFunction(browser, "rawAnswers", Func<int>(fun () -> keep (Text.Json.JsonSerializer.Serialize raw)))
        linker.DefineFunction(
            browser,
            "takeKept",
            CallerAction<int>(fun caller address ->
                let bytes = Encoding.UTF8.GetBytes kept
                bytes.CopyTo((caller.GetMemory "memory").GetSpan(int64 address, bytes.Length)))
        )
        linker.DefineFunction(browser, "carried", Func<int>(fun () -> match carried with Some text -> keep text | None -> -1))
        linker.DefineFunction(
            browser,
            "replayBegin",
            CallerAction<int, int>(fun caller address length ->
                replay <- Some (Text.Json.JsonSerializer.Deserialize<string list list>(Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 address, length))))
                divergence <- "")
        )
        linker.DefineFunction(
            browser,
            "replayEnd",
            Func<int>(fun () ->
                replay <- None
                keep divergence)
        )
        linker.DefineFunction(browser, "replaying", Func<int>(fun () -> if replay.IsSome && divergence = "" then 1 else 0))
        linker.DefineFunction(browser, "reloaded", CallerAction<int, int>(fun caller address length -> reloads.Add(Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 address, length)))))
        // A drawn number is 4, as many times as it is drawn, and the clock reads the page's time.
        let answer (kind: string) (call: string) (live: unit -> int64) =
            let value =
                match replayed kind call (fun _ -> true) with
                | Some next -> int64 next.[1]
                | None -> live ()
            recorded kind (string value)
            value
        linker.DefineFunction(browser, "randomBits", Func<int64>(fun () -> answer "random" "Random.bits()" (fun () -> draws <- draws + 1; 4L)))
        linker.DefineFunction(browser, "now", Func<int64>(fun () -> answer "now" "Clock.now()" (fun () -> now)))
        linker.DefineFunction(browser, "clockTicks", Func<int64>(fun () -> answer "ticks" "Clock.ticks()" (fun () -> now)))
        linker.DefineFunction(browser, "ticks", Func<int64>(fun () -> now))
        let start = linker.Instantiate(store, program).GetAction "__nanyx_start"
        let ended = Assert.ThrowsAny<WasmtimeException>(fun () -> start.Invoke())
        Assert.True(ended.ToString().Contains "The page has no more events", ended.ToString())
        Assert.Empty(waiting)
        // A paused app takes no events.
        if not paused then Assert.Empty(pending)
        { Views = List.ofSeq views
          Answers = List.ofSeq given
          Notes = List.ofSeq notes
          Reloads = List.ofSeq reloads
          Draws = draws }

/// `runPageCarrying` with nothing carried, as a page that didn't reload.
let runPage (events: PageEvent list) (commands: PageCommand list) (answers: string -> Answer) (out: string) =
    runPageCarrying None events commands answers out

let counter =
    """module main

type Msg = #increment | #decrement

def update: int, Msg -> int = { count, msg ->
  match msg
    | #increment -> count + 1
    | #decrement -> count - 1
}

def view: int -> Html(Msg) = { count ->
  div([]) {
    button([onClick(#decrement)]) { text("-") }
    text("{count}")
    button([onClick(#increment)]) { text("+") }
  }
}

@entry
def main = (init = 0, update = update, view = view)
"""

/// The counter's view of `count`, as the page reads it.
let counterView (count: int) =
    $"""["div",[],[],"",null,[],[["button",[],[],"",null,[["click",0]],["-"]],"{count}",["button",[],[],"",null,[["click",1]],["+"]]]]"""

/// A command to the timeline at `at`: `code` and `step` (see the host's `Command`).
let command (at: int64) (code: int) (step: int) = { When = at; Code = code; Step = step }