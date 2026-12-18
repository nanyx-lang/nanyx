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
open TranspilerWasmTests.Features.Hosts.BrowserPage

/// `runPage` with no commands, out of development: the views the program rendered, each with the time it was drawn.
let private runAt (events: PageEvent list) (answers: string -> Answer) (out: string) =
    let run = runPage events [] answers out
    Assert.Empty(run.Answers)
    run.Views

/// `runAt` with `events` all at the start, in turn, each the number of the handler that fired and the event's text,
/// and no requests. Gives the views the program rendered: one before the first event, and one after each.
let private runWith (events: (int * string) list) (out: string) =
    runAt (events |> List.map (fun (handler, text) -> { At = 0L; Handler = handler; Scope = 0; Text = text })) (fun url -> failwith $"No answer for {url}") out
    |> List.map snd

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
    // A deployed build carries nothing across a reload, so it has no shape hashes, which `nanyx run` writes.
    Assert.DoesNotContain("nanyx.shapes", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(out, "app.wasm"))))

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
  div([]) {
    input([value(name), onInput({ text -> #typed(text) })])
    p([key("greeting"), class("big"), style("color", "red"), style("margin", "0"), disabled(true), checked(false)]) {
      text("Hello, {name}")
    }
  }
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

[<Fact>]
let ``A key pressed or let go comes to its handler as a Key, read from the name the browser gives it`` () =
    use directory = new TempDirectory()
    let main =
        """module main

def update: list(string), string -> list(string) = { seen, msg -> [...seen, msg] }

def view: list(string) -> Html(string) = { seen ->
  div([onKeyDown({ key -> "down {key}" }), onKeyUp({ key -> "up {key}" })]) { text(string.join(seen, "; ")) }
}

@entry
def main = (init = [], update = update, view = view)
"""
    let views = build directory main |> runWith [ 0, "ArrowUp"; 0, " "; 0, "q"; 1, "ArrowUp"; 0, "Shift"; 0, "é" ]
    let viewOf (seen: string) = $"""["div",[],[],"",null,[["keydown",0],["keyup",1]],["{seen}"]]"""
    Assert.Equal(viewOf "", views.Head)
    Assert.Equal(
        viewOf "down #arrowUp; down #space; down #character(q); up #arrowUp; down #other(Shift); down #character(é)",
        List.last views
    )

[<Fact>]
let ``A pointer pressed and let go comes to its handlers, which the view gives the page as pointerdown and pointerup`` () =
    use directory = new TempDirectory()
    let main =
        """module main

def update: list(string), string -> list(string) = { seen, msg -> [...seen, msg] }

def view: list(string) -> Html(string) = { seen ->
  button([onPointerDown("down"), onPointerUp("up")]) { text(string.join(seen, " ")) }
}

@entry
def main = (init = [], update = update, view = view)
"""
    let views = build directory main |> runWith [ 0, ""; 1, ""; 0, "" ]
    let viewOf (seen: string) = $"""["button",[],[],"",null,[["pointerdown",0],["pointerup",1]],["{seen}"]]"""
    Assert.Equal<string list>([ viewOf ""; viewOf "down"; viewOf "down up"; viewOf "down up down" ], views)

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
          | #some(response) -> #loaded(Response.bodyText(response) ?? "")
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
  div([]) {
    button([onClick(#load)]) { text("load") }
    button([onClick(#increment)]) { text("+") }
    text("{model.count}{model.log}")
  }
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
            [ { At = 0L; Handler = 0; Scope = 0; Text = "" }; { At = 50L; Handler = 1; Scope = 0; Text = "" } ]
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
          | #some(response) -> #loaded(Response.bodyText(response) ?? "")
          | _ -> #loaded("failed")
      })""")
    let views =
        build directory main
        |> runAt
            [ { At = 0L; Handler = 0; Scope = 0; Text = "" } ]
            (fun url ->
                if url.EndsWith "/slow" then { After = 200L; Status = 200; Body = "slow" }
                else { After = 100L; Status = 200; Body = "quick" })
    Assert.Equal<(int64 * string) list>(
        [ 0L, "0"; 0L, "0 load"; 100L, "0 load quick"; 200L, "0 load quick slow" ],
        views |> List.map (fun (at, view) -> at, shown view))

/// The counter clicked `+`, `+` and `-` at the start, giving the models 0, 1, 2 and 1, then the commands `commands`.
let private counterTimeline (commands: PageCommand list) (later: PageEvent list) =
    use directory = new TempDirectory()
    let clicks = [ 1; 1; 0 ] |> List.map (fun handler -> { At = 0L; Handler = handler; Scope = 0; Text = "" })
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
let ``A step to debug is the model before it and its message, as browser.carry writes them, with its effects' answers`` () =
    let run = counterTimeline [ command 10L 11 3; command 11L 11 0; command 12L 11 9 ] []
    Assert.Equal<string list>(
        [ "(model=#value(2),message=#value(#decrement),raw=\"[]\")"
          "Step 0 is the first, which no update made"
          "There is no step 9: the timeline has 4" ],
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
            [ { At = 20L; Handler = 1; Scope = 0; Text = "" } ]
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
            [ { At = 20L; Handler = 1; Scope = 0; Text = "" } ]
    Assert.Equal<string list>([ "paused"; "4"; "resumed"; "5" ], run.Answers |> List.map snd)

[<Fact>]
let ``A task later started that finishes while the app is paused is held until it resumes`` () =
    use directory = new TempDirectory()
    let run =
        build directory effects
        |> runPage
            [ { At = 0L; Handler = 0; Scope = 0; Text = "" } ]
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
    let clicks = List.replicate 1002 { At = 0L; Handler = 1; Scope = 0; Text = "" }
    let run =
        build directory counter
        |> runPage clicks [ command 10L 1 0; command 11L 4 0; command 12L 4 1; command 13L 4 999 ] (fun url -> failwith $"No answer for {url}")
    // 1003 steps, `init` and 1002 clicks, kept as 1000: `init`, then the oldest after it dropped, so step 1 is the fourth click's.
    Assert.Equal<string list>([ "1000"; "0"; "4"; "1002" ], run.Answers |> List.map snd)
    Assert.Equal<string list>([ "The timeline keeps 1000 steps: the oldest after the first are dropped from here on" ], run.Notes)