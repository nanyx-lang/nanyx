/// A lazy part of a browser app's view (`nanyx.html`'s `lazy`): the host draws it again only when its key changes, and
/// otherwise gives the page `["same", key]` in its place, which the page leaves as it is. Its handlers are numbered in a
/// scope of its own, which the page gives with an event, so that they go on working while it isn't drawn again.
module TranspilerWasmTests.Features.Hosts.LazyBrowserView

open Xunit
open TranspilerWasmTestHelpers
open TranspilerWasmTests.Features.Hosts.BrowserPage

/// An app with a count, a button that adds one, a lazy part of walls whose key is the level, with a button in it that
/// adds ten times the level and one, and a button that goes to the next level.
let private walls =
    """module main

type Model = (count: int, level: int)

type Msg = #add | #wall(int) | #next

def update: Model, Msg -> Model = { model, msg ->
  match msg
    | #add -> model with (count = model.count + 1)
    | #wall(level) -> model with (count = model.count + 10 * level + 1)
    | #next -> model with (level = model.level + 1)
}

def walls: int -> Html(Msg) = { level ->
  div([class("walls")]) { button([onClick(#wall(level))]) { text("wall {level}") } }
}

def view: Model -> Html(Msg) = { model ->
  div([]) {
    button([onClick(#add)]) { text("{model.count}") }
    lazy(key = "walls-{model.level}", render = { walls(model.level) })
    button([onClick(#next)]) { text("next") }
  }
}

@entry
def main = (init = Model(count = 0, level = 0), update = update, view = view)
"""

/// A click of the handler numbered `handler` in the scope `scope`, at the start.
let private click (scope: int) (handler: int) = { At = 0L; Handler = handler; Scope = scope; Text = "" }

/// The views `main` gives the page, built under the browser host, after `events`, out of development.
let private viewsAfter (main: string) (events: PageEvent list) =
    use directory = new TempDirectory()
    let run = build directory main |> runPage events [] (fun url -> failwith $"No answer for {url}")
    run.Views |> List.map snd

/// The view of the app of `walls` at `count`, with its part as `part`.
let private wallsView (count: int) (part: string) =
    $"""["div",[],[],"",null,[],[["button",[],[],"",null,[["click",0]],["{count}"]],{part},["button",[],[],"",null,[["click",1]],["next"]]]]"""

/// The walls of `level` drawn, in the scope `scope`, their handler numbered from 0 within it.
let private drawnWalls (level: int) (scope: int) =
    $"""["lazy","walls-{level}",{scope},["div",[["class","walls"]],[],"",null,[],[["button",[],[],"",null,[["click",0]],["wall {level}"]]]]]"""

[<Fact>]
let ``A lazy part is drawn once, then given as the same while its key is, and its handler goes on working`` () =
    let views = viewsAfter walls [ click 0 0; click 1 0; click 0 0 ]
    Assert.Equal<string list>(
        [ wallsView 0 (drawnWalls 0 1)
          wallsView 1 """["same","walls-0"]"""
          wallsView 2 """["same","walls-0"]"""
          wallsView 3 """["same","walls-0"]""" ],
        views
    )

[<Fact>]
let ``A new key draws the part again in a scope of its own, and a handler of the old scope is stale`` () =
    // The next level, then a click of the old walls' handler, which redraws, and one of the new walls', which adds 11.
    let views = viewsAfter walls [ click 0 1; click 1 0; click 2 0 ]
    Assert.Equal<string list>(
        [ wallsView 0 (drawnWalls 0 1)
          wallsView 0 (drawnWalls 1 2)
          wallsView 0 """["same","walls-1"]"""
          wallsView 11 """["same","walls-1"]""" ],
        views
    )

[<Fact>]
let ``A part left out of a view is forgotten, and drawn in full when it comes back`` () =
    let main =
        walls
            .Replace("type Model = (count: int, level: int)", "type Model = (count: int, level: int, shown: bool)")
            .Replace("| #next -> model with (level = model.level + 1)", "| #next -> model with (shown = not model.shown)")
            .Replace(
                """lazy(key = "walls-{model.level}", render = { walls(model.level) })""",
                """...if model.shown then [lazy(key = "walls-{model.level}", render = { walls(model.level) })] else []"""
            )
            .Replace("init = Model(count = 0, level = 0)", "init = Model(count = 0, level = 0, shown = true)")
    let views = viewsAfter main [ click 0 1; click 0 1 ]
    let without = """["div",[],[],"",null,[],[["button",[],[],"",null,[["click",0]],["0"]],["button",[],[],"",null,[["click",1]],["next"]]]]"""
    Assert.Equal<string list>([ wallsView 0 (drawnWalls 0 1); without; wallsView 0 (drawnWalls 0 2) ], views)

[<Fact>]
let ``A lazy part inside one kept is kept with it, and a second part of one key is drawn in full each time`` () =
    let main =
        walls.Replace(
            """lazy(key = "walls-{model.level}", render = { walls(model.level) })""",
            """lazy(key = "room", render = { div([]) { children([lazy(key = "walls-0", render = { walls(0) }), lazy(key = "walls-0", render = { walls(0) })]) } })"""
        )
    use directory = new TempDirectory()
    let run = build directory main |> runPage [ click 0 0; click 0 0 ] [] (fun url -> failwith $"No answer for {url}")
    let views = run.Views |> List.map snd
    let inner = drawnWalls 0 2
    // The second `walls-0` is drawn in place, its handler numbered on in the room's scope.
    let second = """["div",[["class","walls"]],[],"",null,[],[["button",[],[],"",null,[["click",0]],["wall 0"]]]]"""
    Assert.Equal<string list>(
        [ wallsView 0 $"""["lazy","room",1,["div",[],[],"",null,[],[{inner},{second}]]]"""
          wallsView 1 """["same","room"]"""
          wallsView 2 """["same","room"]""" ],
        views
    )
    Assert.Equal<string list>([ "Two lazy parts of this view have the key \"walls-0\": the second is drawn in full each time" ], run.Notes)

[<Fact>]
let ``The timeline gives a step's view in full, its lazy parts drawn in place`` () =
    use directory = new TempDirectory()
    let run = build directory walls |> runPage [ click 0 0 ] [ command 10L 5 1 ] (fun url -> failwith $"No answer for {url}")
    let full = """["div",[["class","walls"]],[],"",null,[],[["button",[],[],"",null,[["click",1]],["wall 0"]]]]"""
    let next = """["button",[],[],"",null,[["click",2]],["next"]]"""
    Assert.Equal($"""["div",[],[],"",null,[],[["button",[],[],"",null,[["click",0]],["1"]],{full},{next}]]""", snd (List.last run.Answers))

[<Fact>]
let ``In development a lazy part whose key leaves out what it reads is said to be stale, once`` () =
    // The walls read the count, which their key leaves out: every thirtieth view checks the parts it keeps.
    let main = walls.Replace("""render = { walls(model.level) }""", """render = { walls(model.count) }""")
    use directory = new TempDirectory()
    let run = build directory main |> runPage (List.replicate 70 (click 0 0)) [ command 0L 1 0 ] (fun url -> failwith $"No answer for {url}")
    Assert.Equal<string list>(
        [ "The lazy part \"walls-0\" would be drawn differently now: its key leaves out something its render reads" ],
        run.Notes
    )

/// A scene as a first-person view draws one: `count` walls placed by `transform`, which never change, in a lazy part,
/// and a camera and sprites that move with each `#tick`.
let private scene (count: int) =
    $$"""module main

type Msg = #tick

def wall: int -> Html(Msg) = { i ->
  div([class("wall"), style("transform", "translate3d({(i % 40) * 50}px, 0px, {(i // 40) * 50}px)")]) { }
}

def view: int -> Html(Msg) = { frame ->
  div([onClick(#tick)]) {
    div([class("camera"), style("transform", "translateZ({frame}px)")]) {
      lazy(key = "walls", render = { div([class("walls")]) { children(list.init({{count}}, wall)) } })
      for 0..<3 | i -> div([class("sprite"), style("transform", "translateX({frame * (i + 1)}px)")]) { }
    }
  }
}

@entry
def main = (init = 0, update = { frame, _ -> frame + 1 }, view = view)
"""

[<Fact>]
let ``After its first view, a scene's views are as long whatever the number of walls its lazy part holds`` () =
    let lengths (count: int) = viewsAfter (scene count) (List.replicate 3 (click 0 0)) |> List.map String.length
    let few, many = lengths 100, lengths 1_000
    // The first view draws every wall; the next ones only the camera, the sprites and the marker in the walls' place.
    Assert.True(List.head many > 5 * List.head few, $"{List.head many} vs {List.head few}")
    Assert.Equal<int list>(List.tail few, List.tail many)
    Assert.All(List.tail many, fun length -> Assert.True(length < 400, $"{length}"))
