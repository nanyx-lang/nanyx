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

/// Runs the module `app.wasm` in `out`, as the runner's worker does, with a page whose clock is made up: it moves only
/// when the program waits, to the next thing due, an event of `events`, an answer `answers` gives to a request, or the
/// end of the program's timeout. The program is ended once it waits with nothing left to come. Gives the views the
/// program rendered, as the JSON the page reads, each with the time it was drawn.
let private runAt (events: PageEvent list) (answers: string -> Answer) (out: string) =
    Nanyx.Runtime.ProgramStack.run <| fun () ->
        use engine = Nanyx.Runtime.ProgramStack.engine id
        use program = Module.FromFile(engine, Path.Combine(out, "app.wasm"))
        use linker = new Linker(engine)
        use store = new Store(engine)
        store.SetWasiConfiguration(WasiConfiguration())
        linker.DefineWasi()
        let views = ResizeArray<int64 * string>()
        let mutable now = 0L
        let mutable pending = events |> List.sortBy _.At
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
                if finished.Count = 0 then
                    let due =
                        [ yield! pending |> List.map _.At
                          yield! requests.Values |> Seq.map fst
                          if timeout >= 0 then now + int64 timeout ]
                        |> List.filter (fun at -> at > now)
                    match due with
                    | [] when pending.IsEmpty && requests.Count = 0 -> raise (InvalidOperationException "The page has no more events")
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
        linker.DefineFunction(browser, "randomBits", Func<int64>(fun () -> 4L))
        linker.DefineFunction(browser, "now", Func<int64>(fun () -> now))
        linker.DefineFunction(browser, "ticks", Func<int64>(fun () -> now))
        let start = linker.Instantiate(store, program).GetAction "__nanyx_start"
        let ended = Assert.ThrowsAny<WasmtimeException>(fun () -> start.Invoke())
        Assert.Empty(pending)
        Assert.Contains("The page has no more events", ended.ToString())
        List.ofSeq views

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
