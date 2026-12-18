/// A browser app's reload under `nanyx run` (#3785): before the page reloads, the old build writes its model and its
/// timeline's messages (the host's `#save`), and the new build starts from what it wrote, keeping the model where it
/// reads as the new type, and otherwise replaying the messages from `init`, answering their effects from the timeline.
/// Each run here is a build of its own, the second given what the first saved, as the page gives it across a reload.
module TranspilerWasmTests.Features.Hosts.ReloadBrowserApp

open Xunit
open TranspilerWasmTestHelpers
open TranspilerWasmTests.Features.Hosts.BrowserPage

/// Clicks of the handlers `handlers`, in turn, at the start.
let private clicks (handlers: int list) = handlers |> List.map (fun handler -> { At = 0L; Handler = handler; Scope = 0; Text = "" })

/// No request has an answer.
let private noAnswers (url: string) : Answer = failwith $"No answer for {url}"

/// What `main` saves for the next build, after `events`, when the page asks it to before it reloads.
let private savedAfter (main: string) (events: PageEvent list) (answers: string -> Answer) =
    use directory = new TempDirectory()
    let run = build directory main |> runPage events [ command 10L 10 0 ] answers
    snd (List.last run.Answers)

/// `main` run as the build after the one that saved `saved`, the page having compared their models' types as `mode`
/// says (`same`, `changed` or `replay`), with `events` after it starts.
let private reloaded (main: string) (mode: string) (saved: string) (events: PageEvent list) (answers: string -> Answer) =
    use directory = new TempDirectory()
    build directory main |> runPageCarrying (Some $"(mode=#{mode},saved={saved})") events [] answers

[<Fact>]
let ``With the model's type unchanged, a reload keeps the model, and the new view draws it`` () =
    let saved = savedAfter counter (clicks [ 1; 1; 1 ]) noAnswers
    Assert.Equal("(model=#value(3),dropped=false,messages=[(message=#value(#increment),raw=\"[]\"),(message=#value(#increment),raw=\"[]\"),(message=#value(#increment),raw=\"[]\")])", saved)
    let run = reloaded (counter.Replace("""text("{count}")""", """text("Count: {count}")""")) "same" saved [] noAnswers
    Assert.Equal<string list>([ "Kept the model" ], run.Reloads)
    Assert.Contains("\"Count: 3\"", snd (List.head run.Views))

/// An app whose model holds measured values: a `Time(int)` of the prelude's, and a `Distance` of its own, a `float` of
/// pixels, each moving on with each `#step`.
let private measured =
    """module main

dimension Distance(float)

@baseUnit unit px: Distance

type Model = (took: Time(int), at: Distance)

type Msg = #step

def update: Model, Msg -> Model = { model, msg ->
  match msg
    | #step -> Model(took = model.took + 1500ms, at = model.at + 0.25px)
}

def view: Model -> Html(Msg) = { model ->
  div([]) {
    button([onClick(#step)]) { text("step") }
    text("{model.took} {model.at}")
  }
}

@entry
def main = (init = Model(took = 0ms, at = 0px), update = update, view = view)
"""

[<Fact>]
let ``A model holding measured values is carried across a reload exactly, and the timeline writes them in units (#3836)`` () =
    let saved = savedAfter measured (clicks [ 0; 0 ]) noAnswers
    // Carried as the number of default storage units each holds, as its storage is described.
    Assert.Equal("(model=#value((took=3000000000,at=0.5)),dropped=false,messages=[(message=#value(#step),raw=\"[]\"),(message=#value(#step),raw=\"[]\")])", saved)
    use directory = new TempDirectory()
    let timeline = build directory measured |> runPage (clicks [ 0; 0 ]) [ command 10L 4 2 ] noAnswers
    // The timeline writes a step's model as `dbg` does, in units.
    Assert.Equal("(at = 0.5px, took = 3s)", snd (List.last timeline.Answers))
    let run = reloaded measured "same" saved [] noAnswers
    Assert.Equal<string list>([ "Kept the model" ], run.Reloads)
    Assert.Contains("\"3s 0.5px\"", snd (List.head run.Views))

/// An app whose model is a list of todos, `+` adding one that is done when there is an odd number.
let private todos =
    """module main

type Todo = (title: string, done: bool)

type Model = (todos: list(Todo))

type Msg = #add

def update: Model, Msg -> Model = { model, msg ->
  match msg
    | #add ->
      def count = list.length(model.todos)
      model with (todos = model.todos ++ [Todo(title = "todo {count}", done = count % 2 == 1)])
}

def view: Model -> Html(Msg) = { model ->
  div([]) {
    button([onClick(#add)]) { text("+") }
    text(string.join(list.map(model.todos, { todo -> "{todo.title}: {todo.done}" }), ", "))
  }
}

@entry
def main = (init = Model(todos = []), update = update, view = view)
"""

/// The text a view shows, its last child.
let private shownText (view: string) =
    use document = System.Text.Json.JsonDocument.Parse view
    let children = document.RootElement[6]
    children[children.GetArrayLength() - 1].GetString()

[<Fact>]
let ``With the model's type changed so that the model no longer reads, a reload says where, and replays the messages from init`` () =
    let saved = savedAfter todos (clicks [ 0; 0 ]) noAnswers
    let changed =
        todos
            .Replace("type Todo = (title: string, done: bool)", "type Todo = (title: string, done: int)")
            .Replace("done = count % 2 == 1", "done = count * 10")
    let run = reloaded changed "changed" saved [] noAnswers
    Assert.Equal<string list>([ "The model changed at Model.todos[].done, which is no longer a whole number: replayed 2 messages" ], run.Reloads)
    Assert.Equal("todo 0: 0, todo 1: 10", shownText (snd (List.head run.Views)))

[<Fact>]
let ``A field added with a default is filled, and a case added changes nothing, so the model is kept`` () =
    let saved = savedAfter todos (clicks [ 0; 0 ]) noAnswers
    let changed =
        todos
            .Replace("type Model = (todos: list(Todo))", "type Model = (todos: list(Todo), filter: #all | #done = #all)")
            .Replace("type Msg = #add", "type Msg = #add | #clear")
            .Replace("""    | #add ->""", """    | #clear -> model with (todos = [])
    | #add ->""")
    let run = reloaded changed "changed" saved [] noAnswers
    Assert.Equal<string list>([ "Kept the model, read as its changed type" ], run.Reloads)
    Assert.Equal("todo 0: false, todo 1: true", shownText (snd (List.head run.Views)))

[<Fact>]
let ``Replay from start replays the messages even when the model's type is unchanged`` () =
    let saved = savedAfter counter (clicks [ 1; 1; 1 ]) noAnswers
    let run = reloaded (counter.Replace("count + 1", "count + 10")) "replay" saved [] noAnswers
    Assert.Equal<string list>([ "Replayed 3 messages from the start" ], run.Reloads)
    Assert.Equal(counterView 30, snd (List.head run.Views))

[<Fact>]
let ``Where the messages no longer read as the message type, the app starts from init`` () =
    let saved = savedAfter counter (clicks [ 1; 0 ]) noAnswers
    let renamed = counter.Replace("#increment", "#add")
    let run = reloaded renamed "replay" saved [] noAnswers
    Assert.Equal<string list>([ "Restarted from init: message 1 no longer reads as Msg: Msg no longer has the tag #increment" ], run.Reloads)
    Assert.Equal(counterView 0, snd (List.head run.Views))

[<Fact>]
let ``A model holding a map is replayed rather than carried`` () =
    let main =
        """module main

type Msg = #add(string)

def update: Map(string, int), Msg -> Map(string, int) = { counts, msg ->
  match msg
    | #add(name) -> Map.insert(counts, name, 1)
}

def view: Map(string, int) -> Html(Msg) = { counts ->
  div([]) {
    button([onClick(#add("a"))]) { text("a") }
    text("{Map.length(counts)}")
  }
}

@entry
def main = (init = Map.empty, update = update, view = view)
"""
    let saved = savedAfter main (clicks [ 0 ]) noAnswers
    let run = reloaded main "same" saved [] noAnswers
    Assert.Equal<string list>([ "The model can't be carried, as model is a map, which isn't carried yet: replayed 1 messages" ], run.Reloads)
    Assert.Equal("1", shownText (snd (List.head run.Views)))

/// An app whose `update` adds a drawn number on `#roll`, and fetches a word on `#fetch`.
let private effectful =
    """module main

import nanyx.http/client as http
import nanyx/random as random

type Msg = #roll | #fetch

def update: [Async, Http, Random] int, Msg -> int = { total, msg ->
  match msg
    | #roll -> total + random.between(1, 100)
    | #fetch ->
      match http.get("https://example.test/word")
        | #some(response) -> total + string.length(response.body)
        | _ -> total
}

def view: int -> Html(Msg) = { total ->
  div([]) {
    button([onClick(#roll)]) { text("roll") }
    button([onClick(#fetch)]) { text("fetch") }
    text("{total}")
  }
}

@entry
def main = (init = 0, update = update, view = view)
"""

[<Fact>]
let ``A replay answers each message's effects from the timeline, and goes on live from the first call it doesn't have`` () =
    let answers (url: string) = { After = 5L; Status = 200; Body = if url.EndsWith "/word" then "four" else "other" }
    let saved = savedAfter effectful (clicks [ 0; 1; 0 ]) answers
    // The same calls are answered from the timeline: nothing is drawn, and the word's length is what it was.
    let replayed = reloaded effectful "replay" saved [] (fun url -> failwith $"No request is sent, but {url} was")
    Assert.Equal<string list>([ "Replayed 3 messages from the start" ], replayed.Reloads)
    Assert.Equal(0, replayed.Draws)
    // A new call in the second message's `update` goes live there, and the messages after it aren't given.
    let changed = effectful.Replace("https://example.test/word", "https://example.test/other")
    let live = reloaded changed "replay" saved [] answers
    Assert.Equal<string list>([ "Replayed 2 of 3 messages: Http GET https://example.test/other differs, live from there" ], live.Reloads)
