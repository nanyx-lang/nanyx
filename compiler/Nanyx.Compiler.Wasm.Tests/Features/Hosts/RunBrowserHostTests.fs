/// The browser host, `nanyx.browser.host` (#3682): `nanyx build` writes the module and the runner, and the host's `run`
/// loops, giving the page each view and calling `update` with the message of each handler the page says fired. The
/// loop is run here against a page of the test's own, which gives the module the host's imports, `nanyx:browser`, as the
/// runner's worker does.
module TranspilerWasmTests.Features.Hosts.RunBrowserHost

open System
open System.IO
open System.Text
open Xunit
open Wasmtime
open NyxCompiler
open TranspilerWasmTestHelpers

/// `main` built under the browser host by `nanyx build`, as the package `app` in `directory`: the directory it wrote.
let private build (directory: TempDirectory) (main: string) =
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

/// A page's event: when it fires, in milliseconds from the start, the number of the handler that fired, and its text.
type private PageEvent = { At: int64; Handler: int; Text: string }

/// What the page's `fetch` answers a request for a URL with: how many milliseconds after it is sent, and the
/// response's status and body.
type private Answer = { After: int64; Status: int; Body: string }

/// A command of the page's to the app's timeline, in development: when it is given, its number and its step (see the
/// host's `Command`).
type private PageCommand = { When: int64; Code: int; Step: int }

/// What a run of the page gives: the views the program rendered, each with the time it was drawn, its answers to the
/// page's commands, in order, each with the time it was given, and what it told the page to write to its console.
type private PageRun = { Views: (int64 * string) list; Answers: (int64 * string) list; Notes: string list }

/// Runs the module `app.wasm` in `out`, as the runner's worker does, with a page whose clock is made up: it moves only
/// when the program waits, to the next thing due, an event of `events`, a command of `commands`, an answer `answers`
/// gives to a request, or the end of the program's timeout. The page is in development, which keeps a timeline, when
/// `commands` has any. The program is ended once it waits with nothing left to come.
let private runPage (events: PageEvent list) (commands: PageCommand list) (answers: string -> Answer) (out: string) =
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
                    event.Handler
                | _ -> -1)
        )
        linker.DefineFunction(browser, "eventTextLength", Func<int>(fun () -> Encoding.UTF8.GetByteCount text))
        linker.DefineFunction(
            browser,
            "takeEventText",
            CallerAction<int>(fun caller address ->
                let bytes = Encoding.UTF8.GetBytes text
                bytes.CopyTo((caller.GetMemory "memory").GetSpan(int64 address, bytes.Length)))
        )
        linker.DefineFunction(browser, "taskFinished", Action<int>(finished.Enqueue))
        linker.DefineFunction(browser, "finishedTask", Func<int>(fun () -> if finished.Count = 0 then -1 else finished.Dequeue()))
        linker.DefineFunction(
            browser,
            "fetchStart",
            CallerFunc<int, int, int>(fun caller address length ->
                let wire = Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 address, length))
                let answer = answers (wire.Split('\n').[1])
                let request = sent
                sent <- sent + 1
                requests[request] <- (now + answer.After, $"{answer.Status}\n0\n{answer.Body}")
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
                bytes.CopyTo((caller.GetMemory "memory").GetSpan(int64 address, bytes.Length)))
        )
        linker.DefineFunction(browser, "development", Func<int>(fun () -> if commands.IsEmpty then 0 else 1))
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
        // What the host's effects answered with while `update` runs, kept between `answersBegin` and `answersEnd`.
        let mutable answering = false
        let told = ResizeArray<string>()
        let mutable kept = ""
        linker.DefineFunction(
            browser,
            "answersBegin",
            Action(fun () ->
                answering <- true
                told.Clear())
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
                kept <- String.Join("\n", told)
                Encoding.UTF8.GetByteCount kept)
        )
        linker.DefineFunction(
            browser,
            "takeAnswers",
            CallerAction<int>(fun caller address ->
                let bytes = Encoding.UTF8.GetBytes kept
                bytes.CopyTo((caller.GetMemory "memory").GetSpan(int64 address, bytes.Length)))
        )
        linker.DefineFunction(browser, "randomBits", Func<int64>(fun () -> 4L))
        linker.DefineFunction(browser, "now", Func<int64>(fun () -> now))
        linker.DefineFunction(browser, "ticks", Func<int64>(fun () -> now))
        let start = linker.Instantiate(store, program).GetAction "__nanyx_start"
        let ended = Assert.ThrowsAny<WasmtimeException>(fun () -> start.Invoke())
        Assert.Empty(waiting)
        // A paused app takes no events.
        if not paused then Assert.Empty(pending)
        Assert.Contains("The page has no more events", ended.ToString())
        { Views = List.ofSeq views; Answers = List.ofSeq given; Notes = List.ofSeq notes }

/// `runPage` with no commands, out of development: the views the program rendered, each with the time it was drawn.
let private runAt (events: PageEvent list) (answers: string -> Answer) (out: string) =
    let run = runPage events [] answers out
    Assert.Empty(run.Answers)
    run.Views

/// `runAt` with `events` all at the start, in turn, each the number of the handler that fired and the event's text,
/// and no requests. Gives the views the program rendered: one before the first event, and one after each.
let private runWith (events: (int * string) list) (out: string) =
    runAt (events |> List.map (fun (handler, text) -> { At = 0L; Handler = handler; Text = text })) (fun url -> failwith $"No answer for {url}") out
    |> List.map snd

let private counter =
    """module main

type Msg = #increment | #decrement

def update: int, Msg -> int = { count, msg ->
  match msg
    | #increment -> count + 1
    | #decrement -> count - 1
}

def view: int -> Html(Msg) = { count ->
  div([], [
    button([onClick(#decrement)], [text("-")])
    text("{count}")
    button([onClick(#increment)], [text("+")])
  ])
}

@entry
def main = (init = 0, update = update, view = view)
"""

/// The counter's view of `count`, as the page reads it.
let private counterView (count: int) =
    $"""["div",[],[],"",null,[],[["button",[],[],"",null,[["click",0]],["-"]],"{count}",["button",[],[],"",null,[["click",1]],["+"]]]]"""

[<Fact>]
let ``nanyx build writes the module with its start exported, and the runner, which reads program.json for its name`` () =
    use directory = new TempDirectory()
    let out = build directory counter
    for file in [ "app.wasm"; "index.html"; "nanyx-page.js"; "nanyx-worker.js" ] do
        Assert.True(File.Exists(Path.Combine(out, file)), file)
    Assert.Equal("""{"module":"app.wasm","settings":{"port":3000,"title":"","stylesheets":[]}}""" + "\n", File.ReadAllText(Path.Combine(out, "program.json")))
    use engine = new Engine()
    use program = Module.FromFile(engine, Path.Combine(out, "app.wasm"))
    Assert.Contains("__nanyx_start", program.Exports |> Seq.map _.Name)

[<Fact>]
let ``The host gives the page the first view, then a view after each message, and redraws for a handler it doesn't have`` () =
    use directory = new TempDirectory()
    let views = build directory counter |> runWith [ 1, ""; 1, ""; 0, ""; 7, "" ]
    Assert.Equal<string list>([ counterView 0; counterView 1; counterView 2; counterView 1; counterView 1 ], views)

[<Fact>]
let ``An input's text comes to its handler, and a view's properties, flags, styles and key are given to the page, escaped`` () =
    use directory = new TempDirectory()
    let main =
        """module main

def view: string -> Html(#typed(string)) = { name ->
  div([], [
    input([value(name), onInput({ text -> #typed(text) })])
    p([key("greeting"), class("big"), style("color", "red"), style("margin", "0"), disabled(true), checked(false)], [
      text("Hello, {name}")
    ])
  ])
}

def update: string, #typed(string) -> string = { _, msg ->
  match msg
    | #typed(text) -> text
}

@entry
def main = (init = "", update = update, view = view)
"""
    let views = build directory main |> runWith [ 0, "Ada \"the\" \\ first" ]
    let viewOf (name: string) =
        $"""["div",[],[],"",null,[],[["input",[["value","{name}"]],[],"",null,[["input",0]],[]],["p",[["class","big"]],["disabled"],"color: red; margin: 0","greeting",[],["Hello, {name}"]]]]"""
    Assert.Equal<string list>([ viewOf ""; viewOf """Ada \"the\" \\ first""" ], views)

/// The text a view of `effects` shows, its last child: the count, then what has come, in order.
let private shown (view: string) =
    use document = System.Text.Json.JsonDocument.Parse view
    let children = document.RootElement[6]
    children[children.GetArrayLength() - 1].GetString()

/// An app whose `update` starts a request and a sleep with `later` on `#load`, and counts clicks of `+` meanwhile.
let private effects =
    """module main

import nanyx.http/client as http

type Msg = #load | #loaded(string) | #tick | #increment

type Model = (count: int, log: string)

def update: [Async, Clock, Http, Later(Msg)] Model, Msg -> Model = { model, msg ->
  match msg
    | #load ->
      later({
        match http.get("https://example.test/slow")
          | #some(response) -> #loaded(response.body)
          | _ -> #loaded("failed")
      })

      later({
        sleep(500ms)
        #tick
      })

      model with (log = model.log ++ " load")
    | #increment -> model with (count = model.count + 1)
    | #loaded(body) -> model with (log = model.log ++ " " ++ body)
    | #tick -> model with (log = model.log ++ " tick")
}

def view: Model -> Html(Msg) = { model ->
  div([], [
    button([onClick(#load)], [text("load")])
    button([onClick(#increment)], [text("+")])
    text("{model.count}{model.log}")
  ])
}

@entry
def main = (init = (count = 0, log = ""), update = update, view = view)
"""

[<Fact>]
let ``A request and a sleep later started come back as messages when they finish, while clicks go on being handled`` () =
    use directory = new TempDirectory()
    let views =
        build directory effects
        |> runAt
            [ { At = 0L; Handler = 0; Text = "" }; { At = 50L; Handler = 1; Text = "" } ]
            (fun url ->
                Assert.Equal("https://example.test/slow", url)
                { After = 800L; Status = 200; Body = "slow" })
    Assert.Equal<(int64 * string) list>(
        [ 0L, "0"; 0L, "0 load"; 50L, "1 load"; 500L, "1 load tick"; 800L, "1 load tick slow" ],
        views |> List.map (fun (at, view) -> at, shown view))

[<Fact>]
let ``The messages of tasks later started come in the order the tasks finish, not the order they were started`` () =
    use directory = new TempDirectory()
    let main =
        effects.Replace("""later({
        sleep(500ms)
        #tick
      })""", """later({
        match http.get("https://example.test/quick")
          | #some(response) -> #loaded(response.body)
          | _ -> #loaded("failed")
      })""")
    let views =
        build directory main
        |> runAt
            [ { At = 0L; Handler = 0; Text = "" } ]
            (fun url ->
                if url.EndsWith "/slow" then { After = 200L; Status = 200; Body = "slow" }
                else { After = 100L; Status = 200; Body = "quick" })
    Assert.Equal<(int64 * string) list>(
        [ 0L, "0"; 0L, "0 load"; 100L, "0 load quick"; 200L, "0 load quick slow" ],
        views |> List.map (fun (at, view) -> at, shown view))

/// A command to the timeline at `at`: `code` and `step` (see the host's `Command`).
let private command (at: int64) (code: int) (step: int) = { When = at; Code = code; Step = step }

/// The counter clicked `+`, `+` and `-` at the start, giving the models 0, 1, 2 and 1, then the commands `commands`.
let private counterTimeline (commands: PageCommand list) (later: PageEvent list) =
    use directory = new TempDirectory()
    let clicks = [ 1; 1; 0 ] |> List.map (fun handler -> { At = 0L; Handler = handler; Text = "" })
    build directory counter |> runPage (clicks @ later) commands (fun url -> failwith $"No answer for {url}")

[<Fact>]
let ``In development the host keeps a timeline: its steps, each step's message and model as dbg writes them, and its view`` () =
    let run =
        counterTimeline
            [ command 10L 1 0
              command 11L 4 2
              command 12L 2 2
              command 13L 2 0
              command 14L 5 3
              command 15L 3 1
              command 16L 4 9 ]
            []
    Assert.Equal<string list>(
        [ "4"; "2"; "#increment"; ""; counterView 1; ""; "There is no step 9: the timeline has 4" ],
        run.Answers |> List.map snd)

[<Fact>]
let ``Showing a step draws its view, and resuming from it drops the steps after it`` () =
    let run =
        counterTimeline
            [ command 10L 7 1
              command 11L 9 1
              command 12L 1 0
              command 30L 1 0
              command 31L 4 2 ]
            [ { At = 20L; Handler = 1; Text = "" } ]
    Assert.Equal<string list>([ "showing 1"; "resumed from 1"; "2"; "3"; "2" ], run.Answers |> List.map snd)
    // Showing step 1 drew its model's view; resuming from it, `+` gave 2.
    Assert.Equal(counterView 1, run.Views |> List.find (fun (at, _) -> at = 10L) |> snd)
    Assert.Equal(counterView 2, snd (List.last run.Views))

[<Fact>]
let ``Pausing stops events reaching update until the app resumes from where it was`` () =
    let run =
        counterTimeline
            [ command 10L 6 0
              command 30L 1 0
              command 40L 8 0
              command 50L 1 0 ]
            [ { At = 20L; Handler = 1; Text = "" } ]
    Assert.Equal<string list>([ "paused"; "4"; "resumed"; "5" ], run.Answers |> List.map snd)

[<Fact>]
let ``A task later started that finishes while the app is paused is held until it resumes`` () =
    use directory = new TempDirectory()
    let run =
        build directory effects
        |> runPage
            [ { At = 0L; Handler = 0; Text = "" } ]
            [ command 100L 6 0; command 900L 1 0; command 1000L 8 0; command 1100L 1 0 ]
            (fun _ -> { After = 800L; Status = 200; Body = "slow" })
    // Paused at 100, the tick at 500 and the answer at 800 wait: the steps are `init` and `#load` until it resumes.
    Assert.Equal<string list>([ "paused"; "2"; "resumed"; "4" ], run.Answers |> List.map snd)
    Assert.Equal("0 load tick slow", shown (snd (List.last run.Views)))

[<Fact>]
let ``Out of development the host keeps no timeline and takes no commands`` () =
    use directory = new TempDirectory()
    let views = build directory counter |> runWith [ 1, "" ]
    Assert.Equal<string list>([ counterView 0; counterView 1 ], views)

[<Fact>]
let ``The timeline keeps its limit of steps, the first among them, and says so once when it reaches it`` () =
    use directory = new TempDirectory()
    let clicks = List.replicate 1002 { At = 0L; Handler = 1; Text = "" }
    let run =
        build directory counter
        |> runPage clicks [ command 10L 1 0; command 11L 4 0; command 12L 4 1; command 13L 4 999 ] (fun url -> failwith $"No answer for {url}")
    // 1003 steps, `init` and 1002 clicks, kept as 1000: `init`, then the oldest after it dropped, so step 1 is the fourth click's.
    Assert.Equal<string list>([ "1000"; "0"; "4"; "1002" ], run.Answers |> List.map snd)
    Assert.Equal<string list>([ "The timeline keeps 1000 steps: the oldest after the first are dropped from here on" ], run.Notes)
